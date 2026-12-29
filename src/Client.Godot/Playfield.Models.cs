using Agents.Algorithmic;
using Agents.Llm;
using Godot;
using Simulation.Core;
using Simulation.Hosting;

public partial class Playfield
{
    private NpcDifficulty _newDifficulty=NpcDifficulty.Medium;
    private LocalGameModel? _newModel;
    private GameControllerRuntime? _controllers;
    private HybridController[] Hybrids => _controllers?.Hybrids ?? [];
    private sealed class GameControllerRuntime : IDisposable
    {
        private readonly ILocalModelProvider _adapter;
        public ModelRuntime Runtime { get; }
        public string ModelName { get; }
        public bool IsAdvisory { get; }
        public HybridController[] Hybrids { get; set; } = [];

        public GameControllerRuntime(LocalGameModel config, IEnumerable<long> actors)
        {
            config.Validate();
            IsAdvisory = config.IsAdvisory;
            ModelName = config.ModelName;
            _adapter = config.CreateProvider(trackUse: true);
            try { Runtime = new(_adapter, actors, config.Runtime, advisory: IsAdvisory); }
            catch { _adapter.Dispose(); throw; }
        }

        public ModelDrain Stop() => Runtime.Stop();
        public Task<string> Probe(CancellationToken token) => _adapter.CheckAvailabilityAsync(token);

        public async Task<ModelShutdown> Close(string reason, ModelDrain drain, bool? drained = null)
        {
            using var owned = _adapter;
            return await _adapter.CloseUsageAsync(reason, drain.Cancelled, drained ?? await drain.WaitAsync());
        }

        public void Dispose()
        {
            Runtime.Dispose();
            _adapter.Dispose();
        }
    }
    private PanelContainer? _modelWaitPanel;
    private Label? _modelWaitText;
    private Button? _modelRetry;
    private bool ModelBarrier => _session is not null && _controllers is { IsAdvisory: false } &&
        (_session.WaitingForModel || Hybrids.Any(h=>h.WaitingFailure is not null));
    private readonly List<Task> _modelClosings = [];
    private bool _exitPending;

    private (GameControllerRuntime? Owner, ModelDrain? Drain) StopModel()
    {
        var owner = _controllers;
        _controllers = null;
        DropModelWait();
        return (owner, owner?.Stop());
    }

    private void DisposeModel(string reason)
    {
        var stopped = StopModel();
        if (stopped.Owner is null) return;
        _modelClosings.RemoveAll(task => task.IsCompleted);
        _modelClosings.Add(Close(stopped.Owner, stopped.Drain!));
        async Task Close(GameControllerRuntime owner, ModelDrain drain)
        {
            try { WriteModelShutdown(await owner.Close(reason, drain)); }
            catch (Exception e) { GD.PushWarning(e.Message); }
        }
    }

    private static void WriteModelShutdown(ModelShutdown result)
    {
        string row = System.Text.Json.JsonSerializer.Serialize(result, SimulationJson.Options);
        GD.Print("DELSK_MODEL_LIFECYCLE " + row);
        try { File.AppendAllText(ProjectSettings.GlobalizePath("user://model-lifecycle.jsonl"), row + "\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { GD.PushWarning(e.Message); }
    }

    private void ContinueWithoutModel()
    {
        foreach (var h in Hybrids) h.ContinueAlgorithmically();
        DisposeModel("ContinueAlgorithmically");
    }
    private void DropModelWait(){_modelWaitPanel?.QueueFree();_modelWaitPanel=null;_modelWaitText=null;_modelRetry=null;}

    internal static EntrepreneurController NewEntrepreneur(ControllerSettings settings,ScenarioDefinition scenario,string generation)
    {
        if (generation=="V18" && scenario.EconomyProfileId!=DevelopmentEconomy.ProfileId)
            throw new InvalidOperationException("V18 requires economy 1.21");
        if (generation=="V17" && scenario.EconomyProfileId!=StableCityEconomy.ProfileId)
            throw new InvalidOperationException("V17 requires economy 1.20");
        if (generation=="V16" && scenario.Economy?.Workshops?.IndustrialPace!=5)
            throw new InvalidOperationException("V16 requires economy 1.19");
        if (generation is "V15" or "V15.1" && scenario.Economy?.Industry?.City?.Policy?.Development==null)
            throw new InvalidOperationException("V15/V15.1 requires the growing city economy");
        if (generation=="V2") return new EntrepreneurController(settings);
        if (scenario.Economy?.Industry?.Supply?.Living==null || scenario.Economy.CommerceVersion!=1)
            throw new InvalidOperationException("V11–V14 require the living economy");
        return new EntrepreneurController(settings with {NegotiationsEnabled=true,FutureContractsEnabled=true},generation);
    }

    private GameControllerRuntime? AttachGameControllers(GameSession session, ScenarioDefinition scenario, AutonomousConfiguration config, bool ordinary)
    {
        if (ordinary && _newGeneration!="V1" && _newModel == null)
        {
            session.AttachControllers(config.Npcs.Select(n => NewEntrepreneur(n with
            { HumanActorId=config.HumanActorId, Difficulty=_newDifficulty, PoliticalBudgetMinor=5000 },scenario,_newGeneration)));
            return null;
        }
        var policies = config.Npcs.Select(n => new AlgorithmicController(n with
        {
            HumanActorId = config.HumanActorId,
            Difficulty = ordinary ? _newDifficulty : n.Difficulty,
            PoliticalBudgetMinor = ordinary ? 5000 : n.PoliticalBudgetMinor
        }, AlgorithmicController.RuntimeSeed(scenario.Seed, n.ActorId), scenario.Participants.Select(p => p.Id))).ToArray();
        if (!ordinary || _newModel is not { } model)
        {
            session.AttachControllers(policies);
            return null;
        }

        var binding = new GameControllerRuntime(model, config.Npcs.Select(n => n.ActorId));
        try
        {
            binding.Hybrids = policies.Select(p => new HybridController(p, binding.Runtime, gameModel: model)).ToArray();
            session.AttachControllers(binding.Hybrids);
            return binding;
        }
        catch { binding.Dispose(); throw; }
    }

    private static GameControllerRuntime? RestoreGameControllers(GameSession session)
    {
        var saved = session.ControllerStates.Where(c => c.Kind == HybridController.PolicyKind).ToArray();
        GameControllerRuntime? binding = null;
        var restored = new List<HybridController>();
        try
        {
            if (saved.Length > 0)
            {
                var model = LocalGameModel.FromCheckpoint(saved[0]) ?? throw new CheckpointException("MissingGameModelConfiguration");
                if (saved.Any(c => LocalGameModel.FromCheckpoint(c) != model)) throw new CheckpointException("ConflictingGameModelConfiguration");
                binding = new GameControllerRuntime(model, saved.Select(c => c.Actor.Value));
            }
            session.RestoreControllers(c =>
            {
                if (c.Kind == SelfBallotController.Kind) return SelfBallotController.Restore(c);
                if (c.Kind != HybridController.PolicyKind) return AlgorithmPolicies.Restore(c);
                var hybrid = HybridController.Restore(c, binding!.Runtime);
                restored.Add(hybrid);
                return hybrid;
            });
            if (binding is not null) binding.Hybrids = restored.ToArray();
            return binding;
        }
        catch { binding?.Dispose(); throw; }
    }
    private bool ModelFrame()
    {
        if (_controllers is { IsAdvisory: true } advisory)
        {
            ShowAdvisoryStatus(advisory);
            return false;
        }
        _controllers?.Runtime.ProgressWaiting();bool wait=ModelBarrier;
        if(!wait){if(_modelWaitPanel is not null){DropModelWait();ApplyPause();}return false;}
        if(_modelWaitPanel is null)
        {
            StopHeading();_waitRelease=true;_modelWaitPanel=new PanelContainer{ZIndex=90};_modelWaitPanel.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterBottom);
            _modelWaitPanel.OffsetLeft=-330;_modelWaitPanel.OffsetRight=330;_modelWaitPanel.OffsetTop=-185;_modelWaitPanel.OffsetBottom=-15;
            var column=new VBoxContainer();_modelWaitPanel.AddChild(column);_modelWaitText=new Label{AutowrapMode=TextServer.AutowrapMode.WordSmart,CustomMinimumSize=new(630,60)};column.AddChild(_modelWaitText);
            _modelRetry=new Button{Text=L("Повторить запрос (одна попытка)","Retry request (one attempt)")};column.AddChild(_modelRetry);
            _modelRetry.Pressed+=()=>{foreach(var h in Hybrids)h.RetryWaiting();};
            var fallback=new Button{Text=L("Продолжить алгоритмом · до конца партии","Continue algorithmically · for this game")};column.AddChild(fallback);
            fallback.Pressed+=()=>{ContinueWithoutModel();ApplyPause();Refresh();};
            var cancel=new Button{Text=L("Отменить ожидание и открыть меню","Cancel waiting and open menu")};column.AddChild(cancel);
            cancel.Pressed+=()=>{ContinueWithoutModel();OpenMenu();};
            AddChild(_modelWaitPanel);
        }
        string? error=Hybrids.Select(h=>h.WaitingFailure).FirstOrDefault(e=>e is not null);
        _modelWaitText!.Text=error is null?L("Локальная модель: мир ожидает решения. Интерфейс доступен.","Local model: world waiting for a decision. UI remains available."):
            L("Запрос не завершён: ","Request failed: ")+error+L(". Выберите повтор или алгоритмический fallback.",". Choose retry or algorithmic fallback.");
        _modelRetry!.Disabled=!Hybrids.Any(h=>h.CanRetry);ApplyPause();return true;
    }
    private string? _advisoryProbe;

    private void ShowAdvisoryStatus(GameControllerRuntime owner)
    {
        if (_modelWaitPanel is null)
        {
            _advisoryProbe = null;
            _modelWaitPanel = new PanelContainer { ZIndex = 90, FocusMode = FocusModeEnum.None };
            _modelWaitPanel.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight);
            _modelWaitPanel.OffsetLeft = -440;
            _modelWaitPanel.OffsetRight = -12;
            _modelWaitPanel.OffsetTop = 48;
            var row = new HBoxContainer();
            _modelWaitPanel.AddChild(row);
            _modelWaitText = new Label { TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.AddChild(_modelWaitText);
            var probe = new Button { Text = L("Проверить", "Check"), FocusMode = FocusModeEnum.None };
            var disable = new Button { Text = L("Выключить", "Disable"), FocusMode = FocusModeEnum.None };
            row.AddChild(probe);
            row.AddChild(disable);
            probe.Pressed += async () =>
            {
                probe.Disabled = true;
                using var cancel = new CancellationTokenSource(3000);
                string result = await owner.Probe(cancel.Token);
                if (!ReferenceEquals(_controllers, owner) || !GodotObject.IsInstanceValid(probe)) return;
                _advisoryProbe = result;
                if (result == "Available") foreach (var hybrid in Hybrids) hybrid.RetryAdvisoryConnection();
                probe.Disabled = false;
            };
            disable.Pressed += () => ContinueWithoutModel();
            AddChild(_modelWaitPanel);
        }
        _modelWaitPanel.Visible = _surface == Surface.Play;
        var counts = Hybrids.GroupBy(h => h.AdvisoryStatus).Select(g => $"{g.Key} {g.Count()}");
        string status = L("Модель · ", "Model · ") + string.Join(" · ", counts) + (_advisoryProbe is null ? "" : $" · {_advisoryProbe}");
        if (_modelWaitText!.Text != status)
        {
            _modelWaitText.Text = status;
            _modelWaitText.TooltipText = status;
        }
    }
    private void ObserveModelFallbacks()
    {
        _session.ControllerDecided+=turn=>
        {
            if(turn.Decision.ModelTrace is {Resolution:"FallbackResolved"} trace)
                _feedback=L("Модель: применён алгоритмический fallback · ","Model: algorithmic fallback applied · ")+trace.ReasonCode;
        };
    }
    public override void _ExitTree()
    {
        RestoreQuitHandling();
        // Принудительная остановка редактором не позволяет завершить сетевой запрос.
        _controllers?.Dispose();
        _controllers = null;
        DisposeFeedback();
        GameUiArt.Release();
    }
}

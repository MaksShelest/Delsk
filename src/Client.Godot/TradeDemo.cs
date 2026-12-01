using System.Text.Json;
using Agents.Algorithmic;
using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Read-only theatre for the embedded two-NPC fixture.</summary>
public partial class TradeDemo : Control
{
    private readonly ParticipantId _buyer = new(2);
    private readonly ParticipantId _supplier = new(3);
    private string _language = "ru";
    private ScenarioDefinition _scenario = null!;
    private AutonomousConfiguration _configuration = null!;
    private GameSession _session = null!;
    private TickScheduler _clock = null!;
    private PresentationStage _stage = null!;
    private BoxContainer _body = null!;
    private PanelContainer _dialogue = null!;
    private SubViewportContainer _map = null!;
    private Button _pause = null!;
    private Label _tick = null!;
    private Label _status = null!;
    private Label _production = null!;
    private ScrollContainer _scroll = null!;
    private VBoxContainer _feed = null!;
    private bool _running, _suspended;
    private long _cursor, _delivered, _paid, _produced;
    private TradeNegotiation? _thread;
    private Cell? _destination;
    private string _statusText = "";
    private readonly List<DisplayLine> _lines = [];

    private sealed record DisplayLine(long Sequence, long Tick, string Heading, string Text);

    public override void _Ready()
    {
        if (GetTree().HasMeta("trade_demo_language"))
        {
            _language = GetTree().GetMeta("trade_demo_language").AsString();
            GetTree().RemoveMeta("trade_demo_language");
        }

        _scenario = FromResource<ScenarioDefinition>("Demo.negotiation.json");
        _configuration = FromResource<AutonomousConfiguration>("Demo.negotiation-controllers.json");
        _configuration.Validate(_scenario);
        Theme = CompactTabletDesign.ForPlayer(true);
        var backdrop = new ColorRect { Color = new("e8eee5"), MouseFilter = MouseFilterEnum.Ignore };
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(backdrop);

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride("margin_" + side, 18);
        AddChild(margin);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 12);
        margin.AddChild(column);
        column.AddChild(TabletDesign.Heading(L("Сделка между NPC", "A deal between NPCs"), 28));

        var toolbar = new HFlowContainer();
        toolbar.AddChild(new Label { Text = L("Алгоритмические NPC", "Algorithmic NPCs") + $" · seed {_scenario.Seed}" });
        _tick = new Label { Name = "TradeDemoTick" };
        toolbar.AddChild(_tick);
        _pause = AddButton(toolbar, "TradeDemoPause", "", ToggleRunning);
        GameUi.Primary(_pause);
        AddButton(toolbar, "TradeDemoRestart", L("С начала", "Restart"), StartFresh);
        AddButton(toolbar, "TradeDemoBack", L("В меню", "Back to menu"),
            () => GetTree().ChangeSceneToFile("res://Playfield.tscn"));
        column.AddChild(toolbar);

        _body = new BoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _body.AddThemeConstantOverride("separation", 12);
        column.AddChild(_body);
        _map = new SubViewportContainer
        {
            Stretch = true, MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill
        };
        var viewport = new SubViewport { OwnWorld3D = true, GuiDisableInput = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        _map.AddChild(viewport);
        _stage = new PresentationStage();
        viewport.AddChild(_stage);
        _stage.AimAt(new Vector3(6.5f, 0, 3.5f), 13.4f);
        _body.AddChild(_map);

        _dialogue = new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _dialogue.AddThemeStyleboxOverride("panel", CompactTabletDesign.Surface("f7f8f1", 14));
        _body.AddChild(_dialogue);
        var right = new VBoxContainer();
        right.AddThemeConstantOverride("separation", 12);
        _dialogue.AddChild(right);
        right.AddChild(TabletDesign.Heading(L("Переговоры", "Negotiation"), 22));
        right.AddChild(Wrapped(L("Мельница · ", "Mill · ") + NameOf(_buyer) + "\n" +
            L("Ферма · ", "Farm · ") + NameOf(_supplier), 15));
        _status = Wrapped("", 17);
        _status.Name = "TradeDemoStatus";
        right.AddChild(_status);
        _scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        right.AddChild(_scroll);
        _feed = new VBoxContainer { Name = "TradeDemoFeed", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _feed.AddThemeConstantOverride("separation", 8);
        _scroll.AddChild(_feed);
        _production = Wrapped("", 15);
        right.AddChild(_production);

        Resized += ResizeBody;
        ResizeBody();
        Engine.MaxFps = 60;
        StartFresh();
        _pause.GrabFocus();
    }

    private void ResizeBody()
    {
        _body.Vertical = Size.X < 820;
        _dialogue.CustomMinimumSize = _body.Vertical ? Vector2.Zero : new(Mathf.Clamp(Size.X * .39f, 360, 560), 0);
        _map.CustomMinimumSize = _body.Vertical ? new(0, Mathf.Min(240, Size.Y * .32f)) : Vector2.Zero;
    }

    private static T FromResource<T>(string name)
    {
        using var stream = typeof(TradeDemo).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing demo resource: " + name);
        return JsonSerializer.Deserialize<T>(stream, SimulationJson.Options)
            ?? throw new InvalidOperationException("Empty demo resource: " + name);
    }

    private void StartFresh()
    {
        _running = false;
        _session = new GameSession(new SimulationEngine(_scenario));
        _session.AttachControllers(_configuration.Npcs.Select(npc =>
            new AlgorithmicController(npc with { HumanActorId = _configuration.HumanActorId },
                AlgorithmicController.RuntimeSeed(_scenario.Seed, npc.ActorId), _scenario.Participants.Select(p => p.Id))));
        _clock = new TickScheduler(_session);
        _clock.SetPaused(true);
        _session.TickCompleted += session =>
        {
            if (session.Engine.Tick == _configuration.FinalTick) session.SetPaused(true);
        };
        _cursor = _delivered = _paid = _produced = 0;
        _thread = null;
        _destination = null;
        _lines.Clear();
        foreach (var row in _feed.GetChildren()) { _feed.RemoveChild(row); row.QueueFree(); }
        _statusText = L("Мельница ждёт зерно", "The mill is waiting for grain");
        _production.Text = "";
        Refresh();
    }

    private bool Complete => _session.Engine.Tick >= _configuration.FinalTick;

    private void ToggleRunning()
    {
        if (Complete) return;
        _running = !_running;
        _clock.SetPaused(!_running || _suspended);
        Refresh();
    }

    public override void _Notification(int what)
    {
        if (_session is null) return;
        if (what is (int)NotificationApplicationPaused or (int)NotificationApplicationFocusOut)
        {
            _suspended = true;
            _clock.SetPaused(true);
            Refresh();
        }
        else if (what is (int)NotificationApplicationResumed or (int)NotificationApplicationFocusIn)
        {
            _suspended = false;
            _clock.SetPaused(!_running || Complete);
            Refresh();
        }
    }

    public override void _Process(double delta)
    {
        if (!_running || _session.Paused) return;
        var engine = _session.Engine;
        long tick = engine.Tick;
        int quantum = engine.TravelQuantum;
        _clock.AdvanceElapsed(TimeSpan.FromSeconds(Math.Min(delta, .25)));
        if (engine.Tick == tick && engine.TravelQuantum == quantum) return;
        if (engine.Tick != tick) ReadEvents();
        Refresh();
        if (Complete) ExportRequestedReport();
    }

    private void ReadEvents()
    {
        // This scene has its own fixed exhibiting session. Ordinary player observations stay bilateral.
        foreach (var e in _session.Engine.EventsSince(_cursor))
        {
            _cursor = e.Sequence;
            if (e.Negotiation is { } proposal && proposal.Current.Terms is { Kind: TradeKind.Purchase } terms &&
                terms.Buyer == _buyer && terms.Seller == _supplier && (_thread is null || proposal.Id == _thread.Id))
            {
                _thread = proposal;
                bool accepted = proposal.Status == NegotiationStatus.Accepted;
                if (accepted) _destination = proposal.Current.Position;
                var heading = proposal.Status switch
                {
                    NegotiationStatus.Accepted => L("Принята версия", "Accepted version"),
                    NegotiationStatus.Rejected => L("Отклонена версия", "Rejected version"),
                    NegotiationStatus.Expired => L("Истекла версия", "Expired version"),
                    _ => proposal.Current.Version == 1 ? L("Запрос поставки", "Supply request") : L("Встречные условия", "Counteroffer")
                };
                _statusText = heading + $" v{proposal.Current.Version}";
                var deadline = accepted
                    ? L("Доставить до", "Deliver by") + $" t{e.Tick + terms.FulfillmentTicks}"
                    : L("Срок поставки", "Delivery window") + $" {GameDuration.Format(terms.FulfillmentTicks, _language)}";
                AddLine(e, _statusText, Terms(terms) + "\n" + deadline);
            }
            else if (_thread is { Status: NegotiationStatus.Accepted } acceptedThread)
            {
                var acceptedTerms = acceptedThread.Current.Terms;
                if (e.Type == "MovementStarted" && e.ActorId == _supplier && _delivered == 0 &&
                    _session.CommandTape.Any(c => c.Command.CommandId == e.CommandId && c.Command.Action.Kind == ActionKind.MoveTo &&
                        c.Command.Action.Target == _destination))
                {
                    _statusText = L("В пути", "In transit");
                    AddLine(e, _statusText, Terms(acceptedTerms) + $" · v{acceptedThread.Current.Version}\n" +
                        L("Доставить до", "Deliver by") + $" t{acceptedThread.ClosedTick + acceptedTerms.FulfillmentTicks}");
                }
                else if (e.Type == "DeliveryReceived" && e.EntityId == acceptedThread.ContractId)
                {
                    _delivered += e.Quantity;
                    _paid += e.AmountMinor;
                    _statusText = L("Доставлено", "Delivered") + $" {_delivered} / {acceptedTerms.Quantity} · " +
                        L("оплачено ", "paid ") + Coins(_paid);
                    if (e.ReasonCode == "Fulfilled")
                        AddLine(e, _statusText, Terms(acceptedTerms) + $" · v{acceptedThread.Current.Version}");
                }
                else if (e.Type == "DeliveryExpired" && e.EntityId == acceptedThread.ContractId)
                {
                    _statusText = L("Срок поставки истёк", "Delivery expired");
                    AddLine(e, _statusText, Terms(acceptedTerms));
                }
                else if (e.Type == "ProductionCompleted" && e.ActorId == _buyer && _delivered > 0)
                {
                    if (_produced == 0) AddLine(e, L("Мельница выпустила муку", "The mill made flour"),
                        $"{PlayerText.Item(_language, e.ItemId)} × {e.Quantity}");
                    _produced += e.Quantity;
                    _production.Text = L("Выпуск мельницы", "Mill output") + $" · {PlayerText.Item(_language, e.ItemId)} × {_produced}";
                }
            }
        }
    }

    private string Terms(TradeTerms terms) => $"{PlayerText.Item(_language, terms.ItemId)} × {terms.Quantity} · " +
        Coins(terms.UnitPriceMinor) + L(" за ед.", " per unit");

    private string Coins(long minor) => PlayerText.Money(minor, _language) + L(" мон.", " coins");

    private void AddLine(SimulationEvent e, string heading, string detail)
    {
        var title = $"t{e.Tick}   {NameOf(e.ActorId)} · {heading}";
        _lines.Add(new(e.Sequence, e.Tick, title, detail));
        var row = new PanelContainer();
        row.AddThemeStyleboxOverride("panel", CompactTabletDesign.Surface("e8eee5", 8));
        var content = new VBoxContainer();
        content.AddChild(Wrapped(title, 16));
        content.AddChild(Wrapped(detail, 15));
        row.AddChild(content);
        _feed.AddChild(row);
        _scroll.CallDeferred(ScrollContainer.MethodName.EnsureControlVisible, row);
    }

    private void Refresh()
    {
        _tick.Text = $"t{_session.Engine.Tick} / {_configuration.FinalTick}";
        _status.Text = _statusText;
        _pause.Disabled = Complete;
        _pause.Text = Complete ? L("Показ завершён", "Demonstration complete") :
            _running ? L("Пауза", "Pause") :
            _session.Engine.Tick == 0 ? L("Запустить", "Start") : L("Продолжить", "Resume");
        var frame = Presentation.Read(_scenario, _session.Engine, _configuration.HumanActorId);
        _stage.Show(frame with { Actors = frame.Actors.Where(a => !a.Human).ToArray() }, _session.Paused,
            0, "", false, _language, _session.Engine.TravelQuantum);
    }

    private void ExportRequestedReport()
    {
        var args = OS.GetCmdlineUserArgs();
        int option = Array.IndexOf(args, "--trade-demo-report");
        if (option < 0 || option + 1 >= args.Length) return;
        var report = new { _scenario.Seed, _session.Engine.Tick, StateHash = _session.Engine.ComputeStateHash(),
            StatusText = _status.Text, ProductionText = _production.Text, Lines = _lines };
        using var file = Godot.FileAccess.Open(args[option + 1], Godot.FileAccess.ModeFlags.Write);
        if (file is null) GD.PushError("Could not write trade demonstration report");
        else file.StoreString(JsonSerializer.Serialize(report, SimulationJson.Options));
    }

    private string NameOf(ParticipantId? actor) => actor is { } party ? WorldSkins.ActorName(party.Value, _language) : L("Система", "System");
    private string L(string ru, string en) => PlayerText.Local(_language, ru, en);

    private static Label Wrapped(string text, int size)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeFontSizeOverride("font_size", size);
        return label;
    }

    private static Button AddButton(Container parent, string name, string text, Action action)
    {
        var button = new Button { Name = name, Text = text, CustomMinimumSize = new(0, 38) };
        button.Pressed += action;
        parent.AddChild(button);
        return button;
    }
}

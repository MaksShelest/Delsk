using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Agents.Algorithmic;
using Agents.Llm;
using Simulation.Core;
using Simulation.Hosting;

internal record ModelRunConfiguration(HybridSettings? Policy = null, ModelRuntimeSettings? Runtime = null, OllamaSettings? Ollama = null, Dictionary<string,OllamaSettings?>? Bindings = null,
    OpenAiSettings? OpenAi = null, long[]? HybridActors = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? TimingPolicy = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    StrategySettings? Strategy = null);

/// <summary>Composition and external scheduling stay outside Core and controller code.</summary>
internal sealed class ModelServices : IAsyncDisposable
{
    private V18Strategy? _strategy;
    public void Observe(DecisionJournal? journal) {if (_strategy!=null) _strategy.Journal=journal;}
    public string Timing=>_strategy!.Timing;
    public object? StrategyDecisions=>_strategy?.Decisions;
    public bool Strategic=>_strategy!=null;
    public Task BeforeStep(Action heartbeat)=>_strategy!.BeforeStep(heartbeat);
    private ModelRuntime? _runtime;
    private SafetyAdapter? _safety;
    private RoutingAdapter? _router;
    private ModelRunConfiguration _config = new();
    private string _mode = "off";
    private string? _lifecyclePath;
    private string _endReason = "RunFailed";
    private bool _canUnload = true;
    private ModelDrain? _drain;
    private bool _rankedChoice;
    public object? QueueStatus
    {
        get
        {
            if (_strategy!=null) return _strategy.Status;
            if (_runtime is null) return null;
            var (active, waiting, ready, capacity) = _runtime.QueueStatus();
            return new { Active = active, Waiting = waiting, Ready = ready, Capacity = capacity, Metrics = _runtime.Snapshot() };
        }
    }
    public object? AppliedConfiguration => _strategy!=null?_strategy.Metadata: _runtime is null || _mode == "off" ? null : new
    {
        Version = 1, Provider = _rankedChoice ? "ranked-control" : _mode,
        Configuration = _config with
        {
            Runtime = AdvisoryConfiguration?.Runtime ?? _config.Runtime ?? new(),
            Policy = AdvisoryConfiguration?.Policy ?? _config.Policy ?? new()
        },
        OllamaTemperature = _config.Ollama?.Temperature
    };

    public object? Metadata => _strategy!=null?_strategy.Metadata: _runtime is null ? null : new
    {
        Mode = _rankedChoice ? "ranked-control" : _mode, Configuration = _config, Policy = HybridController.PolicyKind,
        PromptVersion = _config.TimingPolicy == LocalGameModel.AdvisoryTiming ? ModelPrompt.AdvisoryVersion : ModelPrompt.Version,
        // Имя тега не является digest. Серия измеряет его отдельно и не подставляет сюда.
        ModelDigest = (string?)null, ModelDigestReason = "not measured by the runner; research series records the measured digest",
        RamBytes = (long?)null, RamMeasurementReason = "not measured", Runtime = Environment.Version.ToString()
    };
    private LocalGameModel? AdvisoryConfiguration => _config.TimingPolicy == LocalGameModel.AdvisoryTiming
        ? LocalGameModel.Default with
        {
            Adapter = _config.Ollama ?? LocalGameModel.Default.Adapter,
            Runtime = _config.Runtime ?? LocalGameModel.Default.Runtime,
            Policy = _config.Policy ?? LocalGameModel.Default.Policy,
            RuntimeName = _config.OpenAi is null ? "ollama-http" : "openai-http",
            OpenAi = _config.OpenAi
        } : null;
    private void Setup(Dictionary<string, string> options, long[] actors, bool safety)
    {
        _rankedChoice = options.ContainsKey("--ranked-choice");
        _mode = safety ? "fake-s7" : options.GetValueOrDefault("--model-mode", "off");
        if (_mode is not ("off" or "ollama" or "openai" or "fake-s7") || !safety && _mode == "fake-s7") throw new ArgumentException("Invalid model mode");
        if (options.TryGetValue("--model-config", out var path))
        {
            if (new FileInfo(path).Length > 65536) throw new ArgumentException("Model configuration too large");
            _config = JsonSerializer.Deserialize<ModelRunConfiguration>(File.ReadAllText(path), SimulationJson.Options)
                ?? throw new ArgumentException("Empty model configuration");
        }
        if (_config.Strategy!=null)
        {
            if (_mode!="openai" || _config!=new ModelRunConfiguration(Strategy:_config.Strategy) ||
                options.ContainsKey("--ranked-choice") || options.ContainsKey("--series-model-lease"))
                throw new ArgumentException("Для стратегии V18 требуется отдельный профиль OpenAI");
            return;
        }
        if (_mode is "ollama" or "openai" && !options.ContainsKey("--model-config"))
            throw new ArgumentException("Live provider requires --model-config");
        if (_config.TimingPolicy is not (null or LocalGameModel.AdvisoryTiming) ||
            _config.TimingPolicy == LocalGameModel.AdvisoryTiming &&
            (_mode is not ("ollama" or "openai") || _config.Bindings is not null ||
             options.GetValueOrDefault("--model-wait") == "true" || options.ContainsKey("--model-study")))
            throw new ArgumentException("Advisory benchmark requires one live provider and no controlled model-wait protocol");
        if (_mode == "openai" && (_config.OpenAi is null || _config.Ollama is not null || _config.Bindings is not null) ||
            _mode == "ollama" && _config.OpenAi is not null)
            throw new ArgumentException("Model configuration does not match the provider");
        if (_config.HybridActors is { } selected && (selected.Length == 0 || selected.Distinct().Count() != selected.Length ||
            selected.Any(id => !actors.Contains(id)) || _config.Bindings is not null))
            throw new ArgumentException("Invalid hybrid actor selection");
        if (options.ContainsKey("--model-study") && (_mode == "off" || _config.Policy?.Enabled == false ||
            _config.Bindings is { } active && active.Values.All(b => b is null)))
            throw new ArgumentException("Model study requires at least one enabled hybrid actor");
        ILocalModelAdapter adapter;
        if (_config.Bindings is {} bindings && bindings.Keys.Any(k=>!long.TryParse(k,out long actor) || !actors.Contains(actor)))
            throw new ArgumentException("Model bindings must identify configured NPCs");
        if (_mode is "ollama" or "openai")
        {
            if (_rankedChoice)
            {
                var validation = new Dictionary<string, string>(options) { ["--validate-only"] = "true" };
                using var unusedTransport = new RoutingAdapter(_config, validation, _mode);
                adapter = new RankedChoiceAdapter();
            }
            else
            {
                _router = new RoutingAdapter(_config, options, _mode);
                adapter = _router;
            }
            _canUnload = options.GetValueOrDefault("--series-model-lease") != "true";
            if (!_rankedChoice && options.GetValueOrDefault("--validate-only") != "true")
                _lifecyclePath = Path.Combine(options.GetValueOrDefault("--output", "artifacts/cycle"), "model-lifecycle.json");
        }
        else if (safety) { _safety = new(); adapter = _safety; _config = new(new(ApplyDelayTicks: 5, DecisionTtlTicks: 5, MaximumRequestsPerPeriod: 1), new()); }
        else adapter = new UnavailableAdapter();
        var advisory = AdvisoryConfiguration;
        advisory?.Validate();
        _runtime = new(adapter, actors, advisory?.Runtime ?? _config.Runtime ?? new(), enabled: _mode != "off",
            advisory: advisory is not null, recordQueue: options.ContainsKey("--model-study"));
        if (options.GetValueOrDefault("--progress") == "true") _runtime.Measure();
    }
    public long Configure(GameSession session, ScenarioDefinition definition, string controllers, Dictionary<string, string> options, bool safety, EconomyProfile? economics = null, OrdinaryGameResolution? ordinary=null, bool algorithmicHuman=false)
    {
        var config = AutonomousRun.ReadConfiguration(definition, controllers, ordinary);
        Setup(options, config.Npcs.Select(p => p.ActorId).ToArray(), safety);
        if (_config.Strategy is {} strategy)
        {
            if (ordinary==null) throw new ArgumentException("Для исследования V18 требуется обычный старт");
            long horizon=AutonomousRun.Configure(session,definition,controllers,economics:economics,
                selfBallots:options.GetValueOrDefault("--human-ballot")=="self",ordinary:ordinary,algorithmicHuman:algorithmicHuman);
            _strategy=new(session,strategy,options,false);
            return horizon;
        }
        if (config.Npcs.Any(n => EntrepreneurController.IsEntrepreneur(config.Generations?.GetValueOrDefault(n.ActorId)) &&
            (_config.HybridActors==null || _config.HybridActors.Contains(n.ActorId))))
            throw new ArgumentException("Классический гибрид требует V1. Для V18 используйте стратегический профиль");
        var advisory = AdvisoryConfiguration;
        if (advisory is not null && ordinary is null) throw new ArgumentException("Advisory benchmark requires ordinary new-game options");
        var policy = _config.Policy ?? new();
        if (_mode == "off") policy = policy with { Enabled = false };
        if (config.ResearchActors?.Any(a => a.Template == "Medium+LLM" &&
            (!policy.Enabled || _config.HybridActors is { } ids && !ids.Contains(a.ActorId) ||
             _config.Bindings is { } bindings && bindings.GetValueOrDefault(a.ActorId.ToString()) is null)) == true)
            throw new ArgumentException("Для Medium + LLM требуется активная привязка модели");
        return AutonomousRun.Configure(session, definition, controllers, c =>
            c.Actor.Value == config.HumanActorId ||
            _config.HybridActors is { } selected && !selected.Contains(c.Actor.Value) ||
            _config.Bindings is { } b && (!b.TryGetValue(c.Actor.Value.ToString(), out var binding) || binding is null)
                ? c : new HybridController(c, _runtime!, advisory?.Policy ?? policy, advisory,
                    researchDiagnostics: options.ContainsKey("--model-study")),
            economics, options.GetValueOrDefault("--human-ballot") == "self", ordinary, algorithmicHuman);
    }
    public void Restore(GameSession session, Dictionary<string, string> options)
    {
        var actors = session.ControllerStates.Where(c => c.Kind == HybridController.PolicyKind).Select(c => c.Actor.Value).ToArray();
        if (actors.Length==0)
        {
            session.RestoreControllers(c=>c.Kind==SelfBallotController.Kind?SelfBallotController.Restore(c):AlgorithmPolicies.Restore(c));
            bool strategic=false;
            session.VisitControllers(c=>strategic|=c is EntrepreneurController {Clock:not null});
            if (strategic)
            {
                Setup(options,[],false);
                _strategy=new(session,_config.Strategy??throw new ArgumentException("Для продолжения нужен исходный профиль V18"),options,true);
                return;
            }
        }
        if (actors.Length == 0 && (options.ContainsKey("--model-mode") || options.ContainsKey("--model-config")))
            throw new ArgumentException("The checkpoint has no hybrid controllers");
        if (actors.Length > 0)
        {
            long human = session.Engine.Configuration().NewGame?.HumanActorId ?? 0;
            Setup(options, session.ControllerStates.Where(c => c.Kind != SelfBallotController.Kind && c.Actor.Value != human).Select(c => c.Actor.Value).ToArray(), false);
            var advisory = AdvisoryConfiguration;
            if (_config.Strategy!=null) throw new ArgumentException("Несовместимый профиль V18");
            if (session.ControllerStates.Where(c => c.Kind == HybridController.PolicyKind).Any(c =>
                (LocalGameModel.FromCheckpoint(c) is { IsAdvisory: true } saved ? saved : null) != advisory))
                throw new ArgumentException("Advisory benchmark configuration does not match checkpoint controllers");
            if (_config.HybridActors is { } selected && !selected.Order().SequenceEqual(actors.Order()))
                throw new ArgumentException("Model configuration does not match checkpoint controllers");
        }
        session.RestoreControllers(c => c.Kind == HybridController.PolicyKind ? HybridController.Restore(c, _runtime!, researchDiagnostics: options.ContainsKey("--model-study")) : c.Kind==SelfBallotController.Kind ? SelfBallotController.Restore(c) : AlgorithmPolicies.Restore(c));
    }
    public async Task<string> Availability()
    {
        if (_rankedChoice) return "Available";
        if (_router is null) return "RuntimeUnavailable";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(Math.Max(1000, (_config.Runtime ?? new()).TimeoutMilliseconds)));
        return await _router.Availability(timeout.Token).ConfigureAwait(false);
    }
    public void ProgressWaiting()=>_runtime?.ProgressWaiting();
    public async Task RunSafety(GameSession session, long finalTick)
    {
        while (session.Engine.Tick < finalTick)
        {
            session.Step();
            // A controlled fixture coordinates fake completions outside Step, never waiting in the world.
            if (session.Engine.Tick is 1 or 2)
            {
                int expected = (int)session.Engine.Tick;
                await Until(() => _safety!.Calls.Count >= expected && _runtime!.ActiveRequests == 0);
            }
            if (session.Engine.Tick == 3) await Until(() => _safety!.Calls.Count == 3);
            if (session.Engine.Tick == 6)
            { _safety!.ReleaseLate(); await Until(() => _runtime!.ActiveRequests == 0); }
        }
        CheckSafety(session);
    }
    public static void CheckSafety(GameSession session)
    {
        var resolved = session.ControllerTurnMetadata.Where(t => t.Decision.ModelTrace?.Resolution is "ModelResolved" or "FallbackResolved").ToArray();
        if (resolved.Length != 3 || resolved.Count(t => t.Decision.ModelTrace!.Resolution == "ModelResolved") != 1 ||
            resolved.Count(t => t.Decision.ModelTrace!.ReasonCode == "DecisionIdentityMismatch") != 1 ||
            resolved.Count(t => t.Decision.ModelTrace!.ReasonCode == "DecisionDeadline") != 1 ||
            resolved.Any(t => t.Tick + 1 != t.Decision.ModelTrace!.ApplyTick || t.CommandIds.Length != 1 ||
                session.Engine.Result(t.CommandIds[0])?.Status != ResultStatus.Accepted))
            throw new InvalidOperationException("S7 did not prove valid, invalid and late decisions at the common apply barrier");
    }
    private static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.ElapsedMilliseconds < 3000) await Task.Delay(1);
        if (!condition()) throw new InvalidOperationException("Fake model fixture exceeded its bound");
    }
    public async Task Stop(string reason)
    {
        if (_strategy!=null) await _strategy.Stop();
        _endReason = reason;
        _safety?.ReleaseLate();
        _drain ??= _runtime?.Stop();
        if (_drain is not null) await _drain.WaitAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_drain is null) await Stop(_endReason);
        if (_router is null) return;
        using var router = _router;
        if (_lifecyclePath is null) return;
        var rows = await router.Close(_endReason, _drain?.Cancelled ?? 0, _drain?.Active.IsCompleted ?? true, _canUnload);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_lifecyclePath)!);
            File.WriteAllText(_lifecyclePath, JsonSerializer.Serialize(rows, SimulationJson.Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Console.Error.WriteLine("Model lifecycle log: " + ex.Message); }
    }

    internal static async Task<int> HoldSeries(string[] args)
    {
        if (args.Length != 3 || args[1] is not ("ollama" or "openai")) return 1;
        try
        {
            if (new FileInfo(args[2]).Length > 65536) return 1;
            var config = JsonSerializer.Deserialize<ModelRunConfiguration>(File.ReadAllText(args[2]), SimulationJson.Options)
                ?? throw new ArgumentException("Missing model configuration");
            using var router = new RoutingAdapter(config, new(), args[1]);
            if (!router.Retain()) throw new IOException("ModelSeriesLeaseUnavailable");
            Console.WriteLine("ModelSeriesReady");
            await Console.In.ReadLineAsync();
            Console.WriteLine(JsonSerializer.Serialize(await router.Close("SeriesCompletedOrStopped", 0, true, true), SimulationJson.Options));
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
    private sealed class RoutingAdapter : ILocalModelAdapter, IDisposable
    {
        private readonly ILocalModelProvider? _default;
        private readonly Dictionary<long,OllamaAdapter> _bindings=[];
        private readonly StreamWriter? _transcripts;
        private readonly ModelRunConfiguration _logical;
        private bool _closed;
        public RoutingAdapter(ModelRunConfiguration config, Dictionary<string,string> options, string mode)
        {
            _logical=config;
            if (config.Bindings is null) _default = mode == "openai" ? new OpenAiAdapter(config.OpenAi!, trackUse: true, dispatch: Dispatch) : new OllamaAdapter(config.Ollama ?? new(), trackUse: true, dispatch: Dispatch);
            else
            {
                var bySettings = new Dictionary<OllamaSettings, OllamaAdapter>();
                foreach (var (actor, binding) in config.Bindings)
                {
                    if (binding is null) continue;
                    if (!bySettings.TryGetValue(binding, out var provider))
                    {
                        provider = new(binding, trackUse: true, dispatch: Dispatch);
                        bySettings.Add(binding, provider);
                    }
                    _bindings.Add(long.Parse(actor), provider);
                }
            }
            if ((options.GetValueOrDefault("--research") == "true" || options.GetValueOrDefault("--progress") == "true" || options.ContainsKey("--model-study")) && options.GetValueOrDefault("--validate-only") != "true")
            {
                string directory=options.GetValueOrDefault("--output","artifacts/cycle");Directory.CreateDirectory(directory);
                _transcripts=new(new FileStream(Path.Combine(directory,"model-transcripts.jsonl"),FileMode.Create,FileAccess.Write,FileShare.Read),new System.Text.UTF8Encoding(false)){AutoFlush=true};
            }
        }
        private IEnumerable<ILocalModelProvider> Providers => _default is null ? _bindings.Values.Distinct() : [_default];
        internal bool Retain() => Providers.All(provider => provider.Retain());
        internal async Task<ModelShutdown[]> Close(string reason, int cancelled, bool drained, bool allowUnload)
        {
            var results = new List<ModelShutdown>();
            foreach (var provider in Providers) results.Add(await provider.CloseUsageAsync(reason, cancelled, drained, allowUnload));
            return results.ToArray();
        }
        internal async Task<string> Availability(CancellationToken token)
        {
            if (_default is not null) return await _default.CheckAvailabilityAsync(token).ConfigureAwait(false);
            foreach (var adapter in _bindings.Values.Distinct())
            {
                string status = await adapter.CheckAvailabilityAsync(token).ConfigureAwait(false);
                if (status != "Available") return status;
            }
            return _bindings.Count == 0 ? "ModelMissing" : "Available";
        }
        public async Task<ModelReply> CompleteAsync(ModelRequest request,CancellationToken cancellationToken)
        {
            var chat=_logical.OpenAi;
            var local=_logical.Bindings?.GetValueOrDefault(request.ActorId.ToString())??_logical.Ollama??new();
            Transcript(new {Tick=request.RequestedTick,ActorId=request.ActorId,Request=request,Status="Requested",
                Provider=chat==null?"Ollama":"OpenAI-compatible",Model=chat?.Model??local.Model,
                Generation=new {Temperature=chat?.Temperature??local.Temperature,
                    MaximumOutputTokens=chat?.MaximumOutputTokens??local.MaximumOutputTokens,
                    Seed=chat==null?local.Seed:chat.Seed},SystemMessage=(string?)null});
            var adapter=_bindings.GetValueOrDefault(request.ActorId)??_default;
            ModelReply reply;
            if(adapter is null)reply=new(null,"ModelDisabled");
            else if(Environment.GetEnvironmentVariable("DELSK_SLOTS") is null)
                reply=await adapter.CompleteAsync(request,cancellationToken).ConfigureAwait(false);
            else
            {
                var open=_logical.OpenAi;
                OllamaSettings? settings=open is null
                    ? _logical.Bindings?.GetValueOrDefault(request.ActorId.ToString())??_logical.Ollama??new()
                    : null;
                try
                {
                    using var slot=await ExecutorSlot.Acquire(request,settings,open,cancellationToken);
                    using ILocalModelProvider? alternate=slot.Endpoint==(settings?.Endpoint??open!.Endpoint) && slot.Threads is null
                        ? null : settings is null
                            ? new OpenAiAdapter(open! with {Endpoint=slot.Endpoint,Lifecycle=null},trackUse:true,dispatch:Dispatch)
                            : new OllamaAdapter(settings with {Endpoint=slot.Endpoint,Lifecycle=null},trackUse:true,dispatch:Dispatch,
                                managedThreads:slot.Threads,retainManaged:slot.Hold);
                    reply=await (alternate??adapter).CompleteAsync(request,cancellationToken).ConfigureAwait(false);
                    await slot.Complete(reply.Outcome,cancellationToken);
                }
                catch(Exception error) when(error is IOException or System.Net.Sockets.SocketException){reply=new(null,"ModelUnavailable");}
            }
            Transcript(new {Version=2,Tick=request.RequestedTick,ActorId=request.ActorId,DecisionId=request.DecisionId,Reply=reply,ObservedAt=DateTimeOffset.UtcNow,Status="Completed"});
            return reply;
        }
        private void Dispatch(ModelRequest request, string model) =>
            Transcript(new { Version=2, Tick=request.RequestedTick, ActorId=request.ActorId, request.DecisionId, Model=model, SentAt=DateTimeOffset.UtcNow, Status="Dispatched" });
        private void Transcript(object row){if(_transcripts is not null)lock(_transcripts){if(!_closed)_transcripts.WriteLine(JsonSerializer.Serialize(row,SimulationJson.Options));}}
        public void Dispose(){_default?.Dispose();foreach(var adapter in _bindings.Values.Distinct())adapter.Dispose();if(_transcripts is not null)lock(_transcripts){_closed=true;_transcripts.Dispose();}}
    }
    private sealed class UnavailableAdapter : ILocalModelAdapter
    { public Task<ModelReply> CompleteAsync(ModelRequest request, CancellationToken cancellationToken) => Task.FromResult(new ModelReply(null, "ModelUnavailable")); }
    private sealed class RankedChoiceAdapter : ILocalModelAdapter
    {
        public Task<ModelReply> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var best = request.Options.MaxBy(option => option.Utility)!;
            var intent = new ModelIntent(request.DecisionId, request.ActorId, request.ObservationVersion,
                request.SessionEpoch, best.Id, "Deterministic maximum utility");
            return Task.FromResult(new ModelReply(JsonSerializer.Serialize(intent, SimulationJson.Options), Model: "ranked-control"));
        }
    }
    private sealed class SafetyAdapter : ILocalModelAdapter
    {
        public ConcurrentQueue<ModelRequest> Calls { get; } = new();
        private readonly TaskCompletionSource<ModelReply> _late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ModelRequest? _lateRequest;
        private static string Reply(ModelRequest r, long? actor = null) => JsonSerializer.Serialize(new ModelIntent(
            r.DecisionId, actor ?? r.ActorId, r.ObservationVersion, r.SessionEpoch, r.Options.First(p => p.Id != "hold").Id, "Controlled S7 choice"), SimulationJson.Options);
        public Task<ModelReply> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            if (request.ActorId == 4) _lateRequest = request;
            Calls.Enqueue(request);
            if (request.ActorId == 2) return Task.FromResult(new ModelReply(Reply(request), Model: "fake-s7"));
            if (request.ActorId == 3) return Task.FromResult(new ModelReply(Reply(request, 999), Model: "fake-s7"));
            return _late.Task; // Deliberately ignores cancellation to test late delivery.
        }
        public void ReleaseLate() => _late.TrySetResult(new(_lateRequest is { } r ? Reply(r) : "{}", Model: "fake-s7"));
    }
}

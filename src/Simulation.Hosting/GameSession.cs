using System.Text.Json.Serialization;
using Simulation.Core;

namespace Simulation.Hosting;

public enum ResearchMode { Scientific, Fast }
public enum SampleHashStatus { Computed, SkippedFast, Unavailable }

public record RecordedCommand(long SubmittedAtTick, ParticipantId AuthenticatedActor, CommandEnvelope Command,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int TravelQuantum = 0);
/// <summary>
/// Срез тика. Четвёртое поле — баланс счёта Treasury в minor, не расход энергии.
/// В checkpoint имя JSON остаётся energyExpenseMinor: старые сохранения читаются без миграции.
/// </summary>
public record TickSample(long Tick, long ParticipantCashMinor, long WageExpenseMinor,
    [property: JsonPropertyName("energyExpenseMinor")] long TreasuryBalanceMinor,
    long Harvested, long Produced, long Exported, string? StateHash, long Population, long Unemployed,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? PublicJobs=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] SampleHashStatus HashStatus = SampleHashStatus.Computed);
public record LaborSample(long Tick, EmploymentView[] EmploymentGroups);

/// <summary>Common adapter for console and future client. The core owns every game rule.</summary>
public sealed partial class GameSession(SimulationEngine engine, string sessionId = "s1", Action? beforeStep = null,
    ResearchMode researchMode = ResearchMode.Scientific)
{
    public ResearchMode ResearchMode { get; } = Enum.IsDefined(researchMode) ? researchMode :
        throw new ArgumentOutOfRangeException(nameof(researchMode));
    public bool PerTickHashes => ResearchMode == ResearchMode.Scientific;
    public string ModeId => PerTickHashes ? "scientific" : "fast";

    private readonly Dictionary<long, long> _sequences = [];
    private readonly List<RecordedCommand> _tape = [];
    private readonly List<TickSample> _samples = [];
    private readonly List<LaborSample> _laborSamples = [];
    public SimulationEngine Engine { get; } = engine.ConfigureHashCache(researchMode == ResearchMode.Scientific);
    public SessionMeasurements? Measurements {get;set;}
    public string SessionId { get; } = sessionId;
    public long SessionEpoch { get; private set; } = 1;
    public event Action<GameSession>? TickCompleted;
    public event Action<WorldView>? StateSampled;
    // Только для агрегатного исследования без сохранений. Все команды, фазы и проверки Core сохраняются.
    internal Action<WorldView>? AggregateOnly { get; set; }
    internal event Action<StepTiming>? StepMeasured;
    public bool Paused { get; private set; }
    public RecordedCommand[] CommandTape => _tape.ToArray();
    internal bool IndexedHistory { get; set; }
    internal bool PipelineHashes { get; set; }
    private Task<string>? _sampleHash;
    public TickSample[] Samples { get { CompleteSample(); return _samples.ToArray(); } }

    // Незавершённый срез виден только владельцу списка. Чтение, сохранение,
    // немедленная команда и публикация следующей строки сначала завершают его.
    internal void CompleteSample()
    {
        if (_sampleHash is not { } pending) return;
        var mark = Measurements?.Start() ?? default;
        _samples[^1] = _samples[^1] with { StateHash = pending.GetAwaiter().GetResult() };
        _sampleHash = null;
        Measurements?.End("hash-wait", mark);
    }
    public LaborSample[] LaborSamples => _laborSamples.Select(s => s with { EmploymentGroups = s.EmploymentGroups.ToArray() }).ToArray();
    public string Send(ParticipantId actor, GameAction action, long delayTicks = 1, long ttlTicks = 10)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(delayTicks);
        ArgumentOutOfRangeException.ThrowIfNegative(ttlTicks);
        long sequence = checked(_sequences.GetValueOrDefault(actor.Value) + 1);
        bool ballot = Engine.WaitingForBallots && action.Kind == ActionKind.SetVoteChoice;
        bool serviceDecision=Paused&&Engine.HasDeliveryServices&&Engine.Tick>0&&ActionPolicy.IsServiceDecision(action.Kind);
        long notBefore = ballot||serviceDecision ? Engine.Tick : checked(Engine.Tick + delayTicks);
        var envelope = new CommandEnvelope($"{SessionId}:{actor.Value}:{sequence}", actor, sequence,
            Engine.Tick, notBefore, ballot||serviceDecision ? notBefore : checked(notBefore + ttlTicks), action);
        var immediate = Submit(actor, envelope);
        if (immediate is { Status: ResultStatus.Rejected } && Engine.Result(envelope.CommandId) is null)
            throw new InvalidOperationException($"Submission rejected: {immediate.ReasonCode}");
        return envelope.CommandId;
    }
    public CommandResult? Submit(ParticipantId actor, CommandEnvelope command)
    {
        _tape.Add(new(Engine.Tick, actor, command, Engine.TravelQuantum));
        _sequences[actor.Value] = Math.Max(_sequences.GetValueOrDefault(actor.Value), command.LocalSequence);
        var result = Engine.Enqueue(actor, command);
        if (result is not null && _samples.Count > 0 && _samples[^1].Tick == Engine.Tick)
        {
            CompleteSample();
            var sample = _samples[^1] with { StateHash = PerTickHashes ? Engine.ComputeStateHash() : null,
                HashStatus = PerTickHashes ? SampleHashStatus.Computed : SampleHashStatus.SkippedFast };
            if(command.NotBeforeTick==Engine.Tick&&ActionPolicy.IsServiceDecision(command.Action.Kind))
            {
                var state=Engine.Inspect();sample=sample with{
                    ParticipantCashMinor=state.Accounts.Single(a=>a.Id==state.Participants[0].AccountId).BalanceMinor,
                    WageExpenseMinor=Engine.ResearchPayrollMinor,
                    TreasuryBalanceMinor=state.Accounts.Single(a=>a.Kind=="Treasury").BalanceMinor};
            }
            _samples[^1]=sample;
        }
        return result;
    }
    public void Step()
    {
        if (Engine.WaitingForBallots) { SubmitPlaybackInputs(); PumpVoting(); return; }
        if (Paused) return;
        if (Engine.TickLimitReached) throw new InvalidOperationException("Scenario tick limit reached");
        if (!_closingTravelTick && (PlaybackUsesTravel||Engine.UsesRoadTraffic)) { CompleteTravelTick(); return; }
        beforeStep?.Invoke();
        SubmitPlaybackInputs();
        bool measured = StepMeasured is not null;
        long start = measured ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        SubmitControllerInputs();
        long coreStart = measured ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var coreMark=Measurements?.Start()??default;
        Engine.Step();
        Measurements?.End("core-step",coreMark);
        long sampleStart = measured ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var sampleMark=Measurements?.Start()??default;
        var inspectMark=Measurements?.Start()??default;
        var state = Engine.Inspect();
        Measurements?.End("inspect-sample",inspectMark);
        if (AggregateOnly is { } collect) { collect(state); return; }
        CompleteSample();
        var actor = state.Participants[0];
        _samples.Add(new(state.Tick, state.Accounts.Single(a => a.Id == actor.AccountId).BalanceMinor,
            Engine.ResearchPayrollMinor,
            state.Accounts.Single(a => a.Kind == "Treasury").BalanceMinor,
            state.Flows.Sum(f => f.Harvested), state.Flows.Sum(f => f.Produced),
            state.Flows.Sum(f => f.Exported), PerTickHashes ? MeasuredStateHash(state) : null,
            state.Population, state.Unemployed, Engine.ResearchPublicJobs,
            PerTickHashes ? SampleHashStatus.Computed : SampleHashStatus.SkippedFast));
        var groups=state.EmploymentGroups;
        if (IndexedHistory && _laborSamples.Count!=0)
        {
            var prior=_laborSamples[^1].EmploymentGroups;
            if (groups.AsSpan().SequenceEqual(prior)) groups=prior;
            else
                for (int i=0;i<Math.Min(groups.Length,prior.Length);i++)
                    if (groups[i]==prior[i]) groups[i]=prior[i];
        }
        _laborSamples.Add(new(state.Tick,groups));
        SampleControllers(state);
        StateSampled?.Invoke(state);
        Measurements?.End("sampling-including-hash",sampleMark);
        TickCompleted?.Invoke(this);
        if (measured) StepMeasured?.Invoke(new(
            System.Diagnostics.Stopwatch.GetElapsedTime(start,coreStart).TotalMilliseconds,
            System.Diagnostics.Stopwatch.GetElapsedTime(coreStart,sampleStart).TotalMilliseconds,
            System.Diagnostics.Stopwatch.GetElapsedTime(sampleStart).TotalMilliseconds));
    }
    // Хеш взят из фактической границы сохранения или финального экспорта.
    internal void RecordBoundaryHash(string hash)
    {
        if (!PerTickHashes && Engine.TravelQuantum == 0 && _samples.Count > 0 && _samples[^1].Tick == Engine.Tick)
            _samples[^1] = _samples[^1] with { StateHash = hash, HashStatus = SampleHashStatus.Computed };
    }

    private string MeasuredStateHash(WorldView state)
    {
        var mark = Measurements?.Start() ?? default;
        if (PipelineHashes && !Engine.WaitingForBallots)
        {
            var recorder = Measurements;
            var part = mark;
            _sampleHash = Engine.StartSampleHash(state, recorder is null ? null : (name, bytes) =>
            {
                if (recorder.Detailed)
                {
                    recorder.End("hash-" + name, part);
                    if (bytes != 0) recorder.Count("canonicalBytes", bytes);
                    part = recorder.Start();
                }
                if (name == "sha256") recorder.End("state-hash", mark);
            });
            return string.Empty;
        }
        string hash = Measurements is { Detailed: true } profile
            ? DetailedHash(state, profile) : Engine.ComputeStateHash(state);
        Measurements?.End("state-hash",mark);
        return hash;
    }
    private string DetailedHash(WorldView state, SessionMeasurements profile)
    {
        var part = profile.Start();
        return Engine.ComputeStateHash(state, (name, bytes) =>
        {
            profile.End("hash-" + name, part);
            if (bytes != 0) profile.Count("canonicalBytes", bytes);
            part = profile.Start();
        });
    }

    // Изолированный срез после остановки таймера игры. Секции вложены, их времена не суммируются.
    internal void ProfileHashSections()
    {
        if (Measurements is not { Detailed: true } profile) return;
        var view = Engine.Inspect();
        var payload = Engine.StatePayload(view);
        void Size(string name, object value)
        {
            var mark = profile.Start();
            int length = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, SimulationJson.Options).Length;
            profile.End("section-" + name, mark);
            profile.Count("bytes-" + name, length);
        }
        foreach (string field in new[] { "Commands", "Results", "Requests", "Ledger", "World" })
            Size(field, payload.GetType().GetProperty(field)!.GetValue(payload)!);
        Size("offers", view.CapitalOffers);
        if (view.CapitalDemand is { } demand) Size("demand", demand);
    }
    public void SetPaused(bool paused)
    {
        if(paused&&!Paused&&Engine.UsesFreeVehicleControl)
            foreach(var p in Engine.Inspect().Participants)
            {var travel=Engine.TravelOf(p.Id);if(travel.HeadingX!=0||travel.HeadingZ!=0)SetTravelHeading(p.Id,0,0);}
        Paused=paused;
    }
    public void SetTravelHeading(ParticipantId actor, int x, int z)
    {
        if (x is < -1 or > 1 || z is < -1 or > 1) throw new ArgumentOutOfRangeException(nameof(x));
        long sequence = checked(_sequences.GetValueOrDefault(actor.Value) + 1);
        var envelope = new CommandEnvelope($"{SessionId}:{actor.Value}:{sequence}", actor, sequence,
            Engine.Tick, Engine.Tick, Engine.Tick, new GameAction(ActionKind.SetTravelHeading, new Cell(x, z)));
        Engine.SetTravelHeading(actor, x, z);
        _sequences[actor.Value] = sequence;
        _tape.Add(new(Engine.Tick, actor, envelope, Engine.TravelQuantum));
    }

    public void AdvanceTravelQuantum()
    {
        if (Engine.WaitingForBallots) { SubmitPlaybackInputs(); PumpVoting(); return; }
        if (Paused) return;
        if (Engine.TickLimitReached) throw new InvalidOperationException("Scenario tick limit reached");
        SubmitPlaybackInputs();
        var mark=Measurements?.Start()??default;
        bool closes=Engine.MoveTravelQuantum();
        Measurements?.End("travel-quantum",mark);
        if (closes)
        {
            _closingTravelTick = true;
            try { Step(); }
            finally { _closingTravelTick = false; }
        }
    }

    public void CompleteTravelTick()
    {
        if (Paused) return;
        int guard = 0;
        do
        {
            AdvanceTravelQuantum();
            if (++guard > SimulationEngine.TravelQuantaPerTick)
                throw new InvalidOperationException("Travel tick did not close");
        }
        while (Engine.TravelQuantum != 0);
    }

    public static GameSession Replay(ScenarioDefinition definition, RecordedCommand[] tape, long finalTick,ResearchModification[]? modifications=null)
    {
        if (finalTick < 0 || finalTick > definition.MaxTicks || tape.Any(x => x.SubmittedAtTick < 0 || x.SubmittedAtTick > finalTick))
            throw new ArgumentException("Invalid replay horizon");
        var session = new GameSession(new SimulationEngine(definition), "replay");
        session._researchPlayback=modifications??[];
        session.ConfigurePlayback(tape, finalTick);
        while (session.Engine.Tick < finalTick)
        {
            long prior = session.Engine.Tick;
            session.Step();
            if (session.Engine.Tick == prior && session.Engine.WaitingForBallots)
                throw new InvalidOperationException("Replay requires recorded ballots at the frozen boundary");
        }
        session.FlushPlaybackBoundary();
        return session;
    }
}

/// <summary>The caller supplies monotonic elapsed time; nothing in the core reads real time.</summary>
public sealed class TickScheduler
{
    private readonly GameSession _session;
    private readonly long _tickDuration;
    private readonly long _quantumDuration;
    private long _accumulator;
    private readonly Func<bool>? _controllerBarrier;
    public TickScheduler(GameSession session, TimeSpan? tickDuration = null, Func<bool>? controllerBarrier=null)
    {
        _session = session; _controllerBarrier=controllerBarrier; _tickDuration = (tickDuration ?? TimeSpan.FromSeconds(1)).Ticks;
        if (_tickDuration <= 0 || _tickDuration % SimulationEngine.TravelQuantaPerTick != 0)
            throw new ArgumentException("Tick duration must be positive and divide into equal travel quanta");
        _quantumDuration = _tickDuration / SimulationEngine.TravelQuantaPerTick;
    }
    public void Headless(long count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        for (long i = 0; i < count && !_session.Paused; i++) _session.Step();
    }
    public void AdvanceElapsed(TimeSpan elapsed)
    {
        if (elapsed.Ticks < 0) throw new ArgumentException("Elapsed time cannot be negative");
        if (_session.Engine.WaitingForBallots) { _accumulator=0; _session.PumpVoting(); return; }
        if (_session.Paused || _controllerBarrier?.Invoke()==true) { _accumulator = 0; return; }
        _accumulator = checked(_accumulator + elapsed.Ticks);
        while (_accumulator >= _quantumDuration)
        { _session.AdvanceTravelQuantum(); _accumulator -= _quantumDuration;
          if (_session.Engine.WaitingForBallots || _controllerBarrier?.Invoke()==true) { _accumulator=0; break; } }
    }
    public void SetPaused(bool paused)
    { _accumulator = 0; _session.SetPaused(paused); }
}

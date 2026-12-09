using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Считает наблюдавшиеся тики по состояниям Core после шага.</summary>
internal sealed class EconomyDiagnostics : IDisposable
{
    private readonly record struct Unit(long Actor, long Enterprise, long Id, string Kind);
    private readonly record struct Status(string Reason, long BatchId, long Work, long Completed);
    private sealed class History(long tick)
    {
        public long First { get; } = tick;
        public long Last { get; set; }
        public Status? Previous { get; set; }
        public long AdvancedTicks { get; set; }
        public Dictionary<string, long> TicksByReason { get; } = new(StringComparer.Ordinal);
    }
    private sealed class Phase
    {
        public long Ticks { get; set; }
        public long WorkshopTicks { get; set; }
        public long AdvancedWorkshopTicks { get; set; }
        public long EmployedTicks { get; set; }
        public long OutputUnits { get; set; }
        public Dictionary<string, long> TicksByReason { get; } = new(StringComparer.Ordinal);
    }

    private readonly GameSession _session;
    private readonly string _output;
    private readonly Dictionary<Unit, History> _histories = [];
    private readonly Dictionary<ElectionMode, Phase> _phases = [];
    private readonly long _startingTick;
    private long _observedTicks;
    private long _previousOutput;

    public EconomyDiagnostics(GameSession session, string output)
    {
        _session = session;
        _output = output;
        _startingTick = session.Engine.Tick;
        Observe(session.Engine.Inspect(), count: false);
        _session.StateSampled += OnState;
    }

    private void OnState(WorldView state) => Observe(state, count: true);

    private void Observe(WorldView state, bool count)
    {
        long output = state.Flows.Sum(f => f.Produced);
        Phase? phase = null;
        if (count)
        {
            _observedTicks++;
            if (!_phases.TryGetValue(state.Elections.Mode, out phase)) _phases.Add(state.Elections.Mode, phase = new Phase());
            phase.Ticks++;
            phase.EmployedTicks += state.Population - state.Unemployed;
            phase.OutputUnits += output - _previousOutput;
        }
        _previousOutput = output;
        foreach (var enterprise in state.Enterprises)
        {
            long actor = enterprise.OwnerId.Value, id = enterprise.Id.Value;
            if (enterprise.Workshops.IsDefaultOrEmpty)
                Add(new(actor, id, id, "workshop"),
                    new(enterprise.ReasonCode, enterprise.BatchId, enterprise.WorkDone, enterprise.CompletedBatches));
            else
                foreach (var unit in enterprise.Workshops)
                    Add(new(actor, id, unit.Id, "workshop"),
                        new(unit.ReasonCode, unit.BatchId, unit.WorkDone, unit.CompletedBatches));
        }
        foreach (var machine in state.Equipment)
            Add(new(machine.OwnerId.Value, 0, machine.Id.Value, "equipment"),
                new(machine.ReasonCode, machine.CycleId, machine.WorkDone, machine.CompletedCycles));

        void Add(Unit unit, Status status)
        {
            if (!_histories.TryGetValue(unit, out var history))
                _histories.Add(unit, history = new(state.Tick));
            if (count)
            {
                string reason = string.IsNullOrEmpty(status.Reason) ? "Unspecified" : status.Reason;
                history.TicksByReason[reason] = history.TicksByReason.GetValueOrDefault(reason) + 1;
                bool advanced = history.Previous is { } previous && history.Last == state.Tick - 1 &&
                    (status.Completed > previous.Completed || status.BatchId == previous.BatchId && status.Work > previous.Work ||
                     status.BatchId != previous.BatchId && status.Work > 0);
                if (advanced) history.AdvancedTicks++;
                if (phase is not null && unit.Kind == "workshop")
                {
                    phase.WorkshopTicks++;
                    if (advanced) phase.AdvancedWorkshopTicks++;
                    phase.TicksByReason[reason] = phase.TicksByReason.GetValueOrDefault(reason) + 1;
                }
            }
            history.Previous = status;
            history.Last = state.Tick;
        }
    }

    public void Write(string status)
    {
        var state = _session.Engine.Inspect();
        var engine = _session.Engine;
        var data = new
        {
            Version = 1, Status = status, StartingTick = _startingTick, state.Tick, ObservedTicks = _observedTicks,
            StateHash = engine.ComputeStateHash(), Valuation = engine.PublicEconomy().ValuationVersion, Phases = _phases,
            Participants = state.Participants.Select(p => new { Actor = p.Id.Value, Capital = engine.CapitalOf(p.Id) }),
            ExpansionQuotes=state.Buildings.Where(b=>b.Kind==BuildingKind.Production)
                .Select(b=>new { Actor=b.OwnerId.Value, Quote=engine.QuoteExpansion(b.OwnerId,b.Id) })
                .Where(e=>e.Quote is not null),
            Units = _histories.Select(pair => new
            {
                pair.Key.Actor, pair.Key.Enterprise, pair.Key.Id, pair.Key.Kind,
                FirstTick = pair.Value.First, LastTick = pair.Value.Last,
                pair.Value.AdvancedTicks, pair.Value.TicksByReason
            })
        };
        Directory.CreateDirectory(_output);
        string path = Path.Combine(_output, "economy-diagnostics.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(data, SimulationJson.Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public void Dispose() => _session.StateSampled -= OnState;
}

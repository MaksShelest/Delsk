using System.Text.Json;
using System.Globalization;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Считает наблюдавшиеся тики по состояниям Core после шага.</summary>
internal sealed class EconomyDiagnostics : IDisposable
{
    private readonly record struct Unit(long Actor, long Enterprise, long Id, string Kind);
    private readonly record struct Status(string Reason, long BatchId, long Work, long Completed);
    // Учитываем интервалы без продвижения, даже если причина внутри интервала менялась.
    private sealed class Downtime
    {
        public long Current { get; set; }
        public long Longest { get; set; }
        public long NoSpace { get; set; }
        public long LongestNoSpace { get; set; }
        public Dictionary<string, long> ByReason { get; init; } = new(StringComparer.Ordinal);

        public void Sample(bool working, string reason)
        {
            Current = working ? 0 : Current + 1;
            Longest = Math.Max(Longest, Current);
            NoSpace = !working && reason == "NoOutputSpace" ? NoSpace + 1 : 0;
            LongestNoSpace = Math.Max(LongestNoSpace, NoSpace);
            if (!working) ByReason[reason] = ByReason.GetValueOrDefault(reason) + 1;
        }
    }
    private sealed class VehicleActivity
    {
        public long AutomaticTrips { get; set; }
        public long HandlingTicks { get; set; }
        public Downtime Idle { get; init; } = new();
    }
    private sealed class History(long tick)
    {
        public long First { get; } = tick;
        public long Last { get; set; }
        public Status? Previous { get; set; }
        public long AdvancedTicks { get; set; }
        public Dictionary<string, long> TicksByReason { get; } = new(StringComparer.Ordinal);
        public Downtime Idle { get; init; } = new();
        public long PersonalTicks { get; set; }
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
    private sealed record UnitSnapshot(Unit Unit, long First, long Last, Status? Previous, long AdvancedTicks,
        Dictionary<string, long> TicksByReason, Downtime? Idle = null, long PersonalTicks = 0);
    private sealed record PhaseSnapshot(ElectionMode Mode, long Ticks, long WorkshopTicks, long AdvancedWorkshopTicks,
        long EmployedTicks, long OutputUnits, Dictionary<string, long> TicksByReason);
    private sealed record RecoverySnapshot(int Version, long StartingTick, long Tick, string StateHash, long ObservedTicks,
        long PreviousOutput, UnitSnapshot[] Units, PhaseSnapshot[] Phases,
        MovementReport? Movement = null, long MotionStart = 0, Dictionary<long, VehicleActivity>? Vehicles = null,
        Dictionary<long, long>? CartTicks = null, IndustrialHistory? Industrial = null, TransportMeasurements? Freight = null, long? LegacyThrough = null,
        MarketMeasurements.Snapshot? Market = null);

    private readonly TransportMeasurements _freight = new();

    private readonly MarketMeasurements? _market;
    private readonly GameSession _session;
    private readonly IndustrialMeasurements _industrial;
    private readonly string _output;
    private readonly Dictionary<Unit, History> _histories = [];
    private readonly Dictionary<ElectionMode, Phase> _phases = [];
    private readonly long _startingTick;
    private readonly long? _legacyThrough;
    private readonly MovementMonitor _movement = new();
    private readonly long _motionStart;
    private readonly Dictionary<long, VehicleActivity> _vehicles = [];
    private readonly Dictionary<long, long> _cartTicks = [];
    private readonly Dictionary<long, long> _completedTrips = [];
    private readonly Dictionary<long, LogisticsView> _lines = [];
    private readonly HashSet<long> _equipment = [];
    private long _observedTicks;
    private long _previousOutput;

    public EconomyDiagnostics(GameSession session, string output, string? checkpoint = null)
    {
        _session = session;
        _output = output;
        _motionStart = _startingTick = session.Engine.Tick;
        var initial = session.Engine.Inspect();
        IndustrialHistory? savedHistory = null;
        MarketMeasurements.Snapshot? savedMarket = null;
        Observe(initial, count: false);
        // Обе страницы восстановления принадлежат одному слоту. При явной загрузке
        // резервной копии история экономики имеет имя основного слота и прежний тик.
        if (checkpoint is not null && checkpoint.EndsWith(".bak",StringComparison.Ordinal) &&
            !File.Exists(RecoveryPath(checkpoint,session.Engine.Tick)))
            checkpoint=checkpoint[..^4];
        if (checkpoint is not null && File.Exists(RecoveryPath(checkpoint, session.Engine.Tick)))
        {
            var snapshot = JsonSerializer.Deserialize<RecoverySnapshot>(
                File.ReadAllText(RecoveryPath(checkpoint, session.Engine.Tick)), SimulationJson.Options);
            if (snapshot is null || snapshot.Version is not (1 or 2 or 3) ||
                snapshot.Version==3 && (snapshot.Market is not null)!=session.Engine.EconomyRules.FreeTrade ||
                snapshot.Tick != session.Engine.Tick ||
                snapshot.StateHash != session.Engine.ComputeStateHash() || snapshot.StartingTick + snapshot.ObservedTicks != snapshot.Tick)
                throw new InvalidDataException("RecoveryEconomyDiagnosticsMismatch");
            // В версии 1 отсутствовали счётчики автопланов и общественных рабочих мест.
            // Переходные файлы с этими полями распознаём по наличию самих измерений.
            _legacyThrough = snapshot.Version==1 && snapshot.Industrial?.Windows.LastOrDefault()?.PublicStaffTicks==null
                && session.Engine.EconomyRules.Industry!=null ? snapshot.Tick : snapshot.LegacyThrough;
            savedHistory = snapshot.Industrial;
            if (snapshot.Version==3) savedMarket=snapshot.Market;
            _startingTick = snapshot.StartingTick;
            _observedTicks = snapshot.ObservedTicks;
            _previousOutput = snapshot.PreviousOutput;
            if (snapshot.Movement is { } saved)
            {
                if (saved.Tick != session.Engine.Tick) throw new InvalidDataException("RecoveryMovementTickMismatch");
                _movement = new(saved);
                _motionStart = snapshot.MotionStart;
                _vehicles = snapshot.Vehicles ?? [];
                _freight = snapshot.Freight ?? new() { Cursor = session.Engine.HistoryCounts.Events };
                _cartTicks = snapshot.CartTicks ?? [];
            }
            _histories.Clear();
            foreach (var row in snapshot.Units)
            {
                var history = new History(row.First) { Last = row.Last, Previous = row.Previous, AdvancedTicks = row.AdvancedTicks,
                    Idle = row.Idle ?? new(), PersonalTicks = row.PersonalTicks };
                foreach (var pair in row.TicksByReason) history.TicksByReason.Add(pair.Key, pair.Value);
                _histories.Add(row.Unit, history);
            }
            foreach (var row in snapshot.Phases)
            {
                var phase = new Phase { Ticks = row.Ticks, WorkshopTicks = row.WorkshopTicks,
                    AdvancedWorkshopTicks = row.AdvancedWorkshopTicks, EmployedTicks = row.EmployedTicks, OutputUnits = row.OutputUnits };
                foreach (var pair in row.TicksByReason) phase.TicksByReason.Add(pair.Key, pair.Value);
                _phases.Add(row.Mode, phase);
            }
        }
        _industrial = new(session.Engine, initial, savedHistory, _movement);
        if (session.Engine.EconomyRules.FreeTrade) _market = new(session,savedMarket);
        _session.ControllerDecided += Purpose;
        _session.StateSampled += OnState;
    }

    private static string RecoveryPath(string checkpoint, long tick) =>
        checkpoint + ".economy-t" + tick.ToString(CultureInfo.InvariantCulture) + ".json";

    public void CaptureRecovery(string checkpoint)
    {
        var engine = _session.Engine;
        var snapshot = new RecoverySnapshot(3, _startingTick, engine.Tick, engine.ComputeStateHash(), _observedTicks, _previousOutput,
            _histories.Select(row => new UnitSnapshot(row.Key, row.Value.First, row.Value.Last, row.Value.Previous,
                row.Value.AdvancedTicks, row.Value.TicksByReason, row.Value.Idle, row.Value.PersonalTicks)).ToArray(),
            _phases.Select(row => new PhaseSnapshot(row.Key, row.Value.Ticks, row.Value.WorkshopTicks, row.Value.AdvancedWorkshopTicks,
                row.Value.EmployedTicks, row.Value.OutputUnits, row.Value.TicksByReason)).ToArray(),
            _movement.Capture(), _motionStart, _vehicles, _cartTicks, _industrial.History, _freight, _legacyThrough, _market?.Capture());
        string path = RecoveryPath(checkpoint, engine.Tick);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(snapshot, SimulationJson.Options));
        File.Move(path + ".tmp", path, true);
    }

    public void PruneRecovery(string checkpoint, long current, long? previous)
    {
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(checkpoint)!, Path.GetFileName(checkpoint) + ".economy-t*.json"))
            if (file != RecoveryPath(checkpoint, current) && (previous is null || file != RecoveryPath(checkpoint, previous.Value)))
                File.Delete(file);
    }

    internal Action<long,long,long,long,string?,string,bool>? WorkshopSample {get;set;}

    private void Purpose(ControllerTurn turn)
    {
        if (turn.Decision.Actions.Any(x=>x.Kind==ActionKind.MoveTo))
            _industrial.History.TravelGoals[turn.Actor.Value]=turn.Decision.Goal;
    }

    private void OnState(WorldView state)
    {
        var mark=_session.Measurements?.Start()??default;
        Observe(state, count: true);
        _industrial.Sample(state, _market?.Sample(state));
        _session.Measurements?.End("economy-observation",mark);
    }

    private void ObserveTransport(WorldView state, bool count)
    {
        _movement.Sample(_session.Engine);
        if (count)
        {
            _freight.Sample(_session.Engine,state,_movement.Current);
            _lines.Clear();
            _equipment.Clear();
            foreach (var line in state.Logistics)
                if (line.VehicleId != 0) _lines[line.VehicleId] = line;
            foreach (var machine in state.Equipment) _equipment.Add(machine.Id.Value);
            foreach (var item in _movement.Current)
            {
                bool moved = item.LastProgress == state.Tick;
                if (item.Kind == "Pedestrian")
                {
                    if (moved && _session.Engine.HandcartOf(new(item.Id)) is { Attached: true })
                        _cartTicks[item.Id] = _cartTicks.GetValueOrDefault(item.Id) + 1;
                    continue;
                }
                // Добывающая машина одновременно числится во флоте. Её работа учтена в Equipment.
                if (_equipment.Contains(item.Id)) continue;
                if (!_vehicles.TryGetValue(item.Id, out var activity)) _vehicles.Add(item.Id, activity = new());
                var line = _lines.GetValueOrDefault(item.Id);
                // При замене машины на линии не приписываем ей рейсы прежнего транспорта.
                long trips = line is null ? 0 : line.CompletedTrips - _completedTrips.GetValueOrDefault(line.Id.Value);
                activity.AutomaticTrips += trips;
                bool handled = _freight.Handling.Contains(item.Id) ||
                    !moved && (line?.Trip?.Freight?.LastWorkedTick == state.Tick ||
                        trips > 0 && !_freight.Completed.Contains(item.Id));
                if (handled) activity.HandlingTicks++;
                activity.Idle.Sample(moved || handled, item.Reason == "Idle" ? line?.ReasonCode ?? "Parked" : item.Reason);
            }
        }
        foreach (var line in state.Logistics) _completedTrips[line.Id.Value] = line.CompletedTrips;
    }

    private void Observe(WorldView state, bool count)
    {
        ObserveTransport(state, count);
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
                    new(enterprise.ReasonCode, enterprise.BatchId, enterprise.WorkDone, enterprise.CompletedBatches),recipe:enterprise.RecipeId);
            else
                foreach (var unit in enterprise.Workshops)
                    Add(new(actor, id, unit.Id, "workshop"),
                        new(unit.ReasonCode, unit.BatchId, unit.WorkDone, unit.CompletedBatches),recipe:unit.RecipeId);
        }
        foreach (var machine in state.Equipment)
            Add(new(machine.OwnerId.Value, 0, machine.Id.Value, "equipment"),
                new(machine.ReasonCode, machine.CycleId, machine.WorkDone, machine.CompletedCycles),
                machine.PersonalJobId > 0);

        void Add(Unit unit, Status status, bool personal = false,string? recipe=null)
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
                if(unit.Kind=="workshop") WorkshopSample?.Invoke(state.Tick,unit.Actor,unit.Enterprise,unit.Id,recipe,reason,advanced);
                if (personal) history.PersonalTicks++;
                bool moving = unit.Kind == "equipment" && _movement.Vehicle(unit.Id)?.LastProgress == state.Tick;
                history.Idle.Sample(advanced || moving || personal, reason);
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

    internal IndustrialWindow? LatestWindow => _industrial.History.Windows.LastOrDefault();
    internal OwnerHaul Owners => _freight.Owners;
    public long ObservedThrough => _startingTick+_observedTicks;
    public void Write(string status)
    {
        var state = _session.Engine.Inspect();
        var engine = _session.Engine;
        _freight.City.Take(engine,state);
        var retail = engine.EconomyRules.FreeTrade
            ? state.Participants.ToDictionary(p=>p.Id,p=>engine.RetailOf(p.Id)!) : null;
        var waiting = retail?.Values.SelectMany(r=>r.Waiting).ToLookup(r=>r.Shop);
        var data = new
        {
            Version = 1, MetricsVersion = 3, LegacyThrough = _legacyThrough, Status = status, StartingTick = _startingTick, state.Tick, ObservedTicks = _observedTicks,
            Industrial = _industrial.History, Market = _market?.Report(),
            Experiment = CityExperiment.Report(engine,state,_industrial.History,_startingTick == 0 && _legacyThrough is null),
            Transport = _freight.Windows.Values, OwnerHaul = Owners,
            RouteCycles = _freight.Cycles, OpenCycles = _freight.Open.Values.OrderBy(c=>c.Route),
            Availability = _freight.City.Inputs,
            Community = engine.EconomyRules.Industry==null ? null : _freight.City.Samples,
            ConsumerSignals = engine.EconomyRules.Industry?.City?.Consumer is null ? null :
                engine.RetailOf(state.Participants[0].Id)!.ConsumerSignals.ToArray(),
            Payments = engine.EconomyRules.Industry==null ? null : _freight.City.Payments,
            Routes = engine.EconomyRules.FreeTrade ? state.Logistics.Select(l=>engine.ActiveRoute(l.VehicleId)).OfType<RouteRun>() : null,
            Shops = retail != null ? state.Buildings.Where(b => b.Kind == BuildingKind.Shop).Select(b => new {
                Shop = b.Id.Value, Actor = b.OwnerId.Value, b.Level, Slots = retail[b.OwnerId].Slots(b.Level), Inventory = state.Inventories.Single(i => i.Id == b.InputId).Stock,
                Shelves = retail[b.OwnerId].Offers.Where(x => x.Shelf.Shop == b.Id.Value),
                Waiting = waiting![b.Id.Value], Demand = retail[b.OwnerId].Demand.Where(n => n.Buyer == b.OwnerId.Value)
            }) : null,
            Movement = _movement.Capture(), MotionStart = _motionStart, Vehicles = _vehicles, CartTicks = _cartTicks,
            ResearchMode = _session.ModeId, _session.PerTickHashes,
            StateHash = engine.ComputeStateHash(), Valuation = engine.PublicEconomy().ValuationVersion, Phases = _phases,
            Participants = state.Participants.Select(p => new { Actor = p.Id.Value, Capital = engine.CapitalOf(p.Id) }),
            ExpansionQuotes=state.Buildings.Where(b=>b.Kind==BuildingKind.Production)
                .Select(b=>new { Actor=b.OwnerId.Value, Quote=engine.QuoteExpansion(b.OwnerId,b.Id) })
                .Where(e=>e.Quote is not null),
            Units = _histories.Select(pair => new
            {
                pair.Key.Actor, pair.Key.Enterprise, pair.Key.Id, pair.Key.Kind,
                FirstTick = pair.Value.First, LastTick = pair.Value.Last,
                pair.Value.AdvancedTicks, pair.Value.TicksByReason, pair.Value.PersonalTicks, pair.Value.Idle,
                Reason = pair.Value.Previous?.Reason
            })
        };
        Directory.CreateDirectory(_output);
        string path = Path.Combine(_output, "economy-diagnostics.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(data, SimulationJson.Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public void Dispose()
    {
        _session.ControllerDecided -= Purpose;
        _session.StateSampled -= OnState;
        _market?.Dispose();
    }
}

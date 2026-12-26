namespace Simulation.Core;

// Диагностика отделена от состояния мира. Одно окно на склад с раздельными
// потоками компонентов. Итоги труда и энергии включают работу над незавершённой партией.
public sealed class IngredientFlow
{
    public decimal Required { get; set; }
    public long Consumed { get; set; }
    public long Received { get; set; }
    public long MissingTicks { get; set; }
    public decimal PotentialExtraction { get; set; }
    public long Extracted { get; set; }
    public long MachineTicks { get; set; }
    public long WorkingTicks { get; set; }
    public long DepletedTicks { get; set; }
    public long FullTicks { get; set; }
    public long BufferVolume { get; set; }
    public long BufferCapacity { get; set; }
    public long RouteTicks { get; set; }
    public long TripTicks { get; set; }
    public long Trips { get; set; }
    public long Delivered { get; set; }
    public long UnloadEvents { get; set; }
    public long ItineraryTrips { get; set; }
    public long DeliveredVolume { get; set; }
    public long TruckCapacity { get; set; }
    public long EmptyTrips { get; set; }
    public long Loading { get; set; }
    public long Unloading { get; set; }
    public long Moving { get; set; }
    public long Waiting { get; set; }
    public long Distance { get; set; }
    internal long Before, Used;
}

public sealed class ProductionFlow(long actor, long enterprise, long start)
{
    public long Actor { get; } = actor;
    public long Enterprise { get; } = enterprise;
    public long Start { get; } = start;
    public long Ticks { get; set; }
    public long LineTicks { get; set; }
    public long Advanced { get; set; }
    public long WorkPoints { get; set; }
    public long Output { get; set; }
    public decimal PotentialOutput { get; set; }
    public long Batches { get; set; }
    public long? LastBatchTick { get; set; }
    public long HaltTicks { get; set; }
    public long LongestHalt { get; set; }
    public string? CurrentReason { get; set; }
    public long ReasonTicks { get; set; }
    public Dictionary<long,HashSet<string>> OpenRoutes { get; init; } = [];
    internal bool Worked;
    public long PeopleTicks { get; set; }
    public long LaborMinor { get; set; }
    public long EnergyMinor { get; set; }
    // Калькуляция только полностью наблюдавшихся партий. Остаток незавершённых
    // переносится в следующее окно отдельно для каждого цеха.
    public Dictionary<long, long> OpenLabor { get; init; } = [];
    public long CostedBatches { get; set; }
    public long CompletedLaborMinor { get; set; }
    public long CompletedEnergyMinor { get; set; }
    public Dictionary<string, long> Cycles { get; init; } = [];
    public Dictionary<string, long> Stops { get; init; } = [];
    public Dictionary<string, IngredientFlow> Inputs { get; init; } = [];

    internal IngredientFlow Input(string item)
    {
        if (!Inputs.TryGetValue(item, out var value)) Inputs.Add(item, value = new());
        return value;
    }

    public string Constraint
    {
        get
        {
            if (Ticks < 100 || LineTicks == 0) return "InsufficientData";
            var top = Stops.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault();
            if (top.Value == 0) return WorkPoints < 90 * LineTicks ? "NoStaff" : "Working";
            if (top.Key != "NoInputs") return top.Key;
            var input = Inputs.Values.OrderByDescending(i => i.MissingTicks).FirstOrDefault();
            if (input is null || input.MissingTicks == 0) return "InsufficientData";
            if (input.DepletedTicks > input.WorkingTicks) return "ResourceDepleted";
            if (input.RouteTicks > 0 && input.Trips >= 2 && input.Delivered < input.Required &&
                (input.FullTicks > 0 || input.Extracted > input.Delivered)) return "Transport";
            if (input.FullTicks > 0) return "BufferFull";
            if (input.MachineTicks > 0 && input.PotentialExtraction < input.Required) return "Extraction";
            if (input.RouteTicks > 0) return "AwaitingDelivery";
            return "NoInputs";
        }
    }
}

public sealed partial class SimulationEngine
{
    private Dictionary<long, ProductionFlow>? _flowsObserved;
    private long? _observedOwner;
    private Dictionary<long, ProductionFlow>? _previousFlows;

    // Runner передаёт сюда своё текущее окно, в том числе при продолжении.
    // Клиент подключает счётчики только для своих предприятий.
    public void ObserveProduction(Dictionary<long, ProductionFlow> window, ParticipantId? owner = null,
        Dictionary<long, ProductionFlow>? previous = null)
    {
        _previousFlows = previous;
        _flowsObserved = window;
        _observedOwner = owner?.Value;
    }

    public ProductionFlow[] ProductionOf(ParticipantId owner)
    {
        if (!ParallelWorkshops) return [];
        if (_flowsObserved is null) ObserveProduction([], owner);
        return [.. _flowsObserved!.Values.Where(x => x.Actor == owner.Value)];
    }

    private void BeginFlowTick()
    {
        foreach (var e in _enterprises.Values)
        {
            if (_observedOwner is { } actor && actor != e.Definition.OwnerId || Demolished(e.Definition.Id)) continue;
            if (!_flowsObserved!.TryGetValue(e.Definition.Id, out var plant))
            {
                _flowsObserved.Add(e.Definition.Id, plant = new(e.Definition.OwnerId, e.Definition.Id, Tick));
                if (_previousFlows?.GetValueOrDefault(e.Definition.Id) is { } last)
                {
                    foreach (var (workshop, pay) in last.OpenLabor) plant.OpenLabor.Add(workshop, pay);
                    foreach (var (route, items) in last.OpenRoutes) plant.OpenRoutes.Add(route,[..items]);
                    plant.LastBatchTick=last.LastBatchTick;
                    plant.HaltTicks=last.HaltTicks;
                    plant.LongestHalt=last.LongestHalt;
                    plant.CurrentReason=last.CurrentReason;
                    plant.ReasonTicks=last.ReasonTicks;
                }
            }
            plant.Worked=false;
            foreach (var line in UnitsFor(e.Definition.Id))
            foreach (var part in line.Recipe.Ingredients)
                plant.Input(part.ItemId);
            foreach (var (item, input) in plant.Inputs)
            {
                input.Before = _economy.Inventories[e.Input].Count(item);
                input.Used = 0;
            }
        }
    }

    private void RecordWork(EnterpriseState line, bool starting, bool complete, long work, int people, long pay, long energy)
    {
        if (!_flowsObserved!.TryGetValue(ProductionParent(line.Definition.Id), out var plant)) return;
        plant.Worked=true;
        plant.Advanced++;
        plant.WorkPoints += work;
        plant.PeopleTicks += people;
        plant.LaborMinor += pay;
        plant.EnergyMinor += energy;
        if (starting)
            foreach (var part in line.Recipe.Ingredients)
            {
                var input = plant.Input(part.ItemId);
                input.Consumed += part.Quantity;
                input.Used += part.Quantity;
            }
        long workshop = line.Definition.Id;
        if (starting) plant.OpenLabor[workshop] = 0;
        if (plant.OpenLabor.TryGetValue(workshop, out long prior))
        {
            if (!complete) plant.OpenLabor[workshop] = prior + pay;
            else
            {
                plant.OpenLabor.Remove(workshop);
                plant.CostedBatches++;
                plant.CompletedLaborMinor += prior + pay;
                plant.CompletedEnergyMinor += (line.Batch?.EnergyPaid ?? 0) + energy;
            }
        }
        if (!complete) return;
        plant.LastBatchTick=Tick;
        plant.Batches++;
        plant.Output += line.Recipe.OutputQuantity;
    }

    private void EndFlowTick()
    {
        foreach (var (id, plant) in _flowsObserved!)
        {
            if (!_enterprises.TryGetValue(id, out var e) || Demolished(id)) continue;
            plant.Ticks++;
            plant.HaltTicks=plant.Worked ? 0 : plant.HaltTicks+1;
            plant.LongestHalt=Math.Max(plant.LongestHalt,plant.HaltTicks);
            string? reason = null;
            var store = _economy.Inventories[e.Input];
            foreach (var line in UnitsFor(id))
            {
                reason = reason is null || reason == line.Reason ? line.Reason : "Mixed";
                var r = line.Recipe;
                plant.LineTicks++;
                long duration = EconomyRules.Workshops?.BatchTicks(r, line.Definition.Level, line.Completed) ?? r.FullStaffTicks;
                plant.Cycles[r.Id] = duration;
                plant.PotentialOutput += (decimal)r.OutputQuantity / duration;
                if (line.Reason != "Working") plant.Stops[line.Reason] = plant.Stops.GetValueOrDefault(line.Reason) + 1;
                foreach (var part in r.Ingredients)
                {
                    var input = plant.Input(part.ItemId);
                    input.Required += (decimal)part.Quantity / duration;
                    if (line.Reason == "NoInputs" && store.Free(part.ItemId) < part.Quantity) input.MissingTicks++;
                }
            }
            if (plant.Worked) reason=null;
            plant.ReasonTicks=reason is null ? 0 : plant.CurrentReason==reason ? plant.ReasonTicks+1 : 1;
            plant.CurrentReason=reason;
            foreach (var (item, input) in plant.Inputs)
            {
                input.Received += Math.Max(0, store.Count(item) - input.Before + input.Used);
                bool routed = _runs.Values.Any(r=>!r.Paused && r.Owner==plant.Actor &&
                    r.Plan.Stops.Any(s=>s.Actions.Any(a=>!a.Load && a.Inventory==e.Input && a.Item==item)));
                foreach (var l in _logistics.Values)
                    if (l.Owner == plant.Actor && l.InboundEnabled && l.Enterprise == id &&
                        l.Queue.Any(j => j.Enabled && (j.Destination.Value == e.Input && j.ItemId == item ||
                            j.InboundSource.Value != 0 && _economy.Inventories[j.InboundSource.Value].Count(item) > 0)))
                        routed = true;
                if (routed) input.RouteTicks++;
                foreach (var machine in _equipment.Values)
                {
                    if (machine.Owner != plant.Actor || machine.Deployed == false || EquipmentItem(machine) != item) continue;
                    var level = machine.Characteristics;
                    input.MachineTicks++;
                    input.PotentialExtraction += (decimal)level.CycleQuantity / level.CycleTicks;
                    if (machine.Reason == "Working") input.WorkingTicks++;
                    if (machine.Reason == "ResourceDepleted") input.DepletedTicks++;
                    if (machine.Reason == "NoOutputSpace") input.FullTicks++;
                    input.BufferVolume += _economy.Inventories[machine.Storage].Occupied(_items);
                    input.BufferCapacity += level.StorageCapacity;
                }
            }
        }
    }

    // Событие выгрузки исполняется после commit переноса. Считаем фактического
    // получателя, включая обратный груз, отдельно от завершения всего цикла.
    private void ObserveUnload(RouteRun run, long inventory, string item, long units)
    {
        if (_flowsObserved is null) return;
        foreach (var plant in _flowsObserved.Values)
        {
            if (plant.Actor!=run.Owner || !_enterprises.TryGetValue(plant.Enterprise,out var enterprise) || enterprise.Input!=inventory) continue;
            var input=plant.Input(item);
            input.Delivered+=units;
            input.DeliveredVolume+=units*_items[item].UnitVolume;
            input.UnloadEvents++;
            if (!plant.OpenRoutes.TryGetValue(run.Id,out var items)) plant.OpenRoutes.Add(run.Id,items=[]);
            items.Add(item);
        }
    }

    private void CloseObservedRoute(RouteRun run, bool completed)
    {
        if (_flowsObserved is null) return;
        foreach (var plant in _flowsObserved.Values)
        {
            if (!plant.OpenRoutes.Remove(run.Id,out var items) || !completed) continue;
            foreach (var item in items)
            {
                var input=plant.Input(item);
                input.Trips++;
                input.ItineraryTrips++;
                if (run.Started>0) input.TripTicks+=Tick-run.Started+1;
            }
        }
    }

    private void ObserveFreight(LogisticsState system, LogisticsTripView trip, FreightState freight)
    {
        if (!_flowsObserved!.TryGetValue(system.Enterprise, out var plant) ||
            freight.Destination.Value != _enterprises[system.Enterprise].Input) return;
        var input = plant.Input(trip.ItemId);
        input.Trips++;
        input.TripTicks += Tick - trip.PreparedTick;
        input.Delivered += freight.Received;
        input.DeliveredVolume += freight.Received * _items[trip.ItemId].UnitVolume;
        input.TruckCapacity += system.CargoCapacity;
        if (freight.Received == 0) input.EmptyTrips++;
    }

    private void ObserveLegs()
    {
        foreach (var system in _logistics.Values)
        {
            if (system.Trip is not { Freight: { } freight } trip ||
                !_flowsObserved!.TryGetValue(system.Enterprise, out var plant) ||
                freight.Destination.Value != _enterprises[system.Enterprise].Input) continue;
            var input = plant.Input(trip.ItemId);
            if (trip.State == "Loading") input.Loading++;
            else if (trip.State is "Unloading" or "UnloadingReturn") input.Unloading++;
            else if (system.Reason is "TrafficWaiting" or "WaitingForSafePath" or "TurnSpaceOccupied" or "NoStaff" or "NoMoney") input.Waiting++;
            else input.Moving++;
        }
    }
}

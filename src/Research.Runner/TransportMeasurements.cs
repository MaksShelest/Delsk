using Simulation.Core;
using Simulation.Hosting;

// Счётчики относятся к окну, в котором пройден участок. Отправление
// приписывается только одному окну, даже если груз ехал через его границу.
internal sealed class HaulWindow
{
    public long Actor { get; set; }
    public long Vehicle { get; set; }
    public long Route { get; set; }
    public long Start { get; set; }
    public long End { get; set; }
    public long Distance { get; set; }
    public long Empty { get; set; }
    public long Work { get; set; }
    public long Potential { get; set; }
    public long Legs { get; set; }
    public long DepartureVolume { get; set; }
    public long DepartureCapacity { get; set; }
    public long Below10 { get; set; }
    public long Below20 { get; set; }
    public long Below50 { get; set; }
    public long Below70 { get; set; }
    public long Cycles { get; set; }
    public long Stops { get; set; }
    public long Loaded { get; set; }
    public long Delivered { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ComparableCargo? Cargo {get;set;}
    public long ManualTicks { get; set; }
    public long AutoTicks {get;set;}
    public long EmptyCapacityDistance {get;set;}
    public long UrgentTrips {get;set;}
    public long Payroll { get; set; }
    public long Queue { get; set; }
    public long AwaitingStock { get; set; }
    public long AwaitingSpace { get; set; }
    public long Replans { get; set; }
    public long LoadingTicks { get; set; }
    public long UnloadingTicks { get; set; }
    public long DriverShortage { get; set; }
    public long BudgetShortage { get; set; }
    public long Wait { get; set; }
    public Dictionary<string,long> Reasons { get; init; } = [];

    public void Depart(long volume,long capacity,string reason)
    {
        ++Legs;
        DepartureVolume += volume;
        DepartureCapacity += capacity;
        if (volume*100 < capacity*10) ++Below10;
        if (volume*100 < capacity*20) ++Below20;
        if (volume*100 < capacity*50) ++Below50;
        if (volume*100 < capacity*70)
        {
            ++Below70;
            Reasons[reason] = Reasons.GetValueOrDefault(reason)+1;
        }
    }
}

// Вес номенклатуры контрольного города 1.18. На решения и склад не влияет.
// В 1.19 упаковка отключена, неизвестный товар исключает пересчёт веса.
internal sealed class ComparableCargo
{
    public long Units {get;set;}
    public long Delivered118 {get;set;}
    public long Work118 {get;set;}
    public long Unknown {get;set;}
    private static long Weight(string item) => item switch
    {
        "stone" or "soda" or "bitumen" or "copper" or "gravel" or "sugar" or "bread" or "cream" or "wire" or "pastry" or "coal" or "box" or "lubricant" or "plastic" or "spare" or "chip" or "board" or "prochip" => 1,
        "wood" or "grain" or "copper_ore" or "coke" or "limestone" or "plank" or "flour" or "cheese" or "curd" or "oil" or "quartz" or "aluminum" or "controller" => 2,
        "iron_ore" or "sand" or "beet" or "cement" or "bauxite" or "electronics" => 3,
        "milk" or "steel" or "steel_sheet" or "glass" => 4,
        "beam" => 5,
        "concrete" or "asphalt" => 6,
        "window" or "motor" or "drive" => 9,
        "furniture" => 12,
        "conveyor" => 24,
        _ => 0
    };

    internal void Measure(StockView[] before,StockView[] after,long distance)
    {
        foreach (var old in before)
        {
            long drop=Math.Max(0,old.Quantity-(after.FirstOrDefault(x=>x.ItemId==old.ItemId)?.Quantity??0));
            long weight=Weight(old.ItemId);
            if (weight==0) Unknown+=old.Quantity;
            Units+=drop;
            Delivered118+=drop*weight;
            Work118+=distance*old.Quantity*weight;
        }
    }
}

internal sealed record PriorHaul(Cell At,long Amount,long Route,long Trip,string State,long Replans = 0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StockView[]? Stock {get;init;}
}

internal sealed class TransportMeasurements
{
    public Dictionary<string,HaulWindow> Windows { get; init; } = [];
    public Dictionary<long,PriorHaul> Last { get; init; } = [];
    public long Cursor { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] internal HashSet<long> Handling { get; } = [];
    [System.Text.Json.Serialization.JsonIgnore] internal HashSet<long> Completed { get; } = [];
    public Dictionary<long,MeasuredCycle> Open { get; init; } = [];
    public List<MeasuredCycle> Cycles { get; init; } = [];

    // Суммируем реально оплаченные тики, в том числе RouteWages ПОСЛЕ
    // RouteCompleted на том же тике. Журнал и баланс симуляции остаются прежними.
    private void RecordCycles(SimulationEvent[] rows, long tick)
    {
        foreach (var e in rows)
        {
            if (e.Type == "RouteConfigured" || e.Type == "RouteCancelled")
            {
                if (Open.Remove(e.EntityId,out var previous) && previous.HasActivity)
                    Cycles.Add(previous with { End=tick, Status="interrupted" });
                if (e.Type=="RouteConfigured")
                    Open[e.EntityId]=new(e.EntityId,e.ActorId!.Value.Value,e.Quantity,tick);
            }
            else if (Open.TryGetValue(e.EntityId,out var cycle))
            {
                switch (e.Type)
                {
                    case "RouteWages": cycle.Wages+=e.AmountMinor; break;
                    case "RouteLoaded": cycle.Loaded+=e.Quantity; break;
                    case "RouteUnloaded": cycle.Delivered+=e.Quantity; break;
                    case "RouteSold": cycle.Sold+=e.Quantity; break;
                    case "RouteCompleted": cycle.End=tick; cycle.Status="completed"; break;
                }
            }
        }
    }

    public OwnerHaul Owners {get;init;}=new();
    public CommunityHistory City {get;init;}=new();
    public void Sample(SimulationEngine engine, WorldView world, IEnumerable<MovementStatus> traffic)
    {
        Handling.Clear(); Completed.Clear();
        if(world.Tick%100==0)City.Take(engine,world);
        var rows = engine.EventsSince(Cursor);
        Cursor = engine.HistoryCounts.Events;
        RecordCycles(rows,world.Tick);
        if (engine.EconomyRules.FreeTrade) Owners.Observe(engine,world,rows,traffic);
        if (engine.InspectFleet() is not {} fleet || fleet.Vehicles.IsDefaultOrEmpty) return;
        long start = (world.Tick-1)/100*100;
        foreach (var vehicle in fleet.Vehicles)
        {
            long id = vehicle.Id;
            var movement = traffic.FirstOrDefault(t => t.Id == id && t.Kind != "Pedestrian");
            if (movement == null || world.Equipment.Any(m => m.Id.Value == id)) continue;
            var cargo = world.Inventories.Single(i => i.Id == vehicle.CargoInventory);
            var line = world.Logistics.FirstOrDefault(l => l.VehicleId == id);
            var run = engine.ActiveRoute(id);
            var prior = Last.GetValueOrDefault(id);
            if (run is not null && !Open.ContainsKey(run.Id))
                Open[run.Id]=new(run.Id,run.Owner,id,world.Tick) { Partial=true };
            long trip = line?.Trip?.Id ?? 0;
            long route = run?.Id ?? (trip != 0 ? line!.Id.Value : 0);
            if (run == null && rows.FirstOrDefault(e=>e.Type=="RouteCompleted" &&
                Open.GetValueOrDefault(e.EntityId)?.Vehicle==id) is { } closed) route=closed.EntityId;
            if (route == 0 && prior != null && rows.Any(e => e.EntityId == prior.Route && e.Type == "RouteCompleted" ||
                e.EntityId == prior.Trip && e.Type == "LogisticsTripCompleted")) route = prior.Route;
            string state = run?.Paused == true ? "UserPaused" : run?.State ?? line?.Trip?.State ?? (vehicle.Driver != 0 ? "Personal" : "Parked");
            string key = $"{start}:{id}:{route}";
            if (!Windows.TryGetValue(key,out var w)) Windows[key] = w = new()
                { Actor = vehicle.Owner.Value,Vehicle = id,Route = route,Start = start };
            w.End = world.Tick;
            if (state == "Queue") w.Queue++;
            if(run is {Paused:false})w.AutoTicks++;
            if (state is "GroupingCargo" or "AwaitingStock") ++w.AwaitingStock;
            if (state == "NoDestinationSpace") ++w.AwaitingSpace;
            if (state == "NoDriver") ++w.DriverShortage;
            if (state == "NoMoney") ++w.BudgetShortage;
            if (state is "Loading" or "Collecting" || rows.Any(e=>e.EntityId==route && e.Type=="RouteLoaded")) ++w.LoadingTicks;
            if (state == "Unloading" || rows.Any(e=>e.EntityId==route && e.Type=="RouteUnloaded")) ++w.UnloadingTicks;
            if (movement.WaitTicks > 0 && state != "Queue") w.Wait++;
            if (prior != null) w.Replans += Math.Max(0,movement.Replans-prior.Replans);
            if (vehicle.Driver != 0 && (movement.LastProgress == world.Tick || cargo.OccupiedVolume > 0)) w.ManualTicks++;
            if (prior != null)
            {
                long distance = Math.Abs(prior.At.X-cargo.Position.X)+Math.Abs(prior.At.Z-cargo.Position.Z);
                if (prior.Stock!=null) (w.Cargo??=new()).Measure(prior.Stock,cargo.Stock,distance);
                w.Distance += distance;
                if (prior.Amount == 0) { w.Empty += distance; w.EmptyCapacityDistance+=distance*cargo.Capacity; }
                w.Work += distance*prior.Amount;
                w.Potential += distance*cargo.Capacity;
                if (run == null && state is "Outbound" or "FetchingEmpty" or "ReturningEmpty" or "ReturningInput" &&
                    (prior.Trip != trip || prior.State != state))
                    w.Depart(cargo.OccupiedVolume,cargo.Capacity,state);
                w.Loaded += Math.Max(0,cargo.OccupiedVolume-prior.Amount);
                w.Delivered += Math.Max(0,prior.Amount-cargo.OccupiedVolume);
            }
            foreach (var e in rows)
            {
                if (e.EntityId == 0 || e.EntityId != route && e.EntityId != trip && e.EntityId != prior?.Trip) continue;
                switch(e.Type)
                {
                    case "RouteLoaded": case "RouteUnloaded": Handling.Add(id); break;
                    case "RouteDeparture": w.Depart(e.Quantity,e.AmountMinor,e.Quantity == 0 ? "Empty" : "MultiStop"); break;
                    case "UrgentDispatch": ++w.UrgentTrips; break;
                    case "RouteStop": ++w.Stops; break;
                    case "RouteCompleted": case "LogisticsTripCompleted": ++w.Cycles; break;
                    case "RouteWages": case "LogisticsWagesPaid": w.Payroll += e.AmountMinor; break;
                }
            }
            if (Open.TryGetValue(route,out var cycle) && cycle.End==world.Tick)
            {
                Cycles.Add(cycle);
                Completed.Add(id);
                Open.Remove(route);
                if (run!=null) Open[run.Id]=new(run.Id,run.Owner,id,world.Tick+1);
            }
            Last[id] = new(cargo.Position,cargo.OccupiedVolume,route,trip,state,movement.Replans)
                {Stock=engine.EconomyRules.Workshops?.IndustrialPace==5 || engine.EconomyRules.Fleet?.SmallVan==true ? cargo.Stock : null};
        }
    }
}

internal sealed record MeasuredCycle(long Route,long Actor,long Vehicle,long Start)
{
    public long? End { get; set; }
    public string Status { get; set; }="open";
    public bool Partial { get; set; }
    public long Wages { get; set; }
    public long Loaded { get; set; }
    public long Delivered { get; set; }
    public long Sold { get; set; }
    internal bool HasActivity => Wages!=0 || Loaded!=0 || Delivered!=0 || Sold!=0;
}

using System.Collections.Immutable;

using System.Text.Json.Serialization;
namespace Simulation.Core;

public sealed record DispatchPolicy(int MinimumPercent=50,int WaitTicks=45,int StockBatches=4,bool Urgent=true);

public enum LoadSplit { Equal, Manual, Demand }
public sealed record PurchaseInstruction(long Contract=0,long Shop=0,long Ceiling=0,StockTarget? Target=null,long Reserve=0);
public sealed record CargoAction(long Inventory, string Item, bool Load, long Units = 0, bool Optional = false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] PurchaseInstruction? Purchase=null);
public sealed record FreightStop(ImmutableArray<CargoAction> Actions, int Share = 0);
public sealed record Itinerary(string Name, ImmutableArray<FreightStop> Stops, bool Repeat = true, LoadSplit Split = LoadSplit.Equal,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DispatchPolicy? Dispatch=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool ReturnHome=false)
{
    internal static long Space(LoadSplit split,long capacity,long room,IReadOnlyList<FreightStop> later,int operations)
    {
        long reserved = split == LoadSplit.Manual ? later.Sum(s => capacity*s.Share/100) :
            room * later.Count / (later.Count+1);
        return Math.Max(0,room-reserved)/operations;
    }

    internal static bool Same(Itinerary? a, Itinerary? b) => a == b || a != null && b != null && a.Name == b.Name &&
        a.Repeat == b.Repeat && a.ReturnHome==b.ReturnHome && a.Dispatch==b.Dispatch && a.Split == b.Split && a.Stops.Length == b.Stops.Length &&
        a.Stops.Zip(b.Stops).All(p => p.First.Share == p.Second.Share && p.First.Actions.SequenceEqual(p.Second.Actions));
}
public sealed record RouteRun(long Id,long Owner,long Vehicle,Itinerary Plan,int Stop = 0,int Operation = 0,
    string State = "Departure",bool Paused = false,long Queued = 0,int Place = 0,long Work = 0,long Handled = 0,
    long Cycles = 0,Cell? Berth = null,long Retry = 0,long Goal = 0,long Wages = 0, long Started = 0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long BlockedAt=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long WaitingSince=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long DeliveredVolume=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long TotalPay=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long EmergencyTrips=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long IdleSince=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long RoadUnits=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long Refilling=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Finishing=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Homing=false);

public sealed partial class SimulationEngine
{
    private readonly Dictionary<long,RouteRun> _runs = [];
    private Cell StopCell(CargoAction a) => a.Purchase switch
    {
        {Contract:>0} p=>_wholesale[p.Contract].Position,
        {Shop:>0} p=>_buildings[p.Shop].Position,
        _=>a.Inventory == 0 ? ImportTerminal : _economy.Inventories[a.Inventory].Position
    };
    private Cell StopCell(RouteRun r) => StopCell(r.Plan.Stops[r.Stop].Actions[0]);
    private bool StopInUse(long id) => _runs.Values.Any(r => r.Plan.Stops.SelectMany(s => s.Actions)
        .Any(a => a.Inventory != 0 && BuildingInventories(_buildings[id]).Contains(a.Inventory)));

    private void ValidateRoutes()
    {
        foreach (var r in _runs.Values)
        {
            if (VehicleLogistics(r.Vehicle) is not { } l || l.Owner != r.Owner || r.Stop < 0 || r.Stop >= r.Plan.Stops.Length ||
                r.WaitingSince<0 || r.WaitingSince>Tick || r.IdleSince<0 || r.IdleSince>Tick ||
                r.RoadUnits<0 || r.DeliveredVolume<0 || r.TotalPay<0 || r.EmergencyTrips<0 || r.Operation < 0 || r.Operation >= r.Plan.Stops[r.Stop].Actions.Length || r.Queued > Tick || r.Work < 0 ||
                r.Handled < 0 || r.Goal < r.Handled || l.Trip != null || _vehicles[r.Vehicle].Driver != 0)
                throw new CheckpointException("InvalidItinerary");
            try { ValidateItinerary(l,r.Plan,false); }
            catch (RuleViolation ex) { throw new CheckpointException(ex.ReasonCode,ex); }
            if (r.Work >= (SupplyProfile==null?_items[r.Plan.Stops[r.Stop].Actions[r.Operation].Item].UnitVolume:l.CargoCapacity*2+1) ||
                r.Refilling<0 || r.Homing && !r.Plan.ReturnHome || SupplyProfile==null && (r.Finishing || r.Refilling!=0))
                throw new CheckpointException("InvalidHandling");
        }
    }

    private bool PermittedStop(long owner,CargoAction a, LogisticsState? restoring = null, Itinerary? installed = null)
    {
        if (!_items.ContainsKey(a.Item) || a.Units < 0) return false;
        if(a.Purchase!=null)return PermittedPurchase(owner,a,restoring!=null);
        if (a.Inventory == 0) return !a.Load && _config.CapitalDemand != null;
        if (!_economy.Inventories.TryGetValue(a.Inventory,out var inv) || inv.Owner != owner || DemolitionInventory(a.Inventory)) return false;
        if(_bays.TryGetValue(inv.Id,out var bay))return !a.Load&&BayAccepts(bay,a.Item);
        if (_counters.ContainsKey(inv.Id) || _importPickups.GetValueOrDefault(owner).Value == inv.Id) return a.Load;
        if (_equipment.Values.SingleOrDefault(m => m.Storage == inv.Id) is { } machine)
            return a.Load && (_town==null?machine.Type.ItemId==a.Item:EquipmentItem(machine)==a.Item);
        var b = _buildings.Values.SingleOrDefault(x => x.Input == inv.Id || x.Output == inv.Id);
        if (b is null) return false;
        if(Automated&&b.Type.Kind==BuildingKind.Shop&&!a.Load)
        {
            if ((SupplyProfile!=null||b.Level>=2) && _shelves.TryGetValue((b.Id,a.Item),out var shelf) && shelf.Open)
                return true;
            // После снятия разрешена лишь выгрузка по уже принятому завершаемому маршруту.
            return Policy?.Development?.FlexibleRotation == true && restoring != null && installed != null &&
                _runs.TryGetValue(restoring.VehicleId,out var run) && run.Finishing && Itinerary.Same(run.Plan,installed) &&
                AcceptedRoute(owner,restoring.VehicleId,installed);
        }
        if (b.Type.Kind != BuildingKind.Production) return true;
        if (a.Load) return b.Output == inv.Id && b.Type.Levels.SelectMany(x => x.UnlockedRecipes)
            .Any(id => _config.Recipes.Any(recipe => recipe.Id == id && recipe.OutputItem == a.Item));
        if (b.Input != inv.Id) return false;
        if (ProductionUses(_enterprises[b.Id],a.Item) || SupplyProfile!=null && Parts.Contains(a.Item)) return true;
        // Принятый план переживает смену рецепта. Доказательство относится к тому же
        // владельцу, машине и полному плану. На установке и при выгрузке льготы нет.
        return restoring is not null && installed is not null && AcceptedRoute(owner,restoring.VehicleId,installed);
    }

    private bool AcceptedRoute(long owner,long vehicle,Itinerary installed)
    {
        return _seenCommands.Values.Any(c => c.ActorId.Value == owner && c.Action.Kind == ActionKind.SetItinerary &&
                c.Action.VehicleId == vehicle && c.Action.Route is { } plan &&
                _results.GetValueOrDefault(c.CommandId)?.Status == ResultStatus.Accepted && Itinerary.Same(plan,installed));
    }

    private void ValidateItinerary(LogisticsState l, Itinerary p, bool paths)
    {
        if(p.ReturnHome && SupplyProfile==null)throw new RuleViolation("InvalidRoute");
        if(p.Dispatch is {} policy&&(!Automated||policy.MinimumPercent is <0 or >100||
            policy.WaitTicks is <0 or >10000||policy.StockBatches<1 || !ForecastSupply && policy.StockBatches>100))
            throw new RuleViolation("InvalidDeparture");
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 60 || !Enum.IsDefined(p.Split) ||
            p.Stops.IsDefault || p.Stops.Length is < 2 or > 6) throw new RuleViolation("InvalidRoute");
        var balance = new Dictionary<string,long>();
        int share = 0;
        Cell from = _economy.Inventories[l.Cargo].Position;
        Cell? last = null;
        foreach (var stop in p.Stops)
        {
            if (stop is null || stop.Actions.IsDefault || stop.Actions.Length is < 1 or > 10 ||
                stop.Actions.Any(a => a is null || !PermittedStop(l.Owner,a,paths ? null : l,p)) ||
                stop.Actions.DistinctBy(a => (a.Inventory,a.Item,a.Load)).Count() != stop.Actions.Length)
                throw new RuleViolation("InvalidRoute");
            var at = StopCell(stop.Actions[0]);
            if (last == at || stop.Actions.Any(a => StopCell(a) != at)) throw new RuleViolation("InvalidRoute");
            last = at;
            if (paths)
            {
                if (stop.Actions.Any(a => a.Load && a.Inventory!=0 && (_counters.ContainsKey(a.Inventory) ||
                    _importPickups.GetValueOrDefault(l.Owner).Value == a.Inventory) &&
                    _economy.Inventories[a.Inventory].Free(a.Item) == 0)) throw new RuleViolation("NoStock");
                var point = stop.Actions[0].Inventory != 0 && SideLoading(l.VehicleId,stop.Actions[0].Inventory) ?
                    FreightPickup(l,_economy.Inventories[stop.Actions[0].Inventory],from) : at;
                ServicePath(from,point,l.VehicleId);
                from = point;
            }
            bool loading = false;
            foreach (var a in stop.Actions)
            {
                var unit = _items[a.Item].UnitVolume;
                long current = balance.GetValueOrDefault(a.Item);
                if (unit > l.CargoCapacity || CargoLimit(a,unit) > l.CargoCapacity) throw new RuleViolation("InvalidCargoSize");
                if (!a.Load)
                {
                    if (loading || current == 0 || current > 0 && a.Units > current) throw new RuleViolation("UnbalancedRoute");
                    if (current == a.Units || a.Units == 0) balance.Remove(a.Item);
                    else if (current > 0) balance[a.Item] -= a.Units;
                    if (balance.Count == 0)
                    {
                        if (p.Split == LoadSplit.Manual && share != 100) throw new RuleViolation("InvalidShares");
                        share = 0;
                    }
                    if (p.Repeat && _enterprises.Values.Any(e => e.Input == a.Inventory) &&
                        _runs.Values.Any(r => r.Vehicle != l.VehicleId && r.Plan.Repeat &&
                            r.Plan.Stops.SelectMany(s => s.Actions).Any(x => !x.Load && x.Inventory == a.Inventory)))
                        throw new RuleViolation("VehicleBusy");
                }
                else
                {
                    if (a.Purchase!=null && (p.Repeat && a.Purchase.Target==null && !p.Stops.SelectMany(s=>s.Actions)
                        .Any(t=>!t.Load&&t.Item==a.Item&&_enterprises.Values.Any(e=>e.Input==t.Inventory)) ||
                        !p.Stops.SelectMany(s=>s.Actions).Any(t=>!t.Load&&t.Inventory>0&&t.Item==a.Item)))
                        throw new RuleViolation("InvalidSupplyPolicy");
                    if (!loading && p.Split == LoadSplit.Manual)
                    {
                        if (stop.Share is < 1 or > 100 || (share += stop.Share) > 100) throw new RuleViolation("InvalidShares");
                    }
                    loading = true;
                    balance[a.Item] = a.Units == 0 || current < 0 ? -1 : current+a.Units;
                    if (balance.Sum(x => CargoLimit(a with {Item=x.Key,Units=Math.Max(1,x.Value)},_items[x.Key].UnitVolume)) > l.CargoCapacity)
                        throw new RuleViolation("InvalidCargoSize");
                }
            }
        }
        if (balance.Count != 0) throw new RuleViolation("UnbalancedRoute");
        if(paths&&p.ReturnHome) ServicePath(from,_economy.Inventories[l.Source].Position,l.VehicleId);
        if(Automated&&paths&&p.Repeat)
        {
            var a=p.Stops[0].Actions[0];
            var dest=SideLoading(l.VehicleId,a.Inventory)?FreightPickup(l,_economy.Inventories[a.Inventory],from):StopCell(a);
            ServicePath(from,dest,l.VehicleId);
        }
    }

    private void ChangeItinerary(ActorState actor, GameAction a)
    {
        var v = OwnVehicle(actor,a.VehicleId);
        var l = VehicleLogistics(v.Id) ?? throw new RuleViolation("AssignVehicleFirst");
        var old = _runs.GetValueOrDefault(v.Id);
        if (l.Trip != null || v.Driver != 0 || v.Installation != null || old == null && RoadVehicleBusy(v.Id) ||
            VehicleTransferring(l.Cargo) || ServiceVehicleBusy(v.Id)) throw new RuleViolation("VehicleBusy");
        if (a.Route is null)
        {
            if (old is null) throw new RuleViolation("NotAvailable");
            if (a.Repeat)
            {
                if (VehicleCargo(v).Reservations.Count != 0) throw new RuleViolation("SalePending");
                CancelTrafficRoute(v.Id);
                CloseObservedRoute(old,false);
                _runs.Remove(v.Id);
                l.Enabled = l.InboundEnabled = false;
                l.Reason = "UserPaused";
                Emit("RouteCancelled",actor.Id,old.Id);
                return;
            }
            if (old.Paused == !a.Enabled) return;
            _runs[v.Id] = old with { Paused = !a.Enabled, BlockedAt=0, Queued = 0, Place = 0, IdleSince=0, WaitingSince=0 };
            l.Reason = a.Enabled ? old.State : "UserPaused";
            return;
        }
        if (VehicleCargo(v).Stock.Count > 0 || HasRoadProgress(Traffic(v.Id))) throw new RuleViolation("UnloadFirst");
        ValidateItinerary(l,a.Route,true);
        if (old != null) { CancelTrafficRoute(v.Id); CloseObservedRoute(old,false); }
        l.Queue.Clear();
        l.Destination = l.InboundSource = l.Contract = 0;
        l.Enabled = true;
        l.InboundEnabled = false;
        long id = old?.Id ?? _nextId++;
        _runs[v.Id] = new(id,actor.Id,v.Id,a.Route);
        Emit("RouteConfigured",actor.Id,id,quantity:v.Id,reason:a.Route.Name);
        if(Automated&&a.Route.Repeat)Emit("RecurringRoute",actor.Id,id,quantity:v.Id);
    }
}

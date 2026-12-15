using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    // Только прогноз для ещё не купленной машины без водителя и сервисного заказа.
    // Держим одно состояние карты. На объездах считаем заново.
    private (ControllerMap Map, object Rules, (Cell,int)[] Roads, Cell[] Closed)? _forecast;
    private readonly Dictionary<(Cell,Cell,int),long?> _legs = [];
    private long? EstimateRoute(ControllerObservation o,Cell from,Cell to,VehicleModel model)
    {
        if (o.Roads is not { } roads || roads.Bypasses.Length > 0 ||
            o.Services?.OwnOrders.Any(s => s.State == "Accepted") == true)
            return MovementTiming.TryFreightTicks(o,from,to,model);
        var cells = roads.Cells.Select(r => (r.Cell,r.Level)).ToArray();
        var closed = o.Plots.Where(p => p.OwnerId is { } owner && owner != Actor).Select(p => p.Position)
            .Concat(o.Resources.Where(r => !r.Public && r.Owner != Actor && !(r.Tenant == Actor && o.Tick < r.LeaseUntil))
                .Select(r => r.Position)).ToArray();
        if (_forecast is not { } f || !Equals(f.Map,o.Map) || !Equals(f.Rules,roads.Rules) ||
            !cells.SequenceEqual(f.Roads) || !closed.SequenceEqual(f.Closed))
        {
            _legs.Clear();
            _forecast = (o.Map,roads.Rules,cells,closed);
        }
        var key = (from,to,model.Speed);
        if (!_legs.TryGetValue(key,out var ticks))
        {
            if (_legs.Count >= 32) _legs.Clear();
            _legs[key] = ticks = MovementTiming.TryFreightTicks(o,from,to,model);
        }
        return ticks;
    }

    private Candidate? Mechanize(ControllerObservation o, EnterpriseView e,RecipeDefinition recipe,
        ControllerInventory input,long funds,long demand)
    {
        if (o.Fleet is not { } fleet || !_state.Settings.LogisticsEnabled || recipe.Ingredients.Length != 1) return null;
        var bag = Carrier(o);
        var history = _state.Business!;
        var part = recipe.Ingredients[0];
        string item = part.ItemId;
        var type = o.EquipmentTypes.FirstOrDefault(t => t.Accepts(item));
        if (type is null || bag.OccupiedVolume > 0) return null;
        var machine = o.Equipment.FirstOrDefault(x => x.TypeId == type.Id);
        long amount = part.Quantity;
        long volume = amount*Volume(o,item);
        long wage = _state.Settings.BaseWageMinor;
        long net = recipe.OutputQuantity*BasePrice(o,recipe.OutputItem) - recipe.FullStaffTicks*recipe.RequiredStaff*wage - recipe.EnergyPerBatchMinor;
        long time = history.Volume == 0 ? 0 : history.OwnerTicks*volume/history.Volume;
        long manual = amount*o.Map.HarvestTicksPerUnit;
        long market = TravelTicks(o,input.Position,o.ProductionContent!.Terminal)*2 + o.Map.TradeWindowTicks;
        bool recurring = history.Trips >= 3 && e.CompletedBatches > 1 && demand > 0 && net > 0 && o.Unemployed > 0;
        var parked = o.Economics!.Handcart;
        var level = type.Levels.First(l => l.Level == 1).ForResource(item);
        bool ordered = fleet.OwnRequests.Length > 0 || !fleet.CatalogWaits.IsDefaultOrEmpty;

        Candidate Buy(VehicleModel model,string goal)
        {
            var listing = fleet.Stock.FirstOrDefault(s => s.ModelId == model.Id);
            return At(o,fleet.Dealer,goal,model.Id,new(ActionKind.BuyVehicle,VehicleId:listing?.Id ?? 0,EquipmentTypeId:model.Id));
        }
        Candidate Park() => One("ParkHandcart","BoardMachine",1,new(ActionKind.ParkHandcart));

        // Оценка дополнительного выпуска за несколько циклов пополнения. Доля реализации
        // ограничена фактическим сбытом, расчёт не зачисляется в кассу.
        long sales = Math.Max(0,e.CompletedBatches-Free(Inventory(o,e.OutputId),recipe.OutputItem)/recipe.OutputQuantity);
        long horizon = UsesStrategicMedium ? 30000 : 24000;
        long profit = net*sales/Math.Max(1,e.CompletedBatches);
        long machineWages = level.CycleTicks*level.CrewCapacity*level.WageMinor*amount/level.CycleQuantity;
        long gain = (profit-machineWages)*horizon/Math.Max(1,time+market-manual) - profit*horizon/Math.Max(1,time+market);
        var system = o.OwnLogistics.FirstOrDefault(l => l.EnterpriseId == e.Id);
        bool exhausted = machine is { Deployed:true, CycleId:0 } &&
            o.Resources.Any(r => r.Position == machine.Position && r.ItemId == item && r.Stock < level.CycleQuantity) &&
            Inventory(o,machine.StorageId).OccupiedVolume == 0;
        if (machine is null || machine.Deployed == false || exhausted)
        {
            if (machine is null && (!recurring || ordered || gain <= 0)) return null;
            var model = fleet.Models.First(m => m.EquipmentTypeId == type.Id && m.EquipmentLevel == 1);
            var site = o.Resources.Where(r => r.ItemId == item && r.Stock-r.Reserved >= amount*3 && (r.Owner == Actor ||
                (r.Stock-r.Reserved)*BasePrice(o,item) > r.PurchasePriceMinor) &&
                (r.Owner == Actor || ResourceRightsRules.Purchasable(Open(o),r.Public,r.Owner?.Value,r.Tenant?.Value)))
                .OrderByDescending(r => r.Owner == Actor).ThenByDescending(r => r.Position == history.Site)
                .ThenBy(r => Distance(o.Map,input.Position,r.Position)).FirstOrDefault();
            if (site is null) return null;
            long price = (machine is null ? model.PriceMinor : 0) + (site.Owner == Actor ? 0 : site.PurchasePriceMinor);
            ResearchObserver?.Invoke(new(o.Tick,Actor.Value,"Appraise","Equipment",item,Actual:gain,Required:price));
            if (machine is null && gain < price) return null;
            Goal(o,e,"Equipment",price,site.Position,"ManualHarvest");
            if (funds < price) return null;
            if (machine is null) return Buy(model,"BuyStrategicEquipment");
            if (exhausted)
            {
                if (system?.Trip is not null || !recurring) return null;
                if (machine.Mode != EquipmentMode.Off)
                    return One("RelocateEquipment",item,1,new(ActionKind.SetEquipmentMode,Equipment:machine.Id,Mode:EquipmentMode.Off));
                return At(o,machine.Position,"RelocateEquipment",item,new(ActionKind.PackEquipment,Equipment:machine.Id));
            }
            if (site.Owner == Actor && parked?.Attached == true) return Park();
            return DeployStrategicEquipment(o,machine,site);
        }
        if (machine.Mode != EquipmentMode.Automatic && funds > 0)
            return One("MechanizedSupply",item,1,new(ActionKind.SetEquipmentMode,Equipment:machine.Id,Mode:EquipmentMode.Automatic));

        if (system is not null)
        {
            if (funds > 0 && !system.Queue.Any(j => j.Enabled && j.Source == machine.StorageId && j.Destination == input.Id))
                return One("ConfigureInbound",item,1,new(ActionKind.SetTransportRoute,Logistics:system.Id,Source:machine.StorageId,
                    Destination:input.Id,ItemId:item,Enabled:true));
            return null;
        }
        var owned = fleet.Vehicles.FirstOrDefault(v => v.Model.EquipmentTypeId is null && !v.Model.MaterialsOnly && v.Logistics.Value == 0);
        if (owned is not null)
        {
            if (owned.State == "ServiceReserved") return null;
            if (parked?.Attached == true) return Park();
            if (owned.Vehicle.Driver == Actor.Value)
                return At(o,input.Position,"BringTruck",item,new(ActionKind.LeaveVehicle,VehicleId:owned.Vehicle.Id));
            if (owned.Position == input.Position)
                return At(o,input.Position,"AssignTruck",item,new(ActionKind.AssignVehicle,Enterprise:e.Id,VehicleId:owned.Vehicle.Id));
            return At(o,owned.Position,"CollectTruck",item,new(ActionKind.BoardVehicle,VehicleId:owned.Vehicle.Id));
        }
        if (!recurring || ordered || machine.CompletedCycles == 0 || funds < fleet.Models.Where(m =>
            !m.MaterialsOnly && m.EquipmentTypeId is null).Min(m => m.PriceMinor)) return null;
        VehicleModel? choice = null;
        long best = 0;
        // Для работающей машины сравниваем с вывозом из её бункера. В накопленной
        // истории уже есть такие рейсы, вторично вычитать из неё ручную добычу нельзя.
        long hand = (2*TravelTicks(o,input.Position,machine.Position) + 2*HandlingTicks(o,volume))
            * volume/Math.Max(1,Math.Min(volume,parked is null ? bag.Capacity : o.Economics.EnterpriseSupply!.CartCapacity));
        foreach (var model in fleet.Models.Where(m => m.EquipmentTypeId is null && !m.MaterialsOnly && m.PriceMinor <= funds))
        {
            long load = Math.Min(input.Capacity,Math.Min(level.StorageCapacity,model.CapacityVolume));
            if (load < volume) continue;
            long? travel = EstimateRoute(o,input.Position,machine.Position,model);
            if (travel is null) continue;
            long driver = o.LogisticsRules.WageMinor;
            long rate = fleet.BaseHandling > 0 ? fleet.LoadingRate(model,0) : model.HandlingMax;
            long duration = travel.Value*2 + 2*((load+rate-1)/rate);
            long road = 2L*Distance(o.Map,input.Position,machine.Position)*(o.PersonalAccount?.Rules?.LightIncrementMinor ?? 0) *
                (o.PersonalAccount?.Rules?.ClassFactors.GetValueOrDefault(model.Id,10000) ?? 10000)/10000;
            long cost = (driver*duration+road)*volume/load;
            long cycle = recipe.FullStaffTicks*recipe.RequiredStaff/Math.Max(1,e.Staff);
            long possible = horizon/Math.Max(cycle,Math.Max(market,duration*volume/load));
            long value = possible*(profit-machineWages-cost) - (profit-machineWages)*horizon/Math.Max(1,market+hand)
                - model.PriceMinor - wage*TravelTicks(o,fleet.Dealer,input.Position);
            ResearchObserver?.Invoke(new(o.Tick,Actor.Value,"Appraise","Freight",model.Id,Actual:value,Required:model.PriceMinor));
            if (value > best) { choice = model; best = value; }
        }
        if (choice is null) return null;
        Goal(o,e,"Freight",choice.PriceMinor,machine.Position,"RecurringFreight");
        return funds >= choice.PriceMinor ? Buy(choice,"BuyStrategicTransport") : null;
    }
}

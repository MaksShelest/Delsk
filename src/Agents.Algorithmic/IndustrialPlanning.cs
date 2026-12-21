using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    // Выработка за горизонт в полных партиях. Поставка, переработка и сбыт могут
    // идти параллельно, но две личные поездки собственника всегда последовательны.
    internal static long OperatingForecast(long horizon,long margin,long cycle,long ownerTicks,
        long freightTicks = 0,long extractionTicks = 0)
    {
        long interval = Math.Max(Math.Max(cycle,ownerTicks),Math.Max(freightTicks,extractionTicks));
        return horizon / Math.Max(1,interval) * margin;
    }

    private static long LoadShare(long ticks,long volume,long capacity) =>
        (ticks*volume+capacity-1) / capacity;

    private Candidate? PlanMachinery(ControllerObservation o, EnterpriseView e,RecipeDefinition recipe,
        ControllerInventory input,long funds,long demand,bool buy)
    {
        if (o.Fleet is not { } fleet || !_state.Settings.LogisticsEnabled || recipe.Ingredients.Length != 1)
            return null;
        var bag = Carrier(o);
        if (bag.OccupiedVolume > 0) return null;
        var history = _state.Business!;
        var part = recipe.Ingredients[0];
        var type = o.EquipmentTypes.FirstOrDefault(t => t.Accepts(part.ItemId));
        if (type is null) return null;
        var machine = o.Equipment.FirstOrDefault(m => m.TypeId == type.Id);
        var system = o.OwnLogistics.FirstOrDefault(l => l.EnterpriseId == e.Id);
        var truck = fleet.Vehicles.FirstOrDefault(v => v.Model.EquipmentTypeId is null &&
            !v.Model.MaterialsOnly && v.Logistics.Value == 0);
        bool attached = o.Economics!.Handcart?.Attached == true;
        Candidate Park() => One("ParkHandcart","BoardMachine",1,new(ActionKind.ParkHandcart));
        if (truck is not null && system is null && truck.State != "ServiceReserved")
        {
            if(Automates(o)&&truck.Vehicle.Driver==0)
                return One("AssignTruck",part.ItemId,1,new(ActionKind.AssignVehicle,Enterprise:e.Id,VehicleId:truck.Vehicle.Id));
            if (attached) return Park();
            if (truck.Vehicle.Driver == Actor.Value)
                return At(o,input.Position,"BringTruck",part.ItemId,new(ActionKind.LeaveVehicle,VehicleId:truck.Vehicle.Id));
            if (truck.Position == input.Position)
                return At(o,input.Position,"AssignTruck",part.ItemId,new(ActionKind.AssignVehicle,Enterprise:e.Id,VehicleId:truck.Vehicle.Id));
            return At(o,truck.Position,"CollectTruck",part.ItemId,new(ActionKind.BoardVehicle,VehicleId:truck.Vehicle.Id));
        }
        var level = type.Levels.Single(l => l.Level == (machine?.Level ?? 1)).ForResource(part.ItemId);
        bool exhausted = machine is { Deployed:true,CycleId:0 } &&
            o.Resources.Any(r => r.Position == machine.Position && r.Stock-r.Reserved < level.CycleQuantity &&
                (level.CycleQuantity-r.Stock+r.Reserved)*r.RegenerationTicks > r.RegenerationQuantity*_state.Settings.WageReviewTicks) &&
            Inventory(o,machine.StorageId).OccupiedVolume == 0;
        if (machine is { Deployed:true } && !exhausted && machine.Mode != EquipmentMode.Automatic && funds > 0)
            return One("MechanizedSupply",part.ItemId,1,new(ActionKind.SetEquipmentMode,Equipment:machine.Id,Mode:EquipmentMode.Automatic));
        bool deploy = machine is { Deployed:false } || exhausted;
        bool blocked=Automates(o)&&machine is {Deployed:true,ReasonCode:"NoOutputSpace"};
        if (!deploy && (system is not null && machine is not null || !blocked&&history.Trips < 3 || demand == 0 || !blocked&&o.Unemployed <= 0 ||
            fleet.OwnRequests.Length != 0 || !fleet.CatalogWaits.IsDefaultOrEmpty)) return null;

        var tractor=fleet.Models.FirstOrDefault(m=>m.EquipmentTypeId==type.Id&&m.EquipmentLevel==1);
        var site = o.Resources.Where(r => r.ItemId == part.ItemId && r.Stock-r.Reserved >= Math.Max(part.Quantity*3,level.CycleQuantity) &&
                (r.Owner == Actor || ResourceRightsRules.Purchasable(Open(o),r.Public,r.Owner?.Value,r.Tenant?.Value)))
            .Where(r=>!Automates(o)||tractor==null||
                ((_state.Review?.FailedSite!=r.Position||o.Tick>=_state.Review.AvoidUntil)&&
                 EstimateRoute(o,machine?.Position ?? fleet.Dealer,r.Position,tractor,machine?.Id.Value ?? 0)!=null))
            .OrderByDescending(r => r.Owner == Actor).ThenByDescending(r => history.Site == r.Position)
            .ThenBy(r => Distance(o.Map,input.Position,r.Position)).FirstOrDefault();
        if (deploy)
        {
            if(Automates(o)&&site==null&&machine!=null&&fleet.Vehicles.Any(v=>v.Vehicle.Id==machine.Id.Value&&v.Vehicle.Driver==Actor.Value))
                return One("LeaveBlockedMachine",part.ItemId,1,new(ActionKind.LeaveVehicle,VehicleId:machine.Id.Value));
            if (site is null || site.Owner != Actor && funds < site.PurchasePriceMinor) return null;
            if (exhausted)
            {
                if (system?.Trip is not null) return null;
                if (machine!.Mode != EquipmentMode.Off)
                    return One("RelocateEquipment",part.ItemId,1,new(ActionKind.SetEquipmentMode,Equipment:machine.Id,Mode:EquipmentMode.Off));
                return At(o,machine.Position,"RelocateEquipment",part.ItemId,new(ActionKind.PackEquipment,Equipment:machine.Id));
            }
            if (site.Owner == Actor && attached) return Park();
            return DeployStrategicEquipment(o,machine!,site);
        }

        if (!buy || demand <= 0 || Preference(o,e)=="Reserve") return null;
        long wage = o.EmploymentGroups.Single(g => g.Id.Value == e.Id.Value).WageMinor;
        long cost = WorkshopRules.Payroll(o.Economics.Workshops, wage, recipe.RequiredStaff * recipe.FullStaffTicks) + recipe.EnergyPerBatchMinor;
        long price = o.CapitalOffers.Where(a => a.ItemId == recipe.OutputItem && a.RemainingQuantity > 0)
            .Select(a => a.UnitPriceMinor).DefaultIfEmpty(0).Max();
        long sold = Math.Max(0,e.CompletedBatches*recipe.OutputQuantity-Free(Inventory(o,e.OutputId),recipe.OutputItem));
        long margin = Math.Min(price,BasePrice(o,recipe.OutputItem))*sold/Math.Max(1,e.CompletedBatches) - cost;
        if (margin <= 0) return null;
        var rules = o.Economics.EnterpriseSupply!;
        long horizon = UsesStrategicMedium ? rules.StrategicHorizonTicks ?? 30000 : rules.InvestmentHorizonTicks ?? 24000;
        long cycle = recipe.FullStaffTicks;
        long raw = part.Quantity*Volume(o,part.ItemId);
        long goods = recipe.OutputQuantity*Volume(o,recipe.OutputItem);
        long hand = o.Economics.Handcart is null ? bag.Capacity : o.Economics.EnterpriseSupply!.CartCapacity;
        long load = Math.Min(hand,demand*Volume(o,recipe.OutputItem));
        var market = o.ProductionContent!.Terminal;
        long sale = system is { CompletedTrips:>0 } ? 0 :
            LoadShare(2*TravelTicks(o,input.Position,market)+HandlingTicks(o,load)+o.Map.TradeWindowTicks,goods,Math.Max(1,load));
        long supply = LoadShare(history.OwnerTicks,raw,Math.Max(1,history.Volume));
        if(blocked)
        {
            long cart=Math.Min(hand,Math.Min(input.Capacity,level.StorageCapacity));
            supply=Math.Max(supply,LoadShare(2*TravelTicks(o,input.Position,machine!.Position)+
                2*HandlingTicks(o,cart),raw,Math.Max(1,cart)));
        }
        long extraction = LoadShare(level.CycleTicks,part.Quantity,level.CycleQuantity);
        long wages = extraction*level.WageMinor*level.CrewCapacity;
        long baseline = OperatingForecast(horizon,margin,cycle,supply+sale);
        long best = 0;
        (VehicleModel Model,Cell Site,long Cost,string Goal)? choice = null;
        void Consider(VehicleModel model,Cell route,long capital,long gain,string goal)
        {
            ResearchObserver?.Invoke(new(o.Tick,Actor.Value,"Appraise",goal,model.Id,Building:e.Id.Value,Actual:gain,Required:capital));
            if(Automates(o))
            {
                if(goal=="Freight")
                {
                    long hiring=o.LogisticsRules.WageMinor;
                    if(o.Unemployed==0)
                        hiring=Math.Max(hiring,o.LaborMarket.Where(x=>x.Headcount>0&&x.OwnerId!=Actor)
                            .Select(x=>x.WageMinor+_state.Settings.WageRaiseMinor).DefaultIfEmpty(hiring).Min());
                    if(hiring>_state.Settings.MaximumWageMinor||funds-capital<hiring*60)return;
                }
                if(gain<=capital)return;
                gain=gain*9/10;
                if(Preference(o,e)==goal || _state.Review?.Goal==goal)gain+=gain/8;
            }
            if (gain-capital <= best || funds < capital) return;
            best = gain-capital;
            choice = (model,route,capital,goal);
        }
        if (site is not null && machine is null && _state.Settings.EquipmentWeight != 0)
        {
            var model = fleet.Models.First(m => m.EquipmentTypeId == type.Id && m.EquipmentLevel == 1);
            long capacity = Math.Min(hand,level.StorageCapacity);
            long haul = LoadShare(2*TravelTicks(o,input.Position,site.Position)+2*HandlingTicks(o,capacity),raw,capacity);
            long capital = model.PriceMinor + (site.Owner == Actor ? 0 : site.PurchasePriceMinor);
            long periods = (site.Stock-site.Reserved + horizon/site.RegenerationTicks*site.RegenerationQuantity)/part.Quantity;
            long active = Math.Min(horizon,periods*Math.Max(cycle,Math.Max(extraction,haul+sale)));
            long gain = OperatingForecast(active,margin-wages,cycle,haul+sale,0,extraction)
                - OperatingForecast(active,margin,cycle,supply+sale);
            // У имеющейся машины один водитель. Рейсы сбыта и снабжения
            // последовательно занимают его, простой цеха с ними пересекается.
            if (system is { CompletedTrips:>0 } && fleet.Vehicles.FirstOrDefault(v => v.Vehicle.Id == system.VehicleId) is { } car &&
                EstimateRoute(o,input.Position,site.Position,car.Model) is long from &&
                EstimateRoute(o,input.Position,market,car.Model) is long to)
            {
                long rate = fleet.LoadingRate(car.Model,car.Vehicle.HandlingLevel);
                long pickup = o.Economics.Workshops?.CyclePercent is null ? capacity :
                    Math.Min(input.Capacity,Math.Min(level.StorageCapacity,car.Model.CapacityVolume));
                long freight = LoadShare(2*from+2*((pickup+rate-1)/rate),raw,pickup);
                long delivery = LoadShare(2*to+2*((load+rate-1)/rate),goods,Math.Max(1,load));
                long extra = freight*o.LogisticsRules.WageMinor;
                long shared = Math.Min(horizon,periods*Math.Max(cycle,Math.Max(extraction,freight+delivery)));
                gain = Math.Max(gain,OperatingForecast(shared,margin-wages-extra,cycle,0,freight+delivery,extraction)
                    - OperatingForecast(shared,margin,cycle,supply,delivery));
            }
            Consider(model,site.Position,capital,gain,"Equipment");
        }
        // Грузовик окупается и до покупки комбайна, если он возит оплачиваемые
        // партии на терминал. У машины на добыче дополнительно оцениваем подвоз.
        if (system is null && truck is null && _state.Settings.TransportWeight != 0)
        foreach (var model in fleet.Models.Where(m => m.EquipmentTypeId is null && !m.MaterialsOnly && m.PriceMinor <= funds))
        {
            long Benefit(Cell endpoint,long volume,long available,long owner,long profit,long yield)
            {
                long capacity = Math.Min(model.CapacityVolume,available);
                if (capacity <= 0)return long.MinValue/2;
                long? distance=EstimateRoute(o,input.Position,endpoint,model);
                if(Automates(o)&&endpoint==machine?.Position)
                {
                    Cell[] neighbors=[new(endpoint.X+1,endpoint.Z),new(endpoint.X-1,endpoint.Z),
                        new(endpoint.X,endpoint.Z+1),new(endpoint.X,endpoint.Z-1)];
                    distance=neighbors.Where(p=>p.X>=0&&p.X<o.Map.Width&&p.Z>=0&&p.Z<o.Map.Height)
                        .Select(p=>EstimateRoute(o,input.Position,p,model)).Min();
                }
                if(distance is not long travel)return long.MinValue/2;
                long rate = fleet.LoadingRate(model,0);
                long duration = 2*travel + 2*((capacity+rate-1)/rate);
                long road = 2L*Distance(o.Map,input.Position,endpoint)*(o.PersonalAccount?.Rules?.LightIncrementMinor ?? 0)
                    * (o.PersonalAccount?.Rules?.ClassFactors.GetValueOrDefault(model.Id,10000) ?? 10000)/10000;
                long operating = LoadShare(o.LogisticsRules.WageMinor*duration+road,volume,capacity);
                long freed=Automates(o)?Math.Max(0,supply+sale-owner):0;
                long value=Math.Min(profit/3,freed*_state.Settings.BaseWageMinor);
                if(Automates(o))operating+=LoadShare(BasePrice(o,"lubricant")+BasePrice(o,"spare"),
                    2*distance.Value*volume,Math.Max(1,capacity*o.Economics.Industry!.TruckDistance));
                return OperatingForecast(horizon,profit-operating+value,cycle,owner,LoadShare(duration,volume,capacity),yield) - baseline;
            }
            long delivery = _state.Settings.FutureContractsEnabled &&
                (!Automates(o)||machine==null&&e.ReasonCode=="NoOutputSpace") ?
                Benefit(market,goods,Math.Min(Inventory(o,e.OutputId).Capacity,demand*Volume(o,recipe.OutputItem)),supply,margin,0) : 0;
            long incoming = machine is { CompletedCycles:>0 } ?
                Benefit(machine.Position,raw,Math.Min(input.Capacity,level.StorageCapacity),sale,margin-wages,extraction) : 0;
            Consider(model,machine is not null && incoming > delivery ? machine.Position : market,model.PriceMinor,Math.Max(incoming,delivery),"Freight");
        }
        if (choice is not { } chosen) return null;
        Goal(o,e,chosen.Goal,chosen.Cost,chosen.Site,chosen.Goal == "Freight" ? "RecurringFreight" : "ManualHarvest");
        var listing = fleet.Stock.FirstOrDefault(s => s.ModelId == chosen.Model.Id);
        return At(o,fleet.Dealer,chosen.Goal == "Equipment" ? "BuyStrategicEquipment" : "BuyStrategicTransport",chosen.Model.Id,
            new(ActionKind.BuyVehicle,VehicleId:listing?.Id ?? 0,EquipmentTypeId:chosen.Model.Id));
    }

    // До решения окна и в начале найма не даём собственнику обогнать
    // собственного водителя, продать тот же остаток или подписаться повторно.
    private bool FulfilledByDriver(ControllerObservation o)
    {
        if (o.OwnMarketAllocations.Any(a => a.Buyer == Actor && a.RemainingQuantity > 0)) return false;
        if (!o.OwnSupplyRequests.IsEmpty) return true;
        return o.OwnDeliveryContracts.Where(c => c.Supplier == Actor && c.ClosedTick is null && c.UnprovidedQuantity > 0)
            .All(c => o.Tick < c.CreatedTick + o.DeliveryRules.ContractTtlTicks/2 &&
                o.OwnLogistics.Any(l => l.Enabled && l.Queue.Any(j => j.ContractId == c.Id && j.Enabled) &&
                    Free(Inventory(o,l.SourceInventory),c.ItemId) >= c.UnprovidedQuantity));
    }

    private Candidate? DispatchOrder(ControllerObservation o, EnterpriseView e,RecipeDefinition recipe,
        ControllerInventory output,CapitalOfferView[] offers,long funds)
    {
        if (!_state.Settings.FutureContractsEnabled || funds <= 0 || e.CompletedBatches <= 1) return null;
        long held = Free(output,recipe.OutputItem);
        long volume = Volume(o,recipe.OutputItem);
        var system = o.OwnLogistics.FirstOrDefault(l => l.EnterpriseId == e.Id);
        long carry = Carrier(o).Capacity/volume;
        if (held == 0) return null;
        if (_state.Settings.TradeEnabled && o.BuyOffers.Any(b => b.Status == "Open" && b.ItemId == recipe.OutputItem &&
            b.Buyer != Actor && CanTradeWith(o,b.Buyer)))
        {
            var offer = o.BuyOffers.Where(b => b.Status == "Open" && b.Buyer != Actor && CanTradeWith(o,b.Buyer) &&
                b.ItemId == recipe.OutputItem && b.RemainingQuantity > 0 && b.ExpiresAtTick > o.Tick)
                .OrderByDescending(b => b.UnitPriceMinor).ThenBy(b => b.Id).FirstOrDefault();
            if (offer is not null)
            {
                long q = Math.Min(offer.RemainingQuantity,Math.Min(held,Math.Min(carry,_state.Settings.BatchQuantity)));
                long time = TravelTicks(o,o.Participant.Position,output.Position) + TravelTicks(o,output.Position,offer.Position)
                    + o.Map.TradeWindowTicks + 2*HandlingTicks(o,q*volume);
                long alternative = offers.FirstOrDefault()?.UnitPriceMinor ?? BasePrice(o,recipe.OutputItem);
                long detour = Math.Max(0,time-TravelTicks(o,output.Position,o.ProductionContent!.Terminal)-o.Map.TradeWindowTicks);
                if (q > 0 && time < o.DeliveryRules.ContractTtlTicks && q*offer.UnitPriceMinor*o.DeliveryRules.FineBasisPoints/10000 <= funds &&
                    q*(offer.UnitPriceMinor-alternative) >= detour*_state.Settings.BaseWageMinor)
                    return One("AcceptDelivery",recipe.OutputItem,1,new(ActionKind.AcceptDeliveryQuantity,
                        BuyOfferId:offer.Id,OfferWindow:offer.Window,Quantity:q));
            }
        }
        if (system is null || system.Trip is { InboundSource.Value:0 } || !_state.Settings.LogisticsEnabled) return null;
        long capacity = FleetCargoCapacity(o,system)/volume;
        var vehicle = o.Fleet!.Vehicles.Single(v => v.Vehicle.Id == system.VehicleId);
        long wage = o.EmploymentGroups.Single(g => g.Id == system.GroupId).WageMinor;
        foreach (var offer in offers)
        {
            long quantity = Math.Min(Math.Min(held,capacity),offer.RemainingQuantity);
            if (quantity < Math.Min(recipe.OutputQuantity,carry) || offer.CutoffTick <= o.Tick ||
                EstimateRoute(o,output.Position,offer.Position,vehicle.Model) is not long travel) continue;
            long rate = o.Fleet.LoadingRate(vehicle.Model,vehicle.Vehicle.HandlingLevel);
            long duration = travel*2 + 3*((quantity*volume+rate-1)/rate);
            long budget = wage*duration;
            long value = quantity*offer.UnitPriceMinor;
            long security = value*o.DeliveryRules.FineBasisPoints/10000;
            long production = WorkshopRules.Payroll(o.Economics?.Workshops, _state.Settings.BaseWageMinor, recipe.RequiredStaff * recipe.FullStaffTicks) + recipe.EnergyPerBatchMinor;
            if (duration >= o.DeliveryRules.ContractTtlTicks || budget+security > funds ||
                value <= budget + production*quantity/recipe.OutputQuantity) continue;
            return One("AcceptCapitalDelivery",recipe.OutputItem,1,new(ActionKind.AcceptDeliveryQuantity,
                OfferId:offer.Id,OfferWindow:offer.Window,Quantity:quantity));
        }
        return null;
    }

    private bool MoreCapacityUseful(ControllerObservation o,EnterpriseView e,RecipeDefinition recipe,
        ControllerInventory input,ControllerInventory output,long demand)
    {
        if (e.Installations.Length > 0 || e.Workshops.Any(w => w.CompletedBatches == 0) ||
            _state.Settings.UpgradeWeight == 0) return false;
        long lines = e.Workshops.Length;
        long stock = recipe.Ingredients.Min(i => (Free(input,i.ItemId)+FreightDue(o,input.Id,i.ItemId))/i.Quantity);
        // Продажа на терминал повышает число рейсов, но ничего не говорит
        // о подвозе. Проверяем темп личного снабжения или повторяемую подачу
        // из накопителя с запасом на два запуска каждой работающей линии.
        var history = _state.Business!;
        long volume = recipe.Ingredients.Sum(i => i.Quantity*Volume(o,i.ItemId));
        bool manual = history.Trips >= 3 && history.Volume > 0 &&
            LoadShare(history.OwnerTicks,volume,history.Volume)*lines < recipe.FullStaffTicks;
        bool incoming = o.OwnLogistics.Any(l => l.EnterpriseId == e.Id && l.InboundEnabled && l.CompletedTrips > 0 &&
            l.Queue.Any(j => j.Enabled && j.Destination == input.Id && recipe.Uses(j.ItemId)));
        bool fed = stock >= 2*lines && (manual || incoming);
        if (o.Economics?.Workshops?.CyclePercent is not null)
        {
            // Отдельно проверяем каждое плечо. Старый счётчик рейсов включает сбыт.
            // Разрешаем пересмотр при появлении поставщика или подтверждённого запаса.
            long availableTicks = recipe.FullStaffTicks * 100 /
                Math.Max(1, o.Economics.Workshops.Productivity(Math.Clamp(e.Staff, recipe.MinimumStaff, recipe.RequiredStaff), recipe));
            long haul = 0;
            bool covered = true;
            foreach (var part in recipe.Ingredients)
            {
                long contracted = o.OwnDeliveryContracts.Where(c => c.Buyer == Actor && c.DestinationInventory == input.Id &&
                    c.ItemId == part.ItemId && c.ClosedTick is null).Sum(c => c.RemainingQuantity);
                if (contracted + Free(input, part.ItemId) >= (lines + 1) * part.Quantity * 2) continue;
                var route = o.OwnLogistics.FirstOrDefault(l => l.EnterpriseId == e.Id && l.InboundEnabled &&
                    l.Queue.Any(j => j.Enabled && j.Destination == input.Id && j.ItemId == part.ItemId));
                var job = route?.Queue.First(j => j.Enabled && j.Destination == input.Id && j.ItemId == part.ItemId);
                var truck = o.Fleet?.Vehicles.FirstOrDefault(v => v.Vehicle.Id == route?.VehicleId);
                if (job is null || truck is null) { covered &= manual; continue; }
                var source = Inventory(o, job.Source);
                long capacity = Math.Min(source.Capacity, Math.Min(input.Capacity,truck.Model.CapacityVolume));
                long travel = EstimateRoute(o,input.Position,source.Position,truck.Model) ?? long.MaxValue / 10000;
                long rate = o.Fleet!.LoadingRate(truck.Model,truck.Vehicle.HandlingLevel);
                if (capacity <= 0 || travel > availableTicks * capacity) { covered = false; break; }
                haul += LoadShare(2 * (travel + (capacity + rate - 1) / rate),part.Quantity * Volume(o,part.ItemId),capacity);
                var extractor = o.Equipment.FirstOrDefault(m => m.StorageId == source.Id);
                if (extractor is not null)
                {
                    var level = o.EquipmentTypes.Single(t => t.Id == extractor.TypeId).Levels.Single(l => l.Level == extractor.Level).ForResource(part.ItemId);
                    covered &= extractor.Mode == EquipmentMode.Automatic && extractor.ReasonCode != "ResourceDepleted" &&
                        level.CycleQuantity * availableTicks >= part.Quantity * (lines + 1) * level.CycleTicks;
                }
            }
            fed = covered && haul * (lines + 1) <= availableTicks &&
                (stock >= lines || recipe.Ingredients.All(i => o.OwnDeliveryContracts.Any(c => c.Buyer == Actor &&
                    c.ItemId == i.ItemId && c.DestinationInventory == input.Id && c.ClosedTick is null)));
        }
        bool market = demand >= recipe.OutputQuantity*lines && Free(output,recipe.OutputItem) < demand;
        bool useful = fed && market && o.Unemployed >= recipe.MinimumStaff;
        if (!useful)
            ResearchObserver?.Invoke(new(o.Tick,Actor.Value,"NotGenerated","ExpandEnterprise",
                !fed ? "SupplyFirst" : !market ? "SalesFirst" : "InsufficientStaff",Building:e.Id.Value,Actual:stock,Required:2*lines));
        return useful;
    }

    internal Candidate? TradingAccess(ControllerObservation o, EnterpriseView e,RecipeDefinition recipe,long funds)
    {
        if (!_state.Settings.TradeEnabled || !_state.Settings.FutureContractsEnabled || o.TradingParticipants.Contains(Actor) ||
            e.CompletedBatches < 3 || o.Fleet is not { } fleet || fleet.OwnRequests.Length > 0 || !fleet.CatalogWaits.IsDefaultOrEmpty ||
            o.Economics?.Handcart is { Attached:false } || Carrier(o).OccupiedVolume > 0) return null;
        var shop = o.BuildingTypes.FirstOrDefault(t => t.Kind == BuildingKind.Shop)?.Levels[0];
        var plot = o.Plots.Where(p => p.IsShopSite && p.BuildingId is null && (p.OwnerId is null || p.OwnerId == Actor))
            .OrderByDescending(p => p.OwnerId == Actor).FirstOrDefault();
        if (shop is null || plot is null) return null;
        long cost = shop.PriceMinor + (plot.OwnerId == Actor ? 0 : plot.PriceMinor) +
            shop.Materials.Sum(m => m.Quantity*BasePrice(o,m.ItemId));
        if (funds < 2*cost) return null;
        // Продавец стройматериалов открывает доступ при нескольких потенциальных
        // заказчиках. Покупатель учитывает только уже открытые торговые точки.
        var type = o.BuildingTypes.Single(t => t.Id == o.Buildings.Single(x => x.Id.Value == e.Id.Value).TypeId);
        var future = type.Levels.Where(l => l.Level > e.Level).SelectMany(l => l.Materials);
        if (type.WorkshopOutfit is { } outfit)
        {
            int extra = type.Levels.Max(l => l.WorkshopSlots) - e.Workshops.Length;
            future = future.Concat(Enumerable.Repeat(outfit,Math.Max(0,extra)).SelectMany(w => w.Materials));
        }
        long value = 0;
        foreach (var item in future.GroupBy(m => m.ItemId))
        {
            if (!StartingSpecializations.StarterProduct(item.Key,o.Economics?.IndustrialOpening==true)) continue;
            var import = o.ProductionContent!.Rules.Imports.FirstOrDefault(i => i.ItemId == item.Key);
            if (import is null) continue;
            long price = Math.Min(import.UnitPriceMinor-1,BuyLimit(o,item.Key));
            if (item.Key == recipe.OutputItem)
                value += Math.Max(0,price-BasePrice(o,item.Key))*item.Sum(m => m.Quantity)*
                    o.City.Participants.Count(p => p.Actor != Actor && p.Employed > 0);
            else if (!o.TradingParticipants.IsEmpty)
            {
                long volume = item.Sum(m => m.Quantity)*Volume(o,item.Key);
                long trips = (volume+Carrier(o).Capacity-1)/Carrier(o).Capacity;
                long trip = TravelTicks(o,Inventory(o,e.InputId).Position,o.ProductionContent.Terminal)*2;
                value += Math.Max(0,import.UnitPriceMinor-price)*item.Sum(m => m.Quantity) +
                    (trips*trip+2*HandlingTicks(o,volume))*_state.Settings.BaseWageMinor;
            }
        }
        if (value < cost) return null;
        return MarketCandidates(o).FirstOrDefault(c => c.Goal == "BuildShop");
    }
}

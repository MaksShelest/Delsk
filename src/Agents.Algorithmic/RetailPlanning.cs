using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    // Покупка не прерывает уже идущую работу. План обхода пересматриваем
    // между рейсами, только для назначенных машин и не более двух источников.
    private IEnumerable<Candidate> RetailRemote(ControllerObservation o)
    {
        if (o.Retail is not { } market || o.Tick % 12 != Actor.Value % 12 || o.Enterprises.Length == 0) yield break;
        long reserve = OperatingReserve(o);
        long funds = o.Account.AvailableMinor - reserve;
        var stall = o.Buildings.FirstOrDefault(b => b.Kind == BuildingKind.Shop);
        if(o.Economics?.Industry!=null&&_state.Settings.LogisticsEnabled&&funds>0)
            foreach(var route in market.Routes.Where(t=>t.Paused&&t.State=="ReviewDestination"))
            {
                var action=route.Plan.Stops[route.Stop].Actions[route.Operation];
                var destination=o.Inventories.FirstOrDefault(i=>i.Id.Value==action.Inventory);
                if(!action.Load&&destination!=null&&FreeVolume(destination)>=Volume(o,action.Item))
                    yield return One("TruckRoute","DestinationFree",235000,
                        new(ActionKind.SetItinerary,VehicleId:route.Vehicle,Enabled:true));
            }
        if(Automates(o)&&_state.Settings.LogisticsEnabled&&_state.Review is {} review&&o.Tick>=review.DriverReview)
        {
            foreach(var r in market.Routes.Where(r=>r.Paused&&r.State=="ReviewRoute"&&o.Tick>=review.RetryRoute))
            {
                var step=r.Plan.Stops[r.Stop].Actions[r.Operation];
                if(step.Inventory==0&&!o.CapitalOffers.Any(x=>x.ItemId==step.Item&&x.RemainingQuantity>0))continue;
                if(funds<=0)continue;
                _state=_state with {Review=review with {RetryRoute=o.Tick+320}};
                yield return One("TruckRoute","RetryService",235000,
                    new(ActionKind.SetItinerary,VehicleId:r.Vehicle,Enabled:true));
            }
            foreach(var r in market.Routes.Where(r=>!r.Paused&&r.State=="NoDriver"))
            {
                var job=o.OwnLogistics.Single(l=>l.VehicleId==r.Vehicle);
                var group=o.EmploymentGroups.Single(g=>g.Id==job.GroupId);
                long offer=Math.Min(_state.Settings.MaximumWageMinor,Math.Max(group.WageMinor+_state.Settings.WageRaiseMinor,_state.Settings.BaseWageMinor));
                if(group.Headcount>0||group.PendingWageMinor!=null||group.PendingAttractionWageMinor!=null||
                    offer<=group.WageMinor||funds<offer*_state.Settings.WageReviewTicks)continue;
                if((review.Samples??[]).TakeLast(4).Count(x=>x=="NoDriver")<4)continue;
                _state=_state with {Review=review with {DriverReview=o.Tick+180}};
                yield return One("AdjustWage","DriverShortage",230000,new(ActionKind.SetWage,Group:group.Id,WageMinor:offer));
            }
        }
        foreach (var e in o.Enterprises.Take(3))
        {
            var recipe = o.Map.Recipes.Single(r => r.Id == e.RecipeId);
            var input = Inventory(o,e.InputId);
            var output = Inventory(o,e.OutputId);
            string product = recipe.OutputItem;
            if (funds > 0 && e.Enabled && _state.Settings.LogisticsEnabled && o.Fleet != null &&
                o.OwnLogistics.FirstOrDefault(x => x.EnterpriseId == e.Id) is { Trip:null, VehicleId:>0 } line &&
                !market.Routes.Any(r => r.Vehicle == line.VehicleId) &&
                FreightDecision(o,e,recipe,line,market,stall,funds) is {} dispatch) yield return dispatch;
            if (!_state.Settings.TradeEnabled || stall is null || funds <= 0) continue;
            var mine = market.Offers.Where(x => x.Seller == Actor.Value).ToArray();
            long cost = WorkshopRules.Payroll(o.Economics?.Workshops,_state.Settings.BaseWageMinor,recipe.FullStaffTicks*recipe.RequiredStaff)
                + recipe.EnergyPerBatchMinor;
            long revenue = BasePrice(o,product)*recipe.OutputQuantity;
            var goods = Inventory(o,stall.InputId);
            if(o.Economics?.Industry is {} policy)
            {
                foreach(var option in LocalMarket(o,e,market,stall,mine,recipe,policy,funds,reserve))
                    yield return option;
                continue;
            }
            long competing = market.Offers.Where(x => x.Seller != Actor.Value && x.Shelf.Item == product && x.Units > 0)
                .Select(x => x.Shelf.Price).DefaultIfEmpty(BasePrice(o,product)+1).Min();
            long price = Math.Max(1,Math.Max(cost/recipe.OutputQuantity+1,
                Math.Max(BasePrice(o,product)*9/10,Math.Min(BasePrice(o,product),competing-1))));
            var shelf = mine.FirstOrDefault(x => x.Shelf.Item == product);
            if (shelf == null && mine.Length < TradeRules.Slots(stall.Level) ||
                shelf != null && shelf.Shelf.Target == null && stall.Level >= 2)
            {
                long target = Math.Min(goods.Capacity/Volume(o,product),recipe.OutputQuantity*3);
                yield return One("SetShelf",product,165000,new(ActionKind.SetShelf,Building:stall.Id,ItemId:product,
                    UnitPriceMinor:price,Enabled:true,StockTarget:stall.Level < 2 ? null : new(target,target/3)));
            }
            if (shelf != null && stall.Level < 4 && shelf.Revenue > 0)
            {
                var next = o.BuildingTypes.Single(t => t.Id == stall.TypeId).Levels.Single(x => x.Level == stall.Level+1);
                if (funds >= next.PriceMinor && shelf.Revenue >= next.PriceMinor &&
                    next.Materials.All(m => Free(goods,m.ItemId) >= m.Quantity))
                    yield return One("UpgradeShop",product,150000,new(ActionKind.UpgradeBuilding,Building:stall.Id));
            }
            foreach (var part in recipe.Ingredients)
            {
                long deficit = Math.Min(FreeVolume(input)/Volume(o,part.ItemId),part.Quantity*2 -
                    o.Inventories.Sum(i => Free(i,part.ItemId)));
                if (deficit <= 0 || revenue <= cost) continue;
                long ceiling = Math.Min(BuyLimit(o,part.ItemId),(revenue-cost)*4/5/part.Quantity);
                var best = market.Offers.Where(x => x.CanOrder > 0 && x.Shelf.Item == part.ItemId && x.Shelf.Price <= ceiling)
                    .OrderBy(x => x.Shelf.Price + TravelTicks(o,x.Position,input.Position)*_state.Settings.BaseWageMinor/
                        Math.Min(deficit,x.CanOrder)).ThenBy(x => x.Shelf.Shop).FirstOrDefault();
                if (best == null)
                {
                    if (ceiling>0 && e.CompletedBatches>0 && e.Enabled && funds >= ceiling*part.Quantity &&
                        !market.Demand.Any(n=>n.Buyer==Actor.Value && n.Item==part.ItemId) &&
                        !e.SupplyPlans.Any(p=>p.ItemId==part.ItemId))
                        yield return One("PublishNeed",part.ItemId,130000,new(ActionKind.PublishNeed,ItemId:part.ItemId,
                            Quantity:2*part.Quantity,MaximumPriceMinor:ceiling,WageMinor:reserve));
                    continue;
                }
                long q = Math.Min(funds/best.Shelf.Price,Math.Min(deficit,best.CanOrder));
                if (q > 0 && q*(ceiling-best.Shelf.Price) > TravelTicks(o,best.Position,input.Position)*_state.Settings.BaseWageMinor)
                    yield return One("BuyGoods",part.ItemId,230000,new(ActionKind.BuyGoods,Building:new(best.Shelf.Shop),
                        ItemId:part.ItemId,Quantity:q,UnitPriceMinor:best.Shelf.Price));
            }
        }
    }

    private Candidate? RetailHaul(ControllerObservation o, EnterpriseView e,RetailView market)
    {
        if (o.Fleet?.Vehicles.Any(v => v.Vehicle.Driver == Actor.Value) == true) return null;
        var carrier = Carrier(o);
        var input = Inventory(o,e.InputId);
        Candidate Haul(ControllerInventory from,ControllerInventory to,string item,long quantity)
        {
            var steps = new List<PlanStep>();
            Move(steps,o.Participant.Position,from.Position);
            steps.Add(StockTransfer(from,carrier,item,quantity));
            Move(steps,from.Position,to.Position);
            steps.Add(StockTransfer(carrier,to,item,quantity));
            return new("ShopHaul",item,1,steps.ToArray());
        }
        if(o.Economics?.Industry is {} policy)
            return IndustrialDelivery(o,e,market,policy);
        foreach (var r in market.Waiting)
        {
            if (market.Routes.Any(t => t.Plan.Stops.Any(s => s.Actions.Any(a => a.Inventory == r.Inventory)))) continue;
            if (!o.Map.Recipes.Any(recipe => recipe.Id == e.RecipeId && recipe.Ingredients.Any(m => m.ItemId == r.Item))) continue;
            var source = Inventory(o,new(r.Inventory));
            long q = Math.Min(Free(source,r.Item),Math.Min(FreeVolume(input),FreeVolume(carrier))/Volume(o,r.Item));
            if (q > 0) return Haul(source,input,r.Item,q);
        }
        if (carrier.OccupiedVolume != 0 || e.CompletedBatches == 0 || o.Development?.Preparing.Contains(e.Id.Value) == true)
            return null;
        var shop = o.Buildings.FirstOrDefault(s => s.Kind == BuildingKind.Shop);
        if (shop == null) return null;
        var goods = Inventory(o,shop.InputId);
        var recipe = o.Map.Recipes.Single(r => r.Id == e.RecipeId);
        string item = recipe.OutputItem;
        var shelf = market.Offers.FirstOrDefault(x => x.Seller == Actor.Value && x.Shelf.Item == item);
        if (shelf == null || market.Routes.Any(t => t.Plan.Stops.Any(s => s.Actions.Any(a => a.Inventory == goods.Id.Value)))) return null;
        // Если выручка уже покрывает улучшение, привезти недостающие материалы
        // из собственных запасов, сохранив сырьё для двух следующих партий.
        if (shop.Level < 4)
        {
            var next = o.BuildingTypes.Single(t => t.Id == shop.TypeId).Levels.Single(x => x.Level == shop.Level+1);
            long expense = next.PriceMinor+next.Materials.Sum(m=>m.Quantity*BasePrice(o,m.ItemId));
            if (shelf.Revenue >= expense && o.Account.AvailableMinor >= OperatingReserve(o)+expense)
                foreach (var m in next.Materials)
                {
                    long left = m.Quantity-Free(goods,m.ItemId);
                    if (left <= 0) continue;
                    long safety = 2*recipe.Ingredients.Where(x=>x.ItemId==m.ItemId).Sum(x=>x.Quantity);
                    var store = new[]{Inventory(o,e.OutputId),input}.FirstOrDefault(i =>
                        Free(i,m.ItemId) >= left+(i==input?safety:0));
                    if (store == null) continue;
                    long q = Math.Min(left,Math.Min(FreeVolume(goods),FreeVolume(carrier))/Volume(o,m.ItemId));
                    if (q > 0 && shelf.Revenue-expense > TravelTicks(o,store.Position,goods.Position)*_state.Settings.BaseWageMinor)
                        return Haul(store,goods,m.ItemId,q);
                }
        }
        long demand = market.Demand.Where(d => d.Buyer != Actor.Value && d.Item == item && d.Ceiling >= shelf.Shelf.Price).Sum(d => d.Funded)
            + (o.CityDemand?.Offers.Where(x => !x.Municipal && x.ItemId == item && x.UnitPriceMinor >= shelf.Shelf.Price).Sum(x => x.Quantity) ?? 0);
        if (demand <= shelf.Units) return null;
        var output = Inventory(o,e.OutputId);
        long volume = Volume(o,item);
        long quantity = Math.Min(Free(output,item),Math.Min(demand-shelf.Units,Math.Min(FreeVolume(goods),FreeVolume(carrier))/volume));
        long travel = TravelTicks(o,output.Position,goods.Position);
        if (quantity > 0 && quantity*shelf.Shelf.Price > _state.Settings.BaseWageMinor*travel)
            return Haul(output,goods,item,quantity);
        return null;
    }

    internal static bool WorthTrip(long volume,long capacity,long benefit,long cost,long ticks,long alternative,bool urgent)
    {
        if (volume <= 0 || benefit <= cost || ticks <= 0 || capacity <= 0) return false;
        long percent = volume*100/capacity;
        int hurdle = percent >= 90 ? 0 : percent >= 70 ? 1 : percent >= 50 ? 2 : percent >= 30 ? 3 : percent >= 10 ? 5 : 10;
        return benefit - cost > ticks * alternative * (urgent ? 1 : hurdle);
    }

    private Candidate? FreightDecision(ControllerObservation o,EnterpriseView e,RecipeDefinition recipe,
        LogisticsView line,RetailView market,ControllerBuilding? shop,long funds)
    {
        var v = o.Fleet!.Vehicles.Single(x => x.Vehicle.Id == line.VehicleId);
        if (Inventory(o,v.Vehicle.CargoInventory).OccupiedVolume != 0) return null;
        if(Automates(o))return RecurringFreight(o,e,recipe,line,market,shop,funds);
        var input = Inventory(o,e.InputId);
        long capacity = v.Model.CapacityVolume, room = Math.Min(capacity,FreeVolume(input));
        long wage = o.EmploymentGroups.Single(g => g.Id == line.GroupId).WageMinor;
        var stops = new List<FreightStop>();
        var deliveries = new List<CargoAction>();
        long travel = 0, benefit = 0, expected = 0;
        bool urgent = false;
        Cell at = v.Position;
        foreach (var part in recipe.Ingredients.Take(2))
        {
            string item = part.ItemId;
            var receipt = market.Waiting.FirstOrDefault(r => r.Item == item);
            var machine = o.Equipment.FirstOrDefault(m => m.Deployed == true && m.Motion == null &&
                o.EquipmentTypes.Single(t => t.Id == m.TypeId).Accepts(item));
            if (receipt == null && machine == null) continue;
            var source = Inventory(o,receipt != null ? new(receipt.Inventory) : machine!.StorageId);
            long deficit = InputTarget(o,input,recipe,part) - Free(input,item) - FreightDue(o,input.Id,item);
            if (deficit <= 0 || EstimateRoute(o,at,source.Position,v.Model,line.VehicleId) is not long approach) continue;
            long quantity = Free(source,item);
            if (receipt == null && machine is { Mode: EquipmentMode.Automatic, CycleId:>0 })
            {
                var level = o.EquipmentTypes.Single(t => t.Id == machine.TypeId).Levels.Single(x => x.Level == machine.Level).ForResource(item);
                quantity += Math.Min(FreeVolume(source)/Volume(o,item),approach/level.CycleTicks*level.CycleQuantity);
            }
            quantity = Math.Min(quantity,Math.Min(deficit,room/Volume(o,item)));
            if (quantity <= 0) continue;
            long volume = quantity*Volume(o,item);
            expected += volume;
            room -= volume;
            urgent |= receipt != null || Free(input,item) < part.Quantity;
            travel += approach;
            benefit += quantity*BasePrice(o,item);
            stops.Add(new([new(source.Id.Value,item,true,quantity)]));
            deliveries.Add(new(input.Id.Value,item,false));
            at = source.Position;
        }
        if (stops.Count == 0 || EstimateRoute(o,at,input.Position,v.Model) is not long back) return null;
        travel += back;
        string product = recipe.OutputItem;
        var target = market.Offers.FirstOrDefault(x => x.Seller == Actor.Value && x.Shelf.Item == product);
        bool restock = false;
        if (shop != null && target?.Shelf.Target is {} goal && target.Units <= goal.ReorderAt &&
            EstimateRoute(o,input.Position,shop.Position,v.Model) is long extra)
        {
            long quantity = Math.Min(goal.Units-target.Units,Math.Min(Free(Inventory(o,e.OutputId),product),
                Math.Min(capacity,FreeVolume(Inventory(o,shop.InputId)))/Volume(o,product)));
            if (quantity > 0 && quantity*target.Shelf.Price > extra*wage)
            {
                deliveries.Add(new(e.OutputId.Value,product,true,quantity,true));
                travel += extra;
                restock = true;
            }
        }
        long rate = Math.Max(1,o.Fleet.LoadingRate(v.Model,v.Vehicle.HandlingLevel));
        long duration = Math.Max(1,travel+2*((expected+rate-1)/rate));
        long cost = wage*duration + travel*(o.PersonalAccount?.Rules?.LightIncrementMinor ?? 0);
        if (urgent) benefit += Math.Max(0,recipe.OutputQuantity*BasePrice(o,product)-recipe.EnergyPerBatchMinor-
            WorkshopRules.Payroll(o.Economics?.Workshops,_state.Settings.BaseWageMinor,recipe.RequiredStaff*recipe.FullStaffTicks)
            -recipe.Ingredients.Sum(m => m.Quantity*BasePrice(o,m.ItemId)));
        if (cost > funds || !WorthTrip(expected,capacity,benefit,cost,duration,Math.Max(1,wage/3),urgent)) return null;
        stops.Add(new([..deliveries]));
        if (restock) stops.Add(new([new(shop!.InputId.Value,product,false)]));
        return One("TruckRoute",urgent ? "Urgent" : "GroupedFreight",215000,
            new(ActionKind.SetItinerary,VehicleId:line.VehicleId,Route:new("Снабжение "+e.Id.Value,[..stops],false,LoadSplit.Demand)));
    }
}

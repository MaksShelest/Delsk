using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

internal static class PickupRoutes
{
    internal static bool Purchase(Business b,Options options,Line l,ControllerInventory dest,string item,
        long missing,long have,long id,long price,long quantity,Cell at,bool wholesale,long value,long expiry=long.MaxValue)
    {
        if(!b.Settings.LogisticsEnabled || b.O.Retail is not {} market || b.O.Fleet is not {} fleet)return false;
        var job=b.O.OwnLogistics.FirstOrDefault(x=>x.EnterpriseId==l.Plant.Id && x.VehicleId>0 &&
            x.Trip==null && x.Queue.Length==0 && !market.Routes.Any(r=>r.Vehicle==x.VehicleId && (b.Stable || !r.Paused) && r.State!="Completed"));
        if(job==null || b.Store(job.CargoInventory).OccupiedVolume!=0 ||
            fleet.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==job.VehicleId && v.Vehicle.Driver==0) is not {} truck ||
            b.O.EmploymentGroups.FirstOrDefault(g=>g.Id==job.GroupId) is not {} crew)return false;
        long capacity=truck.Model.CapacityVolume;
        if(quantity*b.Volume(item)>capacity || b.Stable && (crew.WageMinor<=0 ||
            crew.Headcount==0 && b.O.Unemployed==0 || truck.Vehicle.Installation!=null ||
            truck.State=="ServiceReserved"))return false;
        long speed=fleet.LoadingRate(truck.Model,truck.Vehicle.HandlingLevel);
        long wage=Ceil(Math.Max(1,crew.WageMinor)*(b.O.Economics?.Workshops?.WagePercent??100),100);
        long handling=2*Ceil(quantity*b.Volume(item),speed);
        long transit=0;
        long Cost(Cell from,Cell to)
        {
            if(from==to)return 0;
            var leg=Freight.Quote(b,from,to,truck.Model,job.VehicleId,at);
            transit+=leg?.Ticks??1000000;
            return leg==null?long.MaxValue/8:leg.Ticks*wage+leg.RoadMinor+leg.WearMinor;
        }
        long approach=Cost(truck.Position,at);
        long returning=Cost(at,dest.Position);
        if (b.Plan!=null && b.Tick+transit+handling>=expiry) return false;
        long expense=quantity*price+approach+returning+handling*wage;
        long own=b.HaulTime(b.Travel(b.O.Participant.Position,at)+b.Travel(at,dest.Position)+2*Handling(b,quantity*b.Volume(item)));
        if(expense>=value || expense-quantity*price>own || expense+b.Reserve>b.Cash)return false;
        List<FreightStop> stops=[];
        // Не считать бесплатным заезд в лавку. Загрузка и разгрузка идут в обоих вариантах.
        if(Free(l.Output,l.Product)>0 && b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is {} shop &&
           shop.Position!=at && l.Output.Position!=shop.Position && l.Product!=item &&
           market.Offers.FirstOrDefault(x=>x.Seller==b.Actor && x.Shelf.Item==l.Product && x.Shelf.Open) is {} shelf)
        {
            long demand=ShopPolicy.Demand(b,l.Product).Qty;
            long q=Math.Min(Math.Min(capacity/b.Volume(l.Product),b.Room(b.Store(shop.InputId),l.Product)),
                Math.Min(demand-shelf.Units,LocalTrade.Surplus(b,l.Output,l.Product,Free(l.Output,l.Product))));
            if(q>0)
            {
                long first=Cost(truck.Position,l.Output.Position)+Cost(l.Output.Position,shop.Position);
                long onward=Cost(shop.Position,at);
                long separate=first+Cost(shop.Position,l.Output.Position)+Cost(l.Output.Position,at);
                long extra=Math.Max(0,first+onward-approach)+2*Ceil(q*b.Volume(l.Product),speed)*wage;
                long margin=q*(shelf.Shelf.Price-LocalTrade.Cost(b,l));
                bool timely=true;
                if (b.Plan!=null)
                {
                    var direct=Circuit.Price(b,truck,crew.WageMinor,quantity*b.Volume(item),0,truck.Position,at,dest.Position);
                    var standalone=Circuit.Price(b,truck,crew.WageMinor,q*b.Volume(l.Product),0,truck.Position,
                        l.Output.Position,shop.Position,truck.Position);
                    var together=Circuit.Price(b,truck,crew.WageMinor,q*b.Volume(l.Product),handling,
                        truck.Position,l.Output.Position,shop.Position,at,dest.Position);
                    long cover=Remaining(l)+(have/Math.Max(1,l.Recipe.Ingredients.FirstOrDefault(i=>i.ItemId==item)?.Quantity??1))*Cycle(l);
                    timely=direct!=null && standalone!=null && together!=null && b.Tick+together.Value.Ticks<expiry &&
                        together.Value.Ticks<direct.Value.Ticks+standalone.Value.Ticks &&
                        together.Value.Expense<direct.Value.Expense+standalone.Value.Expense;
                    if (timely)
                    {
                        long delay=Math.Max(0,together!.Value.Ticks-Math.Max(cover,direct!.Value.Ticks));
                        long opportunity=delay*Math.Max(0,l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)))/Cycle(l);
                        margin-=opportunity+Economics.Tax(b,q*shelf.Shelf.Price);
                        extra=Math.Max(0,together.Value.Expense-direct.Value.Expense);
                    }
                }
                if(timely && first+onward<separate && margin>extra && expense+extra+b.Reserve<=b.Cash)
                {
                    stops.Add(new([new(l.Output.Id.Value,l.Product,true,q,Optional:true)]));
                    stops.Add(new([new(shop.InputId.Value,l.Product,false,Optional:true)]));
                    expense+=extra;
                    value+=margin;
                }
            }
        }
        long target=Math.Min(have+missing,Free(dest,item)+b.Room(dest,item));
        bool repeat=b.Stage>=3 && target>1 && (l.Workshop.CompletedBatches>0 || l.Service?.Inventory==dest.Id.Value);
        StockTarget? policy=repeat?new(target,Math.Min(target-1,Math.Max(1,target/3))):null;
        var order=new PurchaseInstruction(wholesale?id:0,wholesale?0:id,price,policy,
            b.Plan==null?b.Reserve:b.Reserve+l.BatchCost);
        stops.Add(new([new(0,item,true,quantity,Purchase:order)]));
        var unload=new List<CargoAction> { new(dest.Id.Value,item,false) };
        if (b.Plan!=null && dest.Id==l.Input.Id && quantity*b.Volume(item)<capacity)
        {
            long room=capacity-quantity*b.Volume(item);
            long storage=dest.Capacity-dest.OccupiedVolume-dest.ReservedCapacity-quantity*b.Volume(item);
            foreach (var part in l.Recipe.Ingredients.Where(x=>x.ItemId!=item).Take(b.Depth))
            {
                string other=part.ItemId;
                long demand=b.Batches.GetValueOrDefault(l.Workshop.Id)*part.Quantity-b.O.Inventories.Sum(i=>Free(i,other));
                if (demand<=0 || market.Waiting.Any(w=>w.Item==other) ||
                    Provision.Incoming(b,l,other,0,b.CrisisTicks)>0) continue;
                var seller=market.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Open && x.Shelf.Item==other &&
                    x.Units>0 && x.Position!=at && x.Position!=dest.Position && x.Shelf.Price<=b.Base(other))
                    .OrderBy(x=>x.Shelf.Price).ThenBy(x=>x.Shelf.Shop).FirstOrDefault();
                if (seller==null) continue;
                long n=Math.Min(Math.Min(storage,room)/b.Volume(other),Math.Min(demand,seller.Units));
                if (n<=0) continue;
                long volume=n*b.Volume(other);
                long queue=b.Settings.DecisionIntervalTicks;
                var first=Circuit.Price(b,truck,crew.WageMinor,quantity*b.Volume(item),queue,truck.Position,at,dest.Position);
                var alone=Circuit.Price(b,truck,crew.WageMinor,volume,queue,dest.Position,seller.Position,dest.Position);
                var both=Circuit.Price(b,truck,crew.WageMinor,volume,handling+2*queue,truck.Position,at,seller.Position,dest.Position);
                if (first==null || alone==null || both==null || b.Tick+both.Value.Ticks>=expiry) continue;
                long extra=Math.Max(0,both.Value.Expense-first.Value.Expense);
                long charge=n*seller.Shelf.Price;
                long saved=Math.Min(n*b.Base(other)+alone.Value.Expense,
                    n*l.Margin/Math.Max(1,part.Quantity));
                if (both.Value.Ticks>=first.Value.Ticks+alone.Value.Ticks || extra>=alone.Value.Expense ||
                    expense+extra+charge+order.Reserve>b.Cash || saved<=charge+extra) continue;
                stops.Add(new([new(0,other,true,n,Optional:true,Purchase:new(Shop:seller.Shelf.Shop,
                    Ceiling:seller.Shelf.Price,Reserve:order.Reserve))]));
                unload.Add(new(dest.Id.Value,other,false,Optional:true));
                expense+=extra+charge;
                value+=saved;
                repeat=false;
                break;
            }
        }
        stops.Add(new([..unload]));
        var plan=new Itinerary("Закупка "+item,[..stops],repeat,ReturnHome:true);
        string key=$"dispatch:{job.VehicleId}:{id}:{item}";
        if(b.Memory.Avoid(key,b.Tick))return false;
        options.Add(l,"DispatchPurchase",stops.Count>2?"Backhaul":"Pickup",item,missing,have,value,expense,1,0,
            [new(ActionKind.SetItinerary,VehicleId:job.VehicleId,Route:plan)],key);
        return true;
    }

    internal static bool Paid(Business b,Options options,Line l,ControllerInventory source,ControllerInventory dest,
        string item,long q,long personalTicks,long value)
    {
        if(!b.Settings.LogisticsEnabled || b.O.Fleet is not {} fleet)return false;
        var routes=b.O.Retail!.Routes;
        if(routes.Any(r=>(b.Stable || !r.Paused) && r.State!="Completed" &&
            r.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Load && a.Inventory==source.Id.Value && a.Item==item))))return true;
        if(b.Portfolio?.Dispatch==true)
            return Carrier(b,options,l,source,dest,item,q,personalTicks,value);
        foreach(var job in b.O.OwnLogistics.Where(x=>x.EnterpriseId==l.Plant.Id && x.VehicleId>0 &&
            x.Trip==null && x.Queue.Length==0 && !routes.Any(r=>r.Vehicle==x.VehicleId && (b.Stable || !r.Paused) && r.State!="Completed")))
        {
            if(b.Store(job.CargoInventory).OccupiedVolume!=0 ||
               fleet.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==job.VehicleId && v.Vehicle.Driver==0) is not {} truck ||
               b.O.EmploymentGroups.FirstOrDefault(g=>g.Id==job.GroupId) is not {} crew ||
               q*b.Volume(item)>truck.Model.CapacityVolume ||
               Freight.Quote(b,truck.Position,source.Position,truck.Model,job.VehicleId,source.Position) is not {} first ||
               Freight.Quote(b,source.Position,dest.Position,truck.Model,job.VehicleId,source.Position) is not {} last)continue;
            long handling=2*Ceil(q*b.Volume(item),fleet.LoadingRate(truck.Model,truck.Vehicle.HandlingLevel));
            long expense=Economics.TransportPay(b,crew.WageMinor,1,first.Ticks+last.Ticks+handling)+
                first.RoadMinor+first.WearMinor+last.RoadMinor+last.WearMinor;
            if(expense>=Math.Min(value,b.HaulTime(personalTicks)) || expense+b.Reserve>b.Cash)continue;
            string key=$"paid:{job.VehicleId}:{source.Id.Value}:{item}";
            if(b.Memory.Avoid(key,b.Tick))continue;
            var plan=new Itinerary("Выдача "+item,[new([new(source.Id.Value,item,true,q)]),
                new([new(dest.Id.Value,item,false)])],false,ReturnHome:true);
            options.Add(l,"DispatchPaid","Unclaimed",item,q,0,value,expense,1,0,
                [new(ActionKind.SetItinerary,VehicleId:job.VehicleId,Route:plan)],key);
            return true;
        }
        return false;
    }

    // Вывоз уже оплаченной партии. Денег за товар в расходах рейса нет.
    private static bool Carrier(Business b,Options options,Line line,ControllerInventory source,
        ControllerInventory dest,string item,long q,long personalTicks,long value)
    {
        if(source.Position==dest.Position || dest.Id==line.Output.Id || dest.Id==line.Input.Id &&
            !line.Recipe.Uses(item) || q>b.Room(dest,item) || q>Free(source,item)) return false;
        long volume=q*b.Volume(item);
        long owner=b.HaulTime(personalTicks);
        long best=Math.Min(value,owner);
        long selected=0,duration=0;
        var o=b.O;
        foreach(var job in o.OwnLogistics.Where(j=>j.VehicleId>0 && j.Trip==null && j.Queue.IsEmpty)
                    .OrderBy(j=>j.VehicleId).Take(b.Depth))
        {
            long id=job.VehicleId;
            if(o.Retail!.Routes.Any(r=>r.Vehicle==id) || b.Store(job.CargoInventory).OccupiedVolume!=0 ||
               o.Fleet!.Vehicles.FirstOrDefault(x=>x.Vehicle.Id==id && x.Vehicle.Driver==0 &&
                   x.Vehicle.Installation==null && x.State!="ServiceReserved") is not {} truck ||
               truck.Model.CapacityVolume<volume || b.Memory.Avoid($"paid:{id}:{source.Id.Value}:{item}",b.Tick) ||
               o.EmploymentGroups.FirstOrDefault(g=>g.Id==job.GroupId) is not {} crew ||
               crew.WageMinor<=0 || crew.Headcount==0 && o.Unemployed==0) continue;
            var home=b.Lines.FirstOrDefault(x=>x.Plant.Id==job.EnterpriseId)?.Output;
            if(home==null) continue;
            var tour=Circuit.Price(b,truck,crew.WageMinor,volume,crew.Headcount==0?b.Settings.DecisionIntervalTicks:0,
                truck.Position,source.Position,dest.Position,home.Position);
            if(tour==null || tour.Value.Expense+b.Reserve>b.Cash) continue;
            long loss=Math.Max(0,tour.Value.Ticks-personalTicks)*Math.Max(0,line.Margin)/Cycle(line);
            if(tour.Value.Expense+loss>=best) continue;
            best=tour.Value.Expense+loss;
            duration=tour.Value.Ticks;
            selected=id;
        }
        b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"PaidPickup",selected>0?"candidate":"declined",
            selected>0?"Driver":"Personal",line.Id,item,new { Source=source.Id.Value,Destination=dest.Id.Value,
                Vehicle=selected,Volume=volume,Units=q,OwnerTicks=personalTicks,OwnerMinor=owner,
                CycleTicks=duration,ExpenseWithDelay=selected>0?(long?)best:null,Value=value },true));
        if(selected==0) return false;
        var plan=new Itinerary("Выдача "+item,[new([new(source.Id.Value,item,true,q)]),
            new([new(dest.Id.Value,item,false)])],false,ReturnHome:true);
        options.Add(line,"DispatchPaid","Unclaimed",item,q,0,value,best,1,0,
            [new(ActionKind.SetItinerary,VehicleId:selected,Route:plan)],$"paid:{selected}:{source.Id.Value}:{item}");
        return true;
    }

    internal static void Retire(Business b,Options options)
    {
        foreach(var run in b.O.Retail!.Routes.Where(r=>!r.Finishing && r.Plan.Repeat))
        {
            var p=run.Plan.Stops.SelectMany(s=>s.Actions).FirstOrDefault(a=>a.Purchase!=null);
            if(p==null)continue;
            bool failed=run.State is "ContractExpired" or "IncompatibleRecipe" or "PriceChanged" or "ReviewRoute";
            bool stalled=run.State is "ProductionPaused" or "NoStock" or "AwaitingLot" or "NoMoney" or "NoDriver" &&
                b.Memory.RouteStalled(run.Vehicle,b.Tick,2*b.CrisisTicks);
            if(failed || stalled)
                options.Add(null,"FinishPurchase",run.State,p.Item,0,0,b.Base(p.Item),0,1,0,
                    [new(ActionKind.FinishItinerary,VehicleId:run.Vehicle)]);
        }
    }
}

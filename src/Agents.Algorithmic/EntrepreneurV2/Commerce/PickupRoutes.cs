using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

internal static class PickupRoutes
{
    internal static bool Purchase(Business b,Options options,Line l,ControllerInventory dest,string item,
        long missing,long have,long id,long price,long quantity,Cell at,bool wholesale,long value)
    {
        if(!b.Settings.LogisticsEnabled || b.O.Retail is not {} market || b.O.Fleet is not {} fleet)return false;
        var job=b.O.OwnLogistics.FirstOrDefault(x=>x.EnterpriseId==l.Plant.Id && x.VehicleId>0 &&
            x.Trip==null && x.Queue.Length==0 && !market.Routes.Any(r=>r.Vehicle==x.VehicleId && !r.Paused && r.State!="Completed"));
        if(job==null || b.Store(job.CargoInventory).OccupiedVolume!=0 ||
            fleet.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==job.VehicleId && v.Vehicle.Driver==0) is not {} truck ||
            b.O.EmploymentGroups.FirstOrDefault(g=>g.Id==job.GroupId) is not {} crew)return false;
        long capacity=truck.Model.CapacityVolume;
        if(quantity*b.Volume(item)>capacity)return false;
        long speed=fleet.LoadingRate(truck.Model,truck.Vehicle.HandlingLevel);
        long wage=Ceil(Math.Max(1,crew.WageMinor)*(b.O.Economics?.Workshops?.WagePercent??100),100);
        long handling=2*Ceil(quantity*b.Volume(item),speed);
        long Cost(Cell from,Cell to)
        {
            if(from==to)return 0;
            var leg=Freight.Quote(b,from,to,truck.Model,job.VehicleId,at);
            return leg==null?long.MaxValue/8:leg.Ticks*wage+leg.RoadMinor+leg.WearMinor;
        }
        long approach=Cost(truck.Position,at);
        long returning=Cost(at,dest.Position);
        long expense=quantity*price+approach+returning+handling*wage;
        long own=LocalTrade.TimeCost(b.Travel(b.O.Participant.Position,at)+b.Travel(at,dest.Position)+2*Handling(b,quantity*b.Volume(item)));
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
                if(first+onward<separate && q*(shelf.Shelf.Price-LocalTrade.Cost(b,l))>extra && expense+extra+b.Reserve<=b.Cash)
                {
                    stops.Add(new([new(l.Output.Id.Value,l.Product,true,q,Optional:true)]));
                    stops.Add(new([new(shop.InputId.Value,l.Product,false,Optional:true)]));
                    expense+=extra;
                    value+=q*(shelf.Shelf.Price-LocalTrade.Cost(b,l));
                }
            }
        }
        long target=Math.Min(have+missing,Free(dest,item)+b.Room(dest,item));
        bool repeat=b.Stage>=3 && target>1 && (l.Workshop.CompletedBatches>0 || l.Service?.Inventory==dest.Id.Value);
        StockTarget? policy=repeat?new(target,Math.Min(target-1,Math.Max(1,target/3))):null;
        var order=new PurchaseInstruction(wholesale?id:0,wholesale?0:id,price,policy,b.Reserve);
        stops.Add(new([new(0,item,true,quantity,Purchase:order)]));
        stops.Add(new([new(dest.Id.Value,item,false)]));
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
        if(routes.Any(r=>!r.Paused && r.State!="Completed" &&
            r.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Load && a.Inventory==source.Id.Value && a.Item==item))))return true;
        foreach(var job in b.O.OwnLogistics.Where(x=>x.EnterpriseId==l.Plant.Id && x.VehicleId>0 &&
            x.Trip==null && x.Queue.Length==0 && !routes.Any(r=>r.Vehicle==x.VehicleId && !r.Paused && r.State!="Completed")))
        {
            if(b.Store(job.CargoInventory).OccupiedVolume!=0 ||
               fleet.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==job.VehicleId && v.Vehicle.Driver==0) is not {} truck ||
               b.O.EmploymentGroups.FirstOrDefault(g=>g.Id==job.GroupId) is not {} crew ||
               q*b.Volume(item)>truck.Model.CapacityVolume ||
               Freight.Quote(b,truck.Position,source.Position,truck.Model,job.VehicleId,source.Position) is not {} first ||
               Freight.Quote(b,source.Position,dest.Position,truck.Model,job.VehicleId,source.Position) is not {} last)continue;
            long handling=2*Ceil(q*b.Volume(item),fleet.LoadingRate(truck.Model,truck.Vehicle.HandlingLevel));
            long expense=Economics.Payroll(b,crew.WageMinor,1,first.Ticks+last.Ticks+handling)+
                first.RoadMinor+first.WearMinor+last.RoadMinor+last.WearMinor;
            if(expense>=Math.Min(value,LocalTrade.TimeCost(personalTicks)) || expense+b.Reserve>b.Cash)continue;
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

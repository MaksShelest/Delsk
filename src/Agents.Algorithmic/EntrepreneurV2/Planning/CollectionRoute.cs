using Simulation.Core;
using static Agents.Algorithmic.Flow;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

internal sealed record CircuitTest(long Vehicle,long First,long Second,long Quantity,long Capacity,
    long DirectTicks,long CombinedTicks,long DirectMinor,long CombinedMinor,long Deficit,long UrgencyLossMinor);

internal static class CollectionRoute
{
    // Для повторяемого выезда проверяем, окупится ли спасение одной партии.
    // Длинная очередь не является прибылью. При малом запасе допускаем только
    // ограниченное ожидание, даже если порог загрузки недостижим.
    internal static DispatchPolicy CollectionPolicy(long cycle,long travel,long expense,long margin,
        long stock,long batch,long remaining,int batches)
    {
        long cover=remaining+stock/Math.Max(1,batch)*cycle;
        long wait=Math.Max(cycle,Math.Min(cover,travel));
        return new(50,(int)Math.Clamp(wait,1,10000),batches,margin>expense);
    }

    internal static bool Supports(Business b,Line l) =>
        b.Portfolio is {Stage:"E" or "F" or "G"} &&
        l.Recipe.Ingredients.Any(i=>b.O.Equipment.Count(m=>m.ResourceItem==i.ItemId && m.Deployed==true &&
            m.Mode==EquipmentMode.Automatic)>1);

    internal static bool Try(Business b,Options options,Line l,LogisticsView system,RouteRun? route,
        VehicleView truck,long value)
    {
        if(b.Portfolio is not {Stage:"D" or "E" or "F" or "G"} p || system.Trip!=null || system.Queue.Length>0 ||
            route is {Started:>0} or {Finishing:true} || truck.Vehicle.Driver!=0 ||
            b.O.Retail!.Routes.Any(r=>r.Vehicle!=system.VehicleId && r.Plan.Repeat &&
                r.Plan.Stops.Any(s=>s.Actions.Any(a=>!a.Load && a.Inventory==l.Input.Id.Value))))return false;
        var o=b.O;
        bool pair=p.Stage!="D";
        bool maintaining=route is {Paused:false,Plan.Repeat:true} &&
            route.Plan.Stops.SelectMany(s=>s.Actions).Any(x=>!x.Load && x.Inventory==l.Input.Id.Value);
        if(maintaining && route!.Plan.Stops.Length>=3 && !b.Memory.RouteStalled(system.VehicleId,b.Tick,3*b.CrisisTicks))return true;
        if(route is {Paused:false,State:not "Completed"} && !maintaining)return false;
        foreach(var part in l.Recipe.Ingredients.OrderBy(i=>Free(l.Input,i.ItemId)/i.Quantity))
        {
            string item=part.ItemId;
            var constraint=p.Limits.FirstOrDefault(x=>x.Plant==l.Id && x.Item==item);
            bool haul=constraint?.Reason is "MineFull" or "MissingRoute" or "SlowRoute" or "HaulCapacity";
            long unit=b.Volume(item);
            long capacity=Math.Min(truck.Model.CapacityVolume/unit,b.Room(l.Input,item));
            if(capacity<1)continue;
            var machines=o.Equipment.Where(m=>m.Mode==EquipmentMode.Automatic && m.Deployed==true && m.ResourceItem==item &&
                !o.Retail!.Routes.Any(r=>r.Vehicle!=system.VehicleId && r.Plan.Repeat && r.Plan.Stops.Any(s=>
                    s.Actions.Any(a=>a.Load && a.Inventory==m.StorageId.Value))) &&
                (Free(b.Store(m.StorageId),item)>0 || m.ReasonCode!="ResourceDepleted"))
                .OrderByDescending(m=>Free(b.Store(m.StorageId),item)).ThenBy(m=>m.Id.Value).Take(4).ToArray();
            if(machines.Length==0 || !haul && (!pair || machines.Length<2)) continue;
            if(maintaining && (!pair || machines.Length<2)) continue;
            long stock=Free(l.Input,item);
            long deadline=Remaining(l)+stock/part.Quantity*Cycle(l);
            if(b.Stable && (route is {Paused:true} || truck.Vehicle.Installation!=null ||
                truck.State=="ServiceReserved" || o.EmploymentGroups.FirstOrDefault(g=>g.Id==system.GroupId)
                    is not {WageMinor:>0} crew || crew.Headcount==0 && o.Unemployed==0)) continue;
            var home=l.Input.Position;
            long wage=o.EmploymentGroups.FirstOrDefault(g=>g.Id==system.GroupId)?.WageMinor??o.LogisticsRules.WageMinor;
            long Available(EquipmentView m,long delay)
            {
                var store=b.Store(m.StorageId);
                var level=o.EquipmentTypes.First(t=>t.Id==m.TypeId).Levels.First(x=>x.Level==m.Level).ForResource(item);
                var site=o.Resources.FirstOrDefault(r=>r.Position==m.Position && r.ItemId==item);
                long expected=site==null || m.Mode!=EquipmentMode.Automatic ? 0 :
                    Resources.Yield(site,b.Tick,0,delay,level.CycleQuantity,level.CycleTicks);
                return Free(store,item)+Math.Min(b.Room(store,item),expected);
            }
            long threshold=Math.Max(part.Quantity,Math.Min(capacity,Math.Max(constraint?.Target??0,part.Quantity*4)));
            bool shared=p.Stage=="G" && machines.Length>=2;
            if(b.Stable && !shared)
                threshold=Math.Max(threshold,Math.Min(capacity,Ceil(truck.Model.CapacityVolume,2*unit)));
            if(shared && constraint is {Target:>0})
                threshold=Math.Min(stock+capacity,constraint.Target);
            if (b.ForecastOrders && b.Batches.TryGetValue(l.Workshop.Id,out var planned))
                threshold=Math.Max(threshold,Math.Min(stock+capacity,planned*part.Quantity));
            int batches=(int)Math.Clamp(Ceil(threshold,part.Quantity),1,b.ForecastOrders?int.MaxValue:100);
            // Ограничение получателя действует на весь груз. Если спрос
            // исчерпан, экономия рейса с полным кузовом недостижима.
            long useful=shared ? Math.Min(capacity,
                Math.Max(0,Math.Min(constraint?.Target??0,batches*part.Quantity)-stock)) : capacity;
            long margin=l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
            CircuitTest? best=null;
            long savings=0;
            if(pair && useful>1 && machines.Length>=2)
            foreach(var x in machines)
            foreach(var y in machines)
            {
                if(x.Position==y.Position)continue;
                var source=Freight.Quote(b,home,x.Position,truck.Model,system.VehicleId);
                var leg=Freight.Quote(b,x.Position,y.Position,truck.Model,system.VehicleId);
                if(source==null || leg==null) continue;
                long first=Math.Min(useful/2,Available(x,source.Ticks));
                long second=Math.Min(useful-first,Available(y,source.Ticks+leg.Ticks));
                if(first==0 || second==0)continue;
                var left=Circuit.Price(b,truck,wage,first*unit,0,home,x.Position,home);
                var right=Circuit.Price(b,truck,wage,second*unit,0,home,y.Position,home);
                var both=Circuit.Price(b,truck,wage,(first+second)*unit,0,home,x.Position,y.Position,home);
                if(left==null || right==null || both==null)continue;
                long extra=Math.Max(0,both.Value.Ticks-Math.Max(deadline,left.Value.Ticks));
                long loss=stock<part.Quantity && !l.InProcess ?
                    extra*Math.Max(0,l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)))/Cycle(l) : 0;
                long separate=left.Value.Expense+right.Value.Expense;
                long time=left.Value.Ticks+right.Value.Ticks;
                long saving=separate-both.Value.Expense-loss;
                if(saving<=savings || both.Value.Ticks>=time)continue;
                best=new(system.VehicleId,x.StorageId.Value,y.StorageId.Value,first+second,capacity,time,
                    both.Value.Ticks,separate,both.Value.Expense,Math.Max(0,part.Quantity-stock),loss);
                savings=saving;
            }
            if(best!=null)
            {
                var policy=b.Stable ? CollectionPolicy(Cycle(l),best.CombinedTicks,best.CombinedMinor,
                    margin,stock,part.Quantity,Remaining(l),batches) : new DispatchPolicy(50,(int)Math.Clamp(Math.Min(Cycle(l),best.CombinedTicks),1,180),batches,true);
                var tour=new Itinerary("Сбор "+item,[
                    new([new(best.First,item,true,shared && useful<capacity ? useful/2 : 0,Optional:true)]),
                    new([new(best.Second,item,true,Optional:true)]),
                    new([new(l.Input.Id.Value,item,false)])],true,LoadSplit.Equal,policy);
                p.Report?.Invoke(new(b.Tick,b.Actor,"Collection","candidate","CombinedSaving",l.Id,item,best,true));
                options.Add(l,"TruckRoute","CombinedSaving",item,threshold,stock,Math.Max(value,savings)+best.DirectMinor,
                    best.CombinedMinor,1,0,[new(ActionKind.SetItinerary,VehicleId:system.VehicleId,Route:tour)],
                    $"collect:{system.VehicleId}:{best.First}:{best.Second}");
                return true;
            }
            if(!haul || maintaining) continue;
            var source0=machines[0];
            long count=Math.Min(threshold,Free(b.Store(source0.StorageId),item));
            if(count<=0 || Circuit.Price(b,truck,wage,count*unit,0,home,source0.Position,home) is not {} trip)continue;
            long walks=Ceil(unit*count,b.Bag.Capacity)*2*b.Travel(home,source0.Position);
            long manual=b.Stable ? b.HaulTime(walks+2*Handling(b,unit*count)) : LocalTrade.TimeCost(walks);
            long gain=Math.Min(manual,Math.Max(0,l.Margin)*Ceil(count,part.Quantity));
            if(gain<=trip.Expense)continue;
            var order=new Itinerary("Вывоз "+item,[new([new(source0.StorageId.Value,item,true)]),
                new([new(l.Input.Id.Value,item,false)])],true,LoadSplit.Demand,
                b.Stable ? CollectionPolicy(Cycle(l),trip.Ticks,trip.Expense,margin,stock,part.Quantity,
                    Remaining(l),batches) : new(50,60,batches,true));
            options.Add(l,"TruckRoute","ReleaseSource",item,threshold,stock,gain,trip.Expense,1,0,
                [new(ActionKind.SetItinerary,VehicleId:system.VehicleId,Route:order)],"evacuate:"+system.VehicleId);
            return true;
        }
        return false;
    }
}

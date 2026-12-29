using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

internal sealed record FreightLeg(long Ticks,long Cells,long RoadMinor,long WearMinor);

internal static class Freight
{
    // Время включает повороты. Плата относится к участкам покрытия, износ
    // к пройденному пути (800 единиц на клетку), ожидание оплачивается отдельно.
    internal static long Wear(long cells,IndustrialRules rules,long partsMinor) =>
        Ceil(cells*rules.VehicleUse*partsMinor,100L*rules.TruckDistance);

    internal static FreightLeg? Quote(Business b,Cell from,Cell to,VehicleModel model,long vehicle=0,Cell? pickup=null,bool purchaseLeg=false)
    {
        if (b.Legs==null) return Estimate(b,from,to,model,vehicle,pickup,purchaseLeg);
        var key=(from,to,vehicle,model.Id,pickup,purchaseLeg);
        if (b.Legs.TryGetValue(key,out var leg)) return leg;
        var result=Estimate(b,from,to,model,vehicle,pickup,purchaseLeg);
        if (b.Legs.Count<48) b.Legs[key]=result;
        return result;
    }

    private static FreightLeg? Estimate(Business b,Cell from,Cell to,VehicleModel model,long vehicle,Cell? pickup,bool purchaseLeg)
    {
        var o=b.O;
        if (MovementTiming.QuoteVehicle(o,from,to,model,vehicle,pickup,purchaseLeg) is not {} quote) return null;
        var (path,ticks)=quote;
        long distance=Math.Max(0,path.Length-1);
        long fees=0;
        if (o.PersonalAccount?.Rules is {} prices && o.Roads is {} roads)
        {
            var cells=roads.Cells.ToDictionary(c=>c.Cell,c=>c.Contributions.Length);
            for (int i=1;i<path.Length;i++)
                fees+=cells.GetValueOrDefault(path[i-1])+cells.GetValueOrDefault(path[i]);
            fees=Ceil(fees*prices.LightIncrementMinor*prices.ClassFactors.GetValueOrDefault(model.Id,10000),20000);
        }
        long wear=o.Economics?.Industry is {} rules ? Wear(distance,rules,b.Base("lubricant")+b.Base("spare")) : 0;
        return new(ticks,distance,fees,wear);
    }

    internal static bool Timely(RouteRun route,long eta,long deadline,long lead,bool stalled) =>
        !stalled && !route.Paused && route.State is not ("NoDriver" or "NoMoney" or "NoPath" or "NoSafeVehiclePath"
            or "NoDestinationSpace" or "NotAvailable" or "RetryPath") &&
        eta>=0 && eta<=Math.Max(deadline,lead);

    // Учитываем только загруженную часть до ближайшей разгрузки. При опоздании
    // допускаем страховой поход владельца. Заказ и наличие плана не равны грузу.
    internal static long Expected(Business b,Line l,string item,long deadline,long lead)
    {
        var o=b.O;
        long total=0;
        foreach (var system in o.OwnLogistics)
        {
            if (system.Trip is {Freight:{} transfer} t && t.ItemId==item && transfer.Destination==l.Input.Id &&
                t.ArrivalTick>=b.Tick && t.ArrivalTick-b.Tick<=Math.Max(deadline,lead))
                total+=Math.Max(0,t.Quantity-transfer.Received-transfer.Cancelled);
            var route=o.Retail?.Routes.FirstOrDefault(r=>r.Vehicle==system.VehicleId);
            if (route==null || o.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==route.Vehicle) is not {} truck) continue;
            var cargo=b.Store(system.CargoInventory);
            long count=Free(cargo,item);
            if (count==0) continue;
            var unload=route.Plan.Stops.Skip(route.Stop).SelectMany(s=>s.Actions).FirstOrDefault(a=>!a.Load && a.Item==item);
            if (unload==null || unload.Inventory!=l.Input.Id.Value) continue;
            if (unload.Units>0) count=Math.Min(count,unload.Units);
            long eta=MovementTiming.TryFreightTicks(o,cargo.Position,l.Input.Position,truck.Model,route.Vehicle)??long.MaxValue/2;
            eta+=Ceil(count*b.Volume(item),o.Fleet.LoadingRate(truck.Model,truck.Vehicle.HandlingLevel))+
                Math.Max(0,route.Retry-b.Tick)+(route.Queued>0?Math.Max(0,b.Tick-route.Queued):0);
            if (Timely(route,eta,deadline,lead,b.Memory.RouteStalled(route.Vehicle,b.Tick,Math.Max(2*lead,b.CrisisTicks))))
                total+=count;
        }
        return total;
    }

    internal static DispatchPolicy Dispatch(long stock,long batch,long remaining,long cycle,long loadedTicks,
        long capacity,long unit,int percent)
    {
        long slack=remaining+stock/Math.Max(1,batch)*cycle-loadedTicks;
        long fill=Ceil(capacity*percent,100*unit);
        // Пустой вход при почти завершённой партии требует немедленного выезда.
        // Когда есть время для накопления, ждём не дольше доступного запаса.
        bool urgent=slack<=0 && stock<batch;
        long wait=Math.Min(Math.Max(0,slack),Math.Max(cycle,loadedTicks));
        int batches=(int)Math.Clamp(Ceil(fill,batch)+Ceil(loadedTicks,cycle)+1,1,100);
        return new(percent,(int)Math.Min(10000,wait),batches,urgent);
    }

    internal static void Route(Business b,Options options,Line l,LogisticsView system,RouteRun? route,long value)
    {
        var o=b.O;
        if (o.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==system.VehicleId) is not {} vehicle ||
            b.Store(system.CargoInventory).OccupiedVolume!=0) return;
        if (b.Portfolio!=null && CollectionRoute.Try(b,options,l,system,route,vehicle,value))return;
        if (l.Plant.Delegation?.Policy.Fleet==true)return;
        bool stalled=route!=null && b.Memory.RouteStalled(system.VehicleId,b.Tick,3*b.CrisisTicks);
        // Срочность первого выезда не переносится на все будущие циклы.
        // Менять план можно только после разгрузки, на границе рейса.
        bool grouped=route is {Paused:false, Started:0, Cycles:>0, DeliveredVolume:>0, Plan.Dispatch.Urgent:true};
        if (route is {Paused:false} && !stalled && !grouped && route.State!="Completed") return;
        if (route is {Started:>0} && !stalled) return;
        var truck=vehicle.Model;
        int load=o.Economics?.EnterpriseSupply?.Continuous?.DispatchLoadPercent??50;
        var flows=(from line in b.Lines where line.Id==l.Id
                   from part in line.Recipe.Ingredients
                   from machine in o.Equipment where machine.Deployed==true &&
                       machine.Mode==EquipmentMode.Automatic && o.Resources.Any(x=>x.Position==machine.Position && x.ItemId==part.ItemId)
                   let stock=Free(line.Input,part.ItemId)
                   let source=Free(b.Store(machine.StorageId),part.ItemId)
                   where source>0 || machine.ReasonCode!="ResourceDepleted"
                   orderby Remaining(line)+stock/part.Quantity*Cycle(line),source descending,machine.Id.Value
                   select (line,part,machine,stock)).DistinctBy(x=>x.part.ItemId).Take(2).ToArray();
        if (flows.Length!=0)
        {
            var (line,part,machine,stock)=flows[0];
            long source=machine.StorageId.Value;
            if (!grouped && route is {Paused:false} && route.Plan.Repeat && route.Plan.Stops[0].Actions[0].Inventory==source &&
                route.State is not ("NoPath" or "NoSafeVehiclePath" or "NotAvailable")) return;
            long time=MovementTiming.TryFreightTicks(o,machine.Position,line.Input.Position,truck,system.VehicleId)??-1;
            if (time<0) { options.Exclude("TruckRoute","NoSafeVehiclePath",line); return; }
            long handling=Ceil(truck.CapacityVolume,o.Fleet.LoadingRate(truck,vehicle.Vehicle.HandlingLevel));
            var policy=Dispatch(stock,part.Quantity,Remaining(line),Cycle(line),time+handling,truck.CapacityVolume,b.Volume(part.ItemId),load);
            if (grouped)
                policy=policy with {Urgent=false,WaitTicks=(int)Math.Clamp(Math.Max(policy.WaitTicks,Math.Min(time,Cycle(line))),1,10000)};
            var stops=new List<FreightStop> {new([new(source,part.ItemId,true)])};
            var unload=new List<CargoAction> {new(line.Input.Id.Value,part.ItemId,false)};
            if (flows.Length>1 && flows[1].machine.Position!=machine.Position &&
                !o.Retail!.Routes.Any(r=>r.Vehicle!=system.VehicleId && r.Plan.Stops[0].Actions[0].Inventory==flows[1].machine.StorageId.Value))
            {
                var second=flows[1];
                stops.Add(new([new(second.machine.StorageId.Value,second.part.ItemId,true,Optional:true)]));
                unload.Add(new(line.Input.Id.Value,second.part.ItemId,false,Optional:true));
            }
            stops.Add(new([..unload]));
            var trip=new Itinerary("Снабжение "+line.Id,[..stops],true,LoadSplit.Demand,policy);
            options.Add(line,"TruckRoute",grouped?"GroupAfterDelivery":stalled?"StalledRoute":"RecurringSupply",part.ItemId,part.Quantity,stock,value,0,1,5,
                [new(ActionKind.SetItinerary,VehicleId:system.VehicleId,Route:trip)],"route:"+system.VehicleId+":"+source);
            return;
        }
        // Разовая доставка уже выкупленного товара, при наличии сбыта забираем продукцию обратно.
        var pickup=o.ProductionContent?.Pickup;
        var paid=pickup==null ? null : b.Store(pickup.Value).Stock.FirstOrDefault(x=>x.Quantity>x.Reserved && l.Recipe.Uses(x.ItemId));
        bool sell=l.Buyers>0 && Free(l.Output,l.Product)>0;
        long saleUnits=0;
        if(sell && b.Stage>=2)
        {
            // Локальный спрос не даёт разрешения везти этот товар в столицу.
            var terminal=o.ProductionContent!.Terminal;
            var bid=b.Orders(l.Product).FirstOrDefault(x=>x.Position==terminal && x.RemainingQuantity>x.RequestedQuantity);
            sell=false;
            if(bid!=null && Quote(b,l.Output.Position,terminal,truck,system.VehicleId) is {} there &&
               Quote(b,terminal,l.Output.Position,truck,system.VehicleId) is {} back)
            {
                long n=Math.Min(LocalTrade.Exportable(b,l,l.Product,Free(l.Output,l.Product)),truck.CapacityVolume/b.Volume(l.Product));
                saleUnits=Math.Min(n,bid.RemainingQuantity-bid.RequestedQuantity);
                long revenue=saleUnits*bid.UnitPriceMinor;
                long travel=there.Ticks+back.Ticks+2*Ceil(saleUnits*b.Volume(l.Product),o.Fleet.LoadingRate(truck,vehicle.Vehicle.HandlingLevel));
                long fee=there.RoadMinor+there.WearMinor+back.RoadMinor+back.WearMinor+
                    Economics.TransportPay(b,o.EmploymentGroups.First(x=>x.Id==system.GroupId).WageMinor,1,travel);
                sell=saleUnits>0 && revenue-Economics.Tax(b,revenue)>fee+saleUnits*LocalTrade.Cost(b,l) &&
                    b.Cash>=fee+b.Reserve && b.Tick+travel<(bid.CutoffTick??bid.ExpiresAtTick??long.MaxValue);
            }
        }
        if (!sell && paid==null || route is {Paused:false} && route.State!="Completed" && !stalled) return;
        var path=new List<FreightStop>();
        var at=new List<CargoAction>();
        if (paid!=null)
        {
            path.Add(new([new(pickup!.Value.Value,paid.ItemId,true)]));
            at.Add(new(l.Input.Id.Value,paid.ItemId,false));
        }
        if (sell) at.Add(new(l.Output.Id.Value,l.Product,true,saleUnits,Optional:paid!=null));
        path.Add(new([..at]));
        if (sell) path.Add(new([new(0,l.Product,false,Optional:paid!=null)]));
        if (route is {Paused:false,Plan.Repeat:true} && paid==null) return;
        var plan=new Itinerary("Выдача и сбыт "+l.Id,[..path],false,ReturnHome:b.Stage>=2);
        options.Add(l,"TruckRoute",paid==null?"Distribution":"PaidPickup",paid?.ItemId??l.Product,1,0,value,0,1,10,
            [new(ActionKind.SetItinerary,VehicleId:system.VehicleId,Route:plan)]);
    }
}

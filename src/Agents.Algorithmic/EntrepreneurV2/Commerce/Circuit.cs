using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

// Одно решение сравнивает замкнутые рейсы от одной базы с теми же погрузками.
// Очередь оценивается по собственному опыту. Неизвестный путь не даёт экономии.
internal static class Circuit
{
    internal readonly record struct Journey(long Ticks,long Expense);
    internal static Journey? Price(Business b,VehicleView vehicle,long wage,long volume,long wait,params Cell[] stops)
    {
        long ticks=wait+2*Ceil(volume,b.O.Fleet!.LoadingRate(vehicle.Model,vehicle.Vehicle.HandlingLevel));
        long fees=0;
        for (int i=1;i<stops.Length;i++)
        {
            if (stops[i-1]==stops[i]) continue;
            var leg=Freight.Quote(b,stops[i-1],stops[i],vehicle.Model,vehicle.Vehicle.Id,purchaseLeg:true);
            if (leg==null) return null;
            ticks+=leg.Ticks;
            fees+=leg.RoadMinor+leg.WearMinor;
        }
        return new(ticks,fees+Economics.TransportPay(b,wage,1,ticks));
    }

    internal static void Review(Business b,Options options)
    {
        var o=b.O;
        if (!b.Settings.LogisticsEnabled || o.Retail is not {} market || o.Fleet is not {} fleet ||
            !b.Settings.TradeEnabled || o.ProductionContent is not {} port) return;
        var memory=b.Plan!;
        if (b.Tick<memory.CarrierReview) return;
        memory.CarrierReview=b.Tick+b.Settings.DecisionIntervalTicks;
        bool dispatch=b.Portfolio?.Dispatch==true;
        if(b.Cooperative || b.Stable) ReviewStopped(b,options);
        if(dispatch) Resume(b,options);
        foreach (var job in o.OwnLogistics.Where(x=>x.VehicleId>0 && x.Trip==null &&
            (x.Queue.Length==0 || (b.Cooperative || b.Development) && x.Enabled && x.Queue.All(j=>j.Delegated) &&
                !market.Routes.Any(r=>r.Vehicle==x.VehicleId) && b.Lines.Any(l=>l.Plant.Id==x.EnterpriseId &&
                    l.Plant.Delegation?.Policy is {Paused:false,Fleet:true} && Series.Pressure(b,l) &&
                    l.Recipe.Ingredients.All(i=>Free(l.Input,i.ItemId)>=i.Quantity)))).Take(b.Depth))
        {
            if (fleet.Vehicles.FirstOrDefault(x=>x.Vehicle.Id==job.VehicleId && x.Vehicle.Driver==0) is not {} truck ||
                b.Store(job.CargoInventory).OccupiedVolume!=0 ||
                o.EmploymentGroups.FirstOrDefault(x=>x.Id==job.GroupId) is not {} crew) continue;
            var run=market.Routes.FirstOrDefault(r=>r.Vehicle==job.VehicleId);
            if(dispatch && (run?.Paused==true || crew.WageMinor<=0 || crew.Headcount==0 && o.Unemployed==0 ||
                truck.Vehicle.Installation!=null || truck.State=="ServiceReserved")) continue;
            if (run is {Paused:false,State:not "Completed"})
            {
                if (run.Finishing || run.Started>0 || !run.Plan.Repeat || run.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Purchase!=null))) continue;
                if (run.Plan.Stops.Any(s=>s.Actions.Any(a=>!a.Load && a.Inventory>0 &&
                    o.Buildings.Any(x=>x.InputId.Value==a.Inventory && x.Kind==BuildingKind.Shop))) &&
                    (b.Memory.RouteStalled(run.Vehicle,b.Tick,2*b.CrisisTicks) || b.Cash<Investment.WorkingCapital(b)))
                {
                    options.Add(null,"FinishDistribution","Replan","",1,0,b.Settings.BaseWageMinor,0,1,0,
                        [new(ActionKind.FinishItinerary,VehicleId:job.VehicleId)]);
                    continue;
                }
                if (run.Plan.Stops.Length>2 || run.Cycles==0) continue;
            }
            foreach (var line in b.Lines.Where(l=>l.Plant.Id==job.EnterpriseId && !b.Preparing(l)))
            {
                string product=line.Product;
                long amount=LocalTrade.Surplus(b,line.Output,product,Free(line.Output,product));
                long capacity=truck.Model.CapacityVolume;
                amount=Math.Min(amount,capacity/b.Volume(product));
                if (amount<=0 || b.O.ProvincialProgram is {Status:"Open",NextStep:"sell"}) continue;
                var home=line.Output.Position;
                var shelf=market.Offers.FirstOrDefault(x=>x.Seller==b.Actor && x.Shelf.Open && x.Shelf.Item==product);
                var shop=o.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop && x.Id.Value==shelf?.Shelf.Shop);
                var order=b.Orders(product).FirstOrDefault();
                long cutoff=order?.CutoffTick??order?.ExpiresAtTick??long.MaxValue;
                long local=shelf==null?0:Math.Max(ShopPolicy.Demand(b,product).Qty,b.Outlook(product).Volume(b.Tick))-shelf.Units;
                bool retail=shop!=null && shelf!=null && local>0 && b.Room(b.Store(shop.InputId),product)>0 &&
                    (shelf.Shelf.Price>=LocalTrade.Cost(b,line) && (shelf.Shelf.Price>=order?.UnitPriceMinor || order==null));
                if (!retail && order==null) continue;
                long q=retail?Math.Min(amount,Math.Min(local,b.Room(b.Store(shop!.InputId),product))):
                    Math.Min(amount,order!.RemainingQuantity-order.RequestedQuantity);
                if (q<=0) continue;
                Cell drop=retail?shop!.Position:port.Terminal;
                long price=retail?shelf!.Shelf.Price:order!.UnitPriceMinor;
                long volume=q*b.Volume(product);
                long wait=run is {Place:>0}?run.Place*b.Settings.DecisionIntervalTicks:0;
                long wage=Math.Max(crew.WageMinor,1);
                var sale=Price(b,truck,wage,volume,wait,truck.Position,home,drop,home);
                if (sale==null) continue;
                if (!retail && b.Tick+sale.Value.Ticks>=cutoff &&
                    (!dispatch || Price(b,truck,wage,volume,wait,truck.Position,home,drop) is not {} outward ||
                     b.Tick+outward.Ticks>=cutoff)) continue;
                long net=price*q-Economics.Tax(b,price*q)-LocalTrade.Cost(b,line)*q;
                if (sale.Value.Expense>=net || sale.Value.Expense+b.Reserve+line.BatchCost>b.Cash) continue;
                bool recurring=retail && line.Paid>0 && shop!.Level>=2;
                if (recurring && shelf!.Shelf.Target==null)
                {
                    long target=Math.Min(b.Store(shop!.InputId).Capacity/b.Volume(product),Math.Max(q,local));
                    options.Add(line,"ShelfTarget","PaidTurnover",product,target,shelf.Units,net,sale.Value.Expense,1,0,
                        [new(ActionKind.SetShelf,Building:shop.Id,ItemId:product,Enabled:true,UnitPriceMinor:price,
                            StockTarget:new(target,Math.Min(target-1,Ceil(sale.Value.Ticks,Cycle(line))*line.Recipe.OutputQuantity)))]);
                    continue;
                }
                List<FreightStop> stops=[new([new(line.Output.Id.Value,product,true,q)]),
                    new([new(retail?shop!.InputId.Value:0,product,false)])];
                long gain=net,expense=sale.Value.Expense;
                bool paired=false;
                foreach (var part in line.Recipe.Ingredients.OrderBy(i=>Free(line.Input,i.ItemId)/i.Quantity))
                {
                    string item=part.ItemId;
                    long stock=Free(line.Input,item);
                    long deadline=Remaining(line)+stock/part.Quantity*Cycle(line);
                    var source=o.Inventories.Where(i=>(dispatch || i.Position!=drop) && i.Position!=home && Free(i,item)>0 &&
                        (o.Equipment.Any(m=>m.StorageId==i.Id && m.Deployed==true) || i.Id==port.Pickup ||
                         market.Waiting.Any(w=>w.Inventory==i.Id.Value && w.Item==item)))
                        .OrderByDescending(i=>Free(i,item)).FirstOrDefault();
                    if (source==null) continue;
                    long load=Math.Min(Free(source,item),Math.Min(capacity/b.Volume(item),b.Room(line.Input,item)));
                    long planned=b.Batches.GetValueOrDefault(line.Workshop.Id)*part.Quantity;
                    long needed=Math.Min(Math.Max(planned,part.Quantity)-stock,load);
                    if (needed<=0) continue;
                    long cargo=needed*b.Volume(item);
                    var error=b.Memory.Supplies.Find(x=>x.Item==item && x.Plant==line.Id);
                    long queue=error is {Trips:>0}?Ceil(error.AbsoluteError,error.Trips):0;
                    var alone=Price(b,truck,wage,cargo,queue,home,source.Position,home);
                    var both=Price(b,truck,wage,volume,queue+wait+2*Ceil(cargo,fleet.LoadingRate(truck.Model,truck.Vehicle.HandlingLevel)),
                        truck.Position,home,drop,source.Position,home);
                    if (alone==null || both==null) continue;
                    memory.Note("ComparedTour");
                    long delay=Math.Max(0,both.Value.Ticks-Math.Max(deadline,alone.Value.Ticks));
                    long loss=delay*Math.Max(0,line.Margin-line.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)))/Cycle(line);
                    if (both.Value.Expense+loss>=sale.Value.Expense+alone.Value.Expense ||
                        both.Value.Ticks>=sale.Value.Ticks+alone.Value.Ticks || both.Value.Expense+b.Reserve+line.BatchCost>b.Cash) continue;
                    gain+=Math.Min(needed*b.Base(item),alone.Value.Expense)-loss;
                    expense=both.Value.Expense;
                    var loadAction=new CargoAction(source.Id.Value,item,true,needed,Optional:true);
                    if(source.Position==drop)
                        stops[^1]=new([..stops[^1].Actions,loadAction]);
                    else stops.Add(new([loadAction]));
                    stops.Add(new([new(line.Input.Id.Value,item,false,Optional:true)]));
                    paired=true;
                    recurring&=o.Equipment.Any(m=>m.StorageId==source.Id);
                    break;
                }
                if (!paired && run is {State:not "Completed",Paused:false}) continue;
                long personal=2*b.Travel(home,drop)+2*Handling(b,volume);
                if(dispatch)
                {
                    long trips=Ceil(volume,b.Bag.Capacity);
                    personal+=2*(trips-1)*b.Travel(home,drop);
                    b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"Distribution","compared",
                        paired?"Backhaul":retail?"Shelf":"Terminal",line.Id,product,
                        new {Vehicle=job.VehicleId,Units=q,Volume=volume,OwnerTicks=personal,OwnerMinor=b.HaulTime(personal),
                             Direct=sale.Value,Expense=expense,Gain=gain,Price=price},true));
                }
                if (!paired && sale.Value.Expense>=b.HaulTime(personal) && !((b.Cooperative || b.Development) && Series.Pressure(b,line))) continue;
                if (gain<=expense) continue;
                var route=new Itinerary("Сбыт "+product,[..stops],recurring,LoadSplit.Demand,ReturnHome:true);
                options.Add(line,"DispatchDistribution",paired?"Backhaul":retail?"Shelf":"Terminal",product,q,amount,
                    gain,expense,1,0,[new(ActionKind.SetItinerary,VehicleId:job.VehicleId,Route:route)],
                    key:$"distribution:{job.VehicleId}:{product}");
            }
        }
    }

    // Последняя выгрузка, включая оплаченный обратный груз. Остальные остановки
    // не меняем. После смены рецепта Core защитит место для действующего комплекта.
    private static void FinishLoad(Business b,Options options,RouteRun run,ControllerInventory cargo)
    {
        if (!run.Paused || run.Homing || run.Stop!=run.Plan.Stops.Length-1 ||
            run.Plan.Stops[run.Stop].Actions[run.Operation] is not {Load:false, Inventory:>0} drop ||
            b.Lines.FirstOrDefault(l=>l.Input.Id.Value==drop.Inventory) is not {} line || b.Preparing(line)) return;
        long units=Free(cargo,drop.Item);
        if (units==0 || units*b.Volume(drop.Item)!=cargo.OccupiedVolume) return;
        var input=line.Input;
        long keep=b.Lines.Where(l=>l.Input.Id==input.Id).SelectMany(l=>l.Recipe.Ingredients)
            .Where(i=>i.ItemId!=drop.Item).GroupBy(i=>i.ItemId)
            .Sum(g=>Math.Max(0,g.Max(i=>i.Quantity)-Free(input,g.Key))*b.Volume(g.Key));
        if (input.Capacity-input.OccupiedVolume-input.ReservedCapacity < keep+cargo.OccupiedVolume) return;
        options.Add(line,"FinishDelivery","DestinationFree",drop.Item,units,units,
            units*b.Base(drop.Item),0,1,0,[new(ActionKind.FinishItinerary,VehicleId:run.Vehicle)]);
    }

    // У прямого рейса смена рецепта может на время закрыть приём сырья.
    // Завершаем доставку со старым адресом, не повторяя устаревший заказ.
    private static void ReviewStopped(Business b,Options options)
    {
        foreach(var run in b.O.Retail!.Routes)
        {
            if(run.State is not ("ReviewDestination" or "ReviewRoute" or "AwaitingStock") ||
                b.O.OwnLogistics.FirstOrDefault(x=>x.VehicleId==run.Vehicle) is not {} job) continue;
            var cargo=b.Store(job.CargoInventory);
            if(b.Stable && run.State=="ReviewDestination")
            {
                FinishLoad(b,options,run,cargo);
                continue;
            }
            if(run.Plan.Stops is not [{Actions:[var load]}, {Actions:[var drop]}] ||
                !load.Load || drop.Load || load.Item!=drop.Item || load.Purchase!=null || drop.Inventory==0) continue;
            long units=Free(cargo,load.Item);
            if(run.Paused && run.State=="ReviewDestination" && run.Stop==1 && units>0)
            {
                var line=b.Lines.FirstOrDefault(l=>l.Input.Id.Value==drop.Inventory && l.Recipe.Uses(drop.Item));
                if(line==null || b.Preparing(line)) continue;
                long keep=line.Recipe.Ingredients.Where(i=>i.ItemId!=drop.Item)
                    .Sum(i=>Math.Max(0,i.Quantity-Free(line.Input,i.ItemId))*b.Volume(i.ItemId));
                if(line.Input.Capacity-line.Input.OccupiedVolume-line.Input.ReservedCapacity <
                    keep+units*b.Volume(drop.Item)) continue;
                options.Add(line,"FinishDelivery","DestinationFree",drop.Item,units,units,
                    units*b.Base(drop.Item),0,1,0,[new(ActionKind.FinishItinerary,VehicleId:run.Vehicle)]);
            }
            // После длительной недоступности адреса Core уже остановил
            // пустую машину. Снимаем прежний план, освобождая её для нового.
            else if(EmptyReview(run,cargo.OccupiedVolume))
                options.Add(null,"FinishDelivery","ReviewRoute",load.Item,0,0,b.Settings.BaseWageMinor,0,1,0,
                    [new(ActionKind.FinishItinerary,VehicleId:run.Vehicle)]);
            else if(EmptyPickup(run,cargo.OccupiedVolume) && b.Memory.RouteStalled(run.Vehicle,b.Tick,2*b.CrisisTicks) &&
                b.O.Inventories.FirstOrDefault(i=>i.Id.Value==load.Inventory) is {} source && Free(source,load.Item)==0)
                options.Add(null,"FinishDelivery","PickupGone",load.Item,0,0,b.Settings.BaseWageMinor,0,1,0,
                    [new(ActionKind.FinishItinerary,VehicleId:run.Vehicle)]);
        }
    }

    internal static bool EmptyReview(RouteRun run,long volume) => volume==0 &&
        run is {State:"ReviewRoute",Paused:true,Finishing:false,Homing:false,Plan.Repeat:true};

    internal static bool EmptyPickup(RouteRun run,long volume) => volume==0 &&
        run is {State:"AwaitingStock",Paused:false,Started:0,Stop:0,Finishing:false,Homing:false,
                Plan:{Repeat:false,ReturnHome:true}};

    // После закрытия разового плана Core снимает флаги направлений.
    // Реактивация только по действующему поручению с конкретной работой.
    private static void Resume(Business b,Options options)
    {
        foreach(var j in b.O.OwnLogistics)
        {
            if(j.Trip!=null || j.Enabled && j.InboundEnabled ||
                b.O.Retail!.Routes.Any(r=>r.Vehicle==j.VehicleId) || b.Store(j.CargoInventory).OccupiedVolume>0) continue;
            var line=b.Lines.FirstOrDefault(l=>l.Plant.Id==j.EnterpriseId);
            if(line?.Plant.Delegation?.Policy is not {Paused:false} policy || b.Preparing(line)) continue;
            if(b.Development && !b.Portfolio!.OwnOrder(line.Id,line.Plant.Delegation.Command)) continue;
            if(b.Stable && j.VehicleId>0 && !policy.Fleet) continue;
            if(j.Queue.IsDefaultOrEmpty)
            {
                if(!b.Cooperative && !b.Stable || j.VehicleId>0 && !line.Plant.Delegation.Policy.Fleet ||
                    j.Enabled || j.InboundEnabled) continue;
                bool input=line.Recipe.Ingredients.Any(i=>Free(line.Input,i.ItemId)<i.Quantity);
                if(b.Stable) input &= policy.Supply;
                if(!input && Free(line.Output,line.Product)==0) continue;
                options.Add(line,"ResumeFreight",input?"Supply":"Output",line.Product,1,0,
                    Math.Max(1,b.Settings.BaseWageMinor),0,1,0,
                    [new(ActionKind.SetLogisticsEnabled,Logistics:j.Id,Enabled:true,
                         Direction:input?LogisticsDirection.Inbound:LogisticsDirection.Output)]);
                continue;
            }
            foreach(var work in j.Queue)
            {
                if(!work.Enabled || !work.Delegated) continue;
                bool input=work.InboundSource.Value!=0 || work.Source.Value!=0 && work.Destination==line.Input.Id;
                if(input?j.InboundEnabled:j.Enabled) continue;
                options.Add(line,"ResumeFreight",input?"Supply":"Output",line.Product,1,0,
                    Math.Max(1,b.Settings.BaseWageMinor),0,1,0,
                    [new(ActionKind.SetLogisticsEnabled,Logistics:j.Id,Enabled:true,
                         Direction:input?LogisticsDirection.Inbound:LogisticsDirection.Output)],$"resume:{j.Id.Value}:{input}");
                break;
            }
        }
    }

    // Машина для сбыта может окупиться и без собственной шахты.
    internal static Proposal? FleetProject(Business b,Line l,long funds,long horizon,long batches,long margin)
    {
        var o=b.O;
        if (o.Fleet is not {} f || !b.Settings.LogisticsEnabled || !f.OwnRequests.IsEmpty || !f.CatalogWaits.IsDefaultOrEmpty ||
            o.OwnLogistics.Any(x=>x.EnterpriseId==l.Plant.Id && (b.Living==null || x.VehicleId>0)) || o.Economics?.Industry?.Automation!=true ||
            f.Vehicles.Any(v=>v.Model.EquipmentTypeId==null && !v.Model.MaterialsOnly && v.Logistics.Value==0) ||
            o.ProductionContent is not {} port || l.Paid<l.Recipe.OutputQuantity*2) return null;
        var local=o.Retail!.Offers.FirstOrDefault(x=>x.Seller==b.Actor && x.Shelf.Item==l.Product && x.PaidVolume>0);
        var dest=local?.Position??port.Terminal;
        long volume=l.Recipe.OutputQuantity*b.Volume(l.Product);
        long hand=2*b.Travel(l.Output.Position,dest)+2*Handling(b,b.Bag.Capacity);
        long ownerTicks=Math.Min(horizon,hand*Ceil(batches*volume,b.Bag.Capacity));
        long useful=Math.Max(0,margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)));
        Proposal? best=null;
        foreach (var model in f.Models.Where(x=>x.EquipmentTypeId==null && !x.MaterialsOnly && x.PriceMinor<=funds)
            .OrderBy(x=>x.PriceMinor).Take(b.Depth))
        {
            var a=Freight.Quote(b,l.Output.Position,dest,model);
            var z=Freight.Quote(b,dest,l.Output.Position,model);
            if (a==null || z==null) continue;
            long fill=Math.Min(model.CapacityVolume,l.Output.Capacity);
            if (b.Balanced || b.Stable)
            {
                fill=Math.Min(fill,batches*volume)/b.Volume(l.Product)*b.Volume(l.Product);
                if (fill<=0) continue;
            }
            long time=a.Ticks+z.Ticks+2*Ceil(fill,f.LoadingRate(model,0));
            long trips=Ceil(batches*volume,fill);
            long cost=trips*(Economics.TransportPay(b,o.LogisticsRules.WageMinor,1,time)+a.RoadMinor+z.RoadMinor+a.WearMinor+z.WearMinor);
            long extra=Math.Min(horizon/Cycle(l)-batches,ownerTicks/Math.Max(Cycle(l),hand));
            long value=Math.Min(b.HaulTime(ownerTicks),Math.Max(0,extra)*useful)-cost;
            if (value*80<=model.PriceMinor*100 || time*trips>=horizon) continue;
            long ready=o.Economics.Labor.StepTicks+Math.Max(b.Settings.DecisionIntervalTicks,
                f.Stock.Any(x=>x.ModelId==model.Id)?0:f.NextSupplyTick-b.Tick);
            var quote=new Proposal(l.Id,"BuyTruck",l.Product,model.Id,dest,model.PriceMinor,value,horizon,20)
                {Entry=new(ready,3*b.Settings.DecisionIntervalTicks,ready+time,batches,extra,cost)};
            if (!b.Balanced && !b.Stable) return quote;
            if (best==null || quote.Benefit-quote.Cost>best.Benefit-best.Cost) best=quote;
        }
        return best;
    }
}

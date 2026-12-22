using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static class Routing
{
    // Одна вставка между погрузкой и разгрузкой или на обратном пути.
    // Цена остановки считается относительно уже выбранного пути.
    internal static long Detour(Business b,Cell from,Cell via,Cell to)
    {
        if (b.Memory.Avoid(Options.PathKey(via),b.Tick)) return long.MaxValue;
        long first=b.Travel(from,via),second=b.Travel(via,to),direct=b.Travel(from,to);
        return first>=1000000 || second>=1000000 || direct>=1000000 ? long.MaxValue :
            Math.Max(0,first+second-direct);
    }

    private static long Space(Business b)=>b.Bag.Capacity-b.Bag.OccupiedVolume-b.Bag.ReservedCapacity;

    private static Tour Remember(Business b,string purpose,List<Stop> stops,long saving,long until)
    {
        var m=b.Memory.Trade!;
        if (stops.Any(x=>x.Group>0))
        {
            m.Stats.Combined++;
            m.Stats.SavedEstimate+=saving;
            var extra=stops.Last(x=>x.Group>0);
            m.Example(b.Tick,"Combine",extra.Action.ItemId,extra.Action.Quantity,saving);
        }
        return new(purpose,[..stops],until);
    }

    private static bool CanPlan(Business b) => b.Memory.Trade?.SeparateTrips!=true && b.Settings.LogisticsEnabled && b.O.Retail!=null &&
        !b.O.Equipment.Any(m=>m.Deployed==false) && b.O.Fleet?.Vehicles.Any(v=>v.Vehicle.Driver==b.Actor)!=true;

    private sealed record Insertion(Stop Pickup,Stop Drop,long Saving,long Value);
    private static Insertion? Extra(Business b,Cell from,ControllerInventory home,string primary,
        long space,long storage,long baseline,IEnumerable<Intent> pool)
    {
        if (space<=0 || storage<=0) return null;
        Insertion? best=null;
        foreach (var task in pool.Where(p=>p.Details.Item!=primary &&
            p.Goal is "CollectPaid" or "OwnSupply" or "Harvest" or "BuyLocal")
            .OrderByDescending(p=>p.Goal=="CollectPaid").ThenByDescending(p=>p.Details.Benefit-p.Details.Cost)
            .ThenBy(p=>p.Key,StringComparer.Ordinal).Take(b.Depth))
        {
            string item=task.Details.Item;
            if (Broker.Pending(b.O,item)) continue;
            var load=task.Steps.First(x=>x.Kind!=ActionKind.MoveTo);
            long q=Math.Min(load.Quantity,Math.Min(space,storage)/b.Volume(item));
            // Дробление полной партии оставляет второй выезд за остатком.
            if (q<=0 || q<load.Quantity && task.Goal!="CollectPaid") continue;
            Cell site;
            if (load.Kind==ActionKind.BuyGoods)
            {
                var current=b.O.Retail!.Offers.FirstOrDefault(x=>x.Shelf.Shop==load.Building.Value &&
                    x.Shelf.Item==item && x.Shelf.Price==load.UnitPriceMinor && x.CanOrder>=q);
                if (current==null || !b.Lines.Any(x=>x.Input.Id==home.Id && x.Recipe.Uses(item)) ||
                    b.Cash-Investment.WorkingCapital(b)<q*load.UnitPriceMinor) continue;
                site=current.Position;
                load=load with {Enabled=true};
            }
            else
            {
                if (task.Steps[^1].Destination!=home.Id) continue;
                site=load.Kind==ActionKind.Harvest ? task.Steps.FirstOrDefault(x=>x.Kind==ActionKind.MoveTo && x.Target!=home.Position)?.Target
                    ??b.O.Participant.Position:b.Store(load.Source).Position;
            }
            long detour=Detour(b,from,site,home.Position);
            if (detour>=b.CrisisTicks) continue;
            long standalone=b.Travel(home.Position,site)+b.Travel(site,home.Position);
            if (standalone>=1000000) continue;
            long work=(load.Kind==ActionKind.Harvest?q*b.O.Map.HarvestTicksPerUnit:Flow.Handling(b,q*b.Volume(item)))
                +Flow.Handling(b,q*b.Volume(item));
            long saving=standalone*q/load.Quantity-detour;
            if (saving<=0 || detour+work>baseline+b.CrisisTicks || detour>saving) continue;
            long benefit=(task.Details.Benefit-task.Details.Cost)*q/load.Quantity;
            long value=benefit-OwnerCost.Marginal(b,baseline,detour+work);
            if (value<=0 || best!=null && (value<best.Value || value==best.Value && saving<=best.Saving)) continue;
            best=new(new(site,load with {Quantity=q},1),new(home.Position,Transfer(b.Bag,home,item,q),1),saving,value);
        }
        return best;
    }

    internal static Tour? Combine(Business b,Intent main,IEnumerable<Intent> candidates)
    {
        if (b.Memory.Trade?.SeparateTrips==true || main.Goal is not ("Harvest" or "OwnSupply" or "CollectPaid" or "SellCapital" or "SellCityGoods" or "StockAhead" or "StockShelf") ||
            !CanPlan(b) || b.Memory.Avoid(main.Key,b.Tick) || b.O.OwnDeliveryContracts.Any(d=>d.Supplier.Value==b.Actor && d.ClosedTick==null))
            return null;
        var line=b.Lines.FirstOrDefault(x=>x.Id==main.Details.Plant);
        if (line==null) return null;
        var last=main.Steps[^1];
        long volume=last.Quantity*b.Volume(main.Details.Item);
        long space=Space(b);
        long duration=main.Details.Duration;
        List<Stop> stops=[];
        var at=b.O.Participant.Position;
        foreach (var action in main.Steps)
        {
            if (action.Kind==ActionKind.MoveTo) { at=action.Target; continue; }
            stops.Add(new(at,action,Restock:main.Goal=="StockAhead" && action==last));
            if (action.Kind==ActionKind.Harvest || action.Kind==ActionKind.Transfer && action.Destination==b.Bag.Id)
                space-=action.Quantity*b.Volume(action.ItemId);
        }
        bool supply=main.Goal is "Harvest" or "OwnSupply" or "CollectPaid";
        if (supply && (last.Destination!=line.Input.Id || stops.Count!=2)) return null;
        long room=line.Input.Capacity-line.Input.OccupiedVolume-line.Input.ReservedCapacity;
        var from=supply?stops[0].At:at;
        // Аукцион может исполниться частично. Не закладываем освобождение объёма
        // до расчёта. В остальных случаях учитывается разгрузка перед закупкой.
        var insert=Extra(b,from,line.Input,main.Details.Item,space+(supply || main.Goal=="SellCapital"?0:volume),
            room-(supply?volume:0),duration,candidates);
        if (insert==null) return null;
        // Если срочная основная поставка разблокирует производство, лишняя
        // остановка до разгрузки должна окупать задержку начала цикла.
        if (supply && main.Details.Constraint=="MissingInput" && line.Recipe.Uses(main.Details.Item) &&
            !line.Recipe.Uses(insert.Pickup.Action.ItemId) &&
            Detour(b,from,insert.Pickup.At,line.Input.Position)>Flow.Remaining(line)) return null;
        stops.Insert(supply?1:stops.Count,insert.Pickup);
        stops.Add(insert.Drop);
        return Remember(b,main.Key,stops,insert.Saving,b.Tick+CommerceV1.MaxLead);
    }

    internal static bool CanShare(Business b,DeliveryContractView first,TradeNegotiation n)
    {
        if (!CanPlan(b) || n.Current.Position is not {} next || n.Current.Terms.ItemId==first.ItemId ||
            b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is not {Level:>=2} ||
            b.O.OwnDeliveryContracts.Count(x=>x.Supplier.Value==b.Actor && x.ClosedTick==null)!=1) return false;
        long q=n.Current.Terms.Quantity;
        if (q<=0 || first.UnprovidedQuantity+first.Packed!=first.RemainingQuantity) return false;
        long travel=b.Travel(b.O.Participant.Position,first.Position)+b.Travel(first.Position,next);
        return travel<b.CrisisTicks && first.DeadlineTick>b.Tick+travel+b.CrisisTicks &&
            Free(b.Bag,first.ItemId)+first.Packed>=first.RemainingQuantity &&
            Free(b.Bag,n.Current.Terms.ItemId)>=q;
    }

    internal static GameAction? Dispatch(Business b,DeliveryContractView d)
    {
        var trade=b.Memory.Trade!;
        var bag=b.Bag;
        var here=b.O.Participant.Position;
        var item=d.ItemId;
        if (b.Memory.Avoid(Options.PathKey(d.Position),b.Tick))
        {
            trade.NextDispatch=b.Tick+b.Settings.DecisionIntervalTicks;
            return null;
        }
        if (b.Memory.Enterprise!=null && b.O.Fleet?.Vehicles.Any(v=>v.Vehicle.Driver==b.Actor)==true)
            return new(ActionKind.LeaveVehicle);
        long held=Free(bag,item);
        long q=d.Packed>0?d.Packed:d.UnprovidedQuantity;
        if (q<=0) return null;
        var stops=new List<Stop>();
        long space=Space(b);
        var source=here;
        long work=0;
        if (d.Packed==0 && held<q)
        {
            long load=Math.Min(q-held,b.Room(bag,item));
            if (load<q-held && held==0 && Unload(b,item) is {} clear)
            {
                // Не заполняем оставшиеся два места снова, если можно освободить
                // кузов одним штатным переносом.
                return clear;
            }
            if (load<=0 && held==0) return null;
            if (load>0)
            {
                var line=b.Lines.FirstOrDefault(x=>x.Product==item);
                if (line!=null)
                {
                    long ready=Free(line.Output,item);
                    if (ready<load && line.InProcess && b.Tick+Flow.Remaining(line)+b.Travel(line.Output.Position,d.Position)
                        +2*Flow.Handling(b,q*b.Volume(item))<d.DeadlineTick)
                    {
                        trade.NextDispatch=b.Tick+Math.Max(1,Math.Min(b.Settings.DecisionIntervalTicks,Flow.Remaining(line)));
                        return null;
                    }
                    if (ready==0) return Broker.SingleDispatch(b,d);
                    load=Math.Min(load,ready);
                    source=line.Output.Position;
                    stops.Add(new(source,Transfer(line.Output,bag,item,load),Order:d.Id));
                    work=Flow.Handling(b,load*b.Volume(item));
                }
                else
                {
                    var site=Broker.Sources(b,item,d.Position).FirstOrDefault();
                    if (site==null) return null;
                    load=Math.Min(load,site.Stock-site.Reserved);
                    source=site.Position;
                    stops.Add(new(source,new(ActionKind.Harvest,ItemId:item,Quantity:load),Order:d.Id));
                    work=load*b.O.Map.HarvestTicksPerUnit;
                }
                space-=load*b.Volume(item);
                q=held+load;
            }
            else q=held;
        }
        if (d.Packed==0) stops.Add(new(source,new(ActionKind.PackDelivery,Quantity:q,ContractId:d.Id),Order:d.Id));
        stops.Add(new(d.Position,new(ActionKind.DeliverContract,Quantity:q,ContractId:d.Id),Order:d.Id));
        long saving=0;
        long time=b.Travel(here,source)+work+b.Travel(source,d.Position)+Flow.Handling(b,q*b.Volume(item))+2;
        long slack=d.DeadlineTick-b.Tick-time;
        var other=b.O.OwnDeliveryContracts.FirstOrDefault(x=>x.Supplier.Value==b.Actor && x.ClosedTick==null && x.Id!=d.Id);
        if (CanPlan(b) && other!=null && other.ItemId!=item && slack>1 &&
            (other.Packed>0 || Free(b.Bag,other.ItemId)>=other.UnprovidedQuantity) && other.RemainingQuantity>0 &&
            b.Tick+time+1+b.Travel(d.Position,other.Position)+Flow.Handling(b,other.RemainingQuantity*b.Volume(other.ItemId))<other.DeadlineTick)
        {
            if (other.Packed==0)
                stops.Insert(0,new(here,new(ActionKind.PackDelivery,Quantity:other.UnprovidedQuantity,ContractId:other.Id),2,other.Id));
            stops.Add(new(other.Position,new(ActionKind.DeliverContract,Quantity:other.Packed>0?other.Packed:other.UnprovidedQuantity,ContractId:other.Id),2,other.Id));
        }
        else if (CanPlan(b) && other==null && (b.Lines.Length>0 || b.O.Buildings.Any(x=>x.Kind==BuildingKind.Shop)))
        {
            var home=b.Lines.FirstOrDefault()?.Input??b.Store(b.O.Buildings.First(x=>x.Kind==BuildingKind.Shop).InputId);
            if (space>0 && slack>0 && stops[0].Action.Kind is ActionKind.Harvest or ActionKind.Transfer &&
                b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is {} shop)
            {
                var take=stops[0].Action;
                long free=take.Kind==ActionKind.Harvest ? b.O.Resources.First(r=>r.Position==source && r.ItemId==item).Stock-
                    b.O.Resources.First(r=>r.Position==source && r.ItemId==item).Reserved-take.Quantity:
                    Math.Min(InventoryPolicy.Evaluate(b,item).Free,Free(b.Store(take.Source),item)-take.Quantity);
                long detour=Detour(b,d.Position,shop.Position,home.Position);
                long basis=take.Kind==ActionKind.Harvest?0:Math.Max(b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0,
                    b.Lines.Where(l=>l.Product==item).Select(l=>Flow.Ceil(l.BatchCost+
                        l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)),l.Recipe.OutputQuantity)).DefaultIfEmpty().Max());
                if (free>0 && Replenishment.Lot(b,item,free,space,detour,basis) is {} lot)
                {
                    long added=take.Kind==ActionKind.Harvest?lot.Quantity*b.O.Map.HarvestTicksPerUnit:Flow.Handling(b,lot.Quantity*b.Volume(item));
                    if (added+2<slack && lot.Price*lot.Quantity>OwnerCost.Marginal(b,time,added+detour))
                    {
                        stops[0]=stops[0] with {Action=take with {Quantity=take.Quantity+lot.Quantity}};
                        space-=lot.Quantity*b.Volume(item);
                        if (lot.Publish!=null) stops.Add(new(d.Position,lot.Publish,2));
                        stops.Add(new(shop.Position,Transfer(bag,lot.Store,item,lot.Quantity),2,Restock:true));
                        saving=Math.Max(0,b.Travel(home.Position,source)+b.Travel(source,shop.Position)-detour);
                    }
                }
            }
            if ((stops[^1].Group==0 || b.Memory.Enterprise!=null) && b.Lines.Length>0 && time<CommerceV1.MaxLead)
            {
                var pool=new Options(b,null);
                Supply.Materials(b,pool,b.Lines[0]);
                long room=home.Capacity-home.OccupiedVolume-home.ReservedCapacity;
                if (b.Memory.Enterprise!=null) Provision.Collect(b,pool);
                if (Extra(b,stops[^1].At,home,item,space+q*b.Volume(item),room,time,pool.Candidates) is {} insert)
                {
                    stops.Add(insert.Pickup);
                    stops.Add(insert.Drop);
                    saving+=insert.Saving;
                }
            }
        }
        trade.Route=Remember(b,"delivery:"+d.Id,stops,saving,Math.Max(d.DeadlineTick,b.Tick+b.CrisisTicks));
        return trade.Route.Next(b.O,b.Memory,b.Settings);
    }

    private static GameAction? Unload(Business b,string item)
    {
        foreach (var s in b.Bag.Stock.Where(x=>x.ItemId!=item && x.Quantity>x.Reserved))
        {
            var l=b.Lines.FirstOrDefault(x=>x.Product==s.ItemId || x.Recipe.Uses(s.ItemId));
            if (l==null) continue;
            var store=l.Product==s.ItemId?l.Output:l.Input;
            long q=Math.Min(b.Room(store,s.ItemId),s.Quantity-s.Reserved);
            if (q<=0 || b.Memory.Avoid(Options.PathKey(store.Position),b.Tick)) continue;
            return At(b.O.Participant.Position,store.Position,Transfer(b.Bag,store,s.ItemId,q))[0];
        }
        return null;
    }
}

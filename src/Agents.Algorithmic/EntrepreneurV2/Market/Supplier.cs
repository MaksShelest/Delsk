using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static partial class Broker
{
    internal static IEnumerable<ResourceSiteView> Sources(Business b,string item,Cell destination) =>
        b.O.Resources.Where(r=>r.ItemId==item && r.Stock>r.Reserved && Manual(b.O,r) &&
                !b.Memory.Avoid(Options.PathKey(r.Position),b.Tick))
            .OrderBy(r=>AlgorithmicController.Distance(b.O.Map,b.O.Participant.Position,r.Position)+
                AlgorithmicController.Distance(b.O.Map,r.Position,destination)).Take(b.Depth);

    private static long Cost(Business b,Line l)
    {
        long inputs=l.Recipe.Ingredients.Sum(x=>x.Quantity*b.Base(x.ItemId));
        return Flow.Ceil(inputs+l.BatchCost-Economics.Tax(b,l.Recipe.OutputQuantity*l.Price),l.Recipe.OutputQuantity);
    }

    private static GameAction? Publish(Business b)
    {
        var o=b.O;
        var book=b.Memory.Commerce!;
        book.NextCard=b.Tick+b.CrisisTicks;
        var shop=o.Buildings.First(x=>x.Kind==BuildingKind.Shop);
        var mine=o.Retail!.Cards.Where(x=>x.Shop==shop.Id.Value).ToArray();
        var wanted=new Dictionary<string,(CardTerms Terms,long Score)>();
        void Offer(string item,long cost,long lead,long max,int priority)
        {
            long quantity=Math.Min(max,Math.Min(b.Settings.BatchQuantity,b.Bag.Capacity/b.Volume(item)));
            if (quantity<=0 || lead>=CommerceV1.MaxLead) return;
            var history=book.History(b.Tick,item,true);
            long interest=history.Count(h=>h.Result is "Rejected" or "Accepted");
            long paid=history.Count(h=>h.Result=="Fulfilled");
            long demand=o.Retail.Demand.Where(d=>d.Item==item && d.Buyer!=b.Actor).Sum(d=>d.Funded);
            long basis=b.Base(item);
            long price=Math.Max(cost+1,basis+Math.Min(basis/10,paid*basis/40));
            if (b.O.Economics?.Industry?.City?.BusinessTax!=null)
                price=Math.Max(price,Economics.Ask(b,cost*quantity+1,quantity));
            if (price>1000000000) return;
            if (b.Forecast!=null)
            {
                long external=cost==0 ? 0 : b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0;
                long alternative=external*quantity-Economics.Tax(b,external*quantity);
                long floor=Economics.Ask(b,Math.Max(cost*quantity,alternative)+1,quantity);
                long import=o.ProductionContent?.Rules.Imports.FirstOrDefault(x=>x.ItemId==item)?.UnitPriceMinor??0;
                if (import>0 && floor<import)
                    price=Math.Max(floor,Math.Min(price,(floor+import)/2));
                else price=Math.Max(price,floor);
                if (price>1000000000) return;
            }
            var mode=!Trading(b.Settings)?OrderMode.Closed:OrderMode.Preorder;
            long step=b.Settings.DecisionIntervalTicks*4;
            int ticks=(int)Math.Min(CommerceV1.MaxLead,Flow.Ceil(Math.Max(1,lead),step)*step);
            var terms=new CardTerms(price,quantity,ticks,mode);
            wanted.TryAdd(item,(terms,priority+Math.Min(8,interest)+Math.Min(10,paid*2)+Math.Min(5,demand)));
        }
        foreach (var l in b.Lines.Where(l=>!b.Preparing(l)))
        {
            if (l.Workshop.Enabled || Free(l.Output,l.Product)>0)
                Offer(l.Product,Cost(b,l),Flow.Cycle(l)+b.Settings.DecisionIntervalTicks,
                    l.Recipe.OutputQuantity,10);
            foreach (var part in l.Recipe.Ingredients)
                if (Sources(b,part.ItemId,l.Input.Position).FirstOrDefault() is {} r)
                    Offer(part.ItemId,0,b.Travel(l.Input.Position,r.Position)+
                        b.Settings.BatchQuantity*o.Map.HarvestTicksPerUnit,r.Stock-r.Reserved,6);
        }
        foreach (var request in o.Retail.Demand.Where(d=>d.Buyer!=b.Actor && d.Funded>0)
            .OrderByDescending(d=>d.Funded*d.Ceiling).Take(b.Depth))
            if (Sources(b,request.Item,shop.Position).FirstOrDefault() is {} raw)
                Offer(request.Item,0,b.Travel(shop.Position,raw.Position)+b.Settings.BatchQuantity*o.Map.HarvestTicksPerUnit,
                    raw.Stock-raw.Reserved,5);
        // Соседний доступный источник можно обслуживать заодно с основной работой.
        var home=b.Lines.FirstOrDefault()?.Input.Position??shop.Position;
        var nearby=o.Resources.Where(r=>Manual(o,r) && r.Stock>r.Reserved && !wanted.ContainsKey(r.ItemId))
            .OrderBy(r=>AlgorithmicController.Distance(o.Map,home,r.Position))
            .DistinctBy(r=>r.ItemId).Take(b.Depth);
        foreach (var site in nearby)
        {
            long leg=b.Travel(home,site.Position);
            long limit=Math.Min(site.Stock-site.Reserved,b.Bag.Capacity/b.Volume(site.ItemId));
            int competitors=o.Retail.Cards.Count(c=>c.Item==site.ItemId && c.Seller!=b.Actor);
            if (leg<b.CrisisTicks && b.Base(site.ItemId)*limit>2*leg+limit*o.Map.HarvestTicksPerUnit)
                Offer(site.ItemId,0,leg+limit*o.Map.HarvestTicksPerUnit,limit,Math.Max(1,b.Depth-competitors));
        }
        var keep=wanted.OrderByDescending(x=>x.Value.Score).ThenBy(x=>x.Key,StringComparer.Ordinal)
            .Take(CommerceV1.Cards(shop.Level)).ToArray();
        GameAction Change(string item,CardTerms? terms)
        {
            book.NextCard=b.Tick+b.Settings.DecisionIntervalTicks;
            return new(ActionKind.SetProductCard,Building:shop.Id,ItemId:item,Card:terms);
        }
        foreach (var old in mine)
            if (!keep.Any(x=>x.Key==old.Item)) return Change(old.Item,null);
        foreach (var (item,offer) in keep)
        {
            var old=mine.FirstOrDefault(x=>x.Item==item)?.Terms;
            if (old==null || old with {LeadTicks=offer.Terms.LeadTicks}!=offer.Terms ||
                Math.Abs(old.LeadTicks-offer.Terms.LeadTicks)>b.Settings.BlockedRetryTicks)
                return Change(item,offer.Terms);
        }
        return null;
    }

    private static bool ProduceSoon(Line l) => l.InProcess || l.Workshop.Enabled && l.Workshop.Staff>=l.Recipe.MinimumStaff &&
        !l.Full && l.Blocker!="NoBoxes" && l.Recipe.Ingredients.All(i=>Free(l.Input,i.ItemId)>=i.Quantity);

    internal static GameAction Quote(Business b,TradeNegotiation n,bool busy,Intent? plan=null,int step=0)
    {
        var t=n.Current.Terms;
        var item=t.ItemId;
        if (n.Current.Position is not {} destination) return Reply(n,TradeReason.Unreachable);
        var card=b.O.Retail!.Cards.FirstOrDefault(x=>x.Seller==b.Actor && x.Item==item && x.Terms.Mode==OrderMode.Preorder);
        if (card==null || b.O.ProvincialProgram is {Status:"Open",NextStep:"sell"}) return Reply(n,TradeReason.NoSupply);
        var carrier=b.Bag;
        bool driving=b.O.Fleet?.Vehicles.Any(v=>v.Vehicle.Driver==b.Actor)==true;
        long occupied=0;
        if (driving)
        {
            if (b.Memory.Enterprise==null || b.O.Participant.Busy && b.O.Participant.ArrivalTick==null ||
                plan?.Project!=null || b.O.OwnDeliveryContracts.Any(x=>x.ClosedTick==null && x.Supplier.Value==b.Actor))
                return Reply(n,TradeReason.Busy);
            // Оценка пешего плеча после штатного выхода из машины. Место водителя
            // не превращается в грузоподъёмность, фактическое движение выполнит Core.
            var fleet=b.O.Fleet!;
            var after=fleet with {Vehicles=[..fleet.Vehicles.Select(v=>v.Vehicle.Driver==b.Actor?
                v with {Vehicle=v.Vehicle with {Driver=0}}:v)]};
            b=new(b.O with {Fleet=after},b.Settings,b.Memory);
            busy=true;
        }
        long q=Math.Min(Math.Min(t.Quantity,card.Terms.Limit),b.Room(carrier,item)+Free(carrier,item));
        long delay=0;
        if (b.Memory.Trade!=null)
        {
            if (b.Memory.Avoid(Options.PathKey(destination),b.Tick)) return Reply(n,TradeReason.Unreachable);
            long reserved=b.O.OwnDeliveryContracts.Where(x=>x.ClosedTick==null && x.Supplier.Value==b.Actor)
                .Sum(x=>x.UnprovidedQuantity*b.Volume(x.ItemId));
            if (plan!=null)
            {
                // Учитываем ещё не исполненные погрузки. Возможную будущую продажу не
                // считаем свободным объёмом, пока Core не подтвердил списание груза.
                foreach (var a in plan.Steps.Skip(step))
                    if (a.Kind==ActionKind.Harvest || a.Kind==ActionKind.Transfer && a.Destination==carrier.Id)
                        reserved+=a.Quantity*b.Volume(a.ItemId);
                delay=Math.Max(0,plan.Details.Duration);
            }
            long room=carrier.Capacity-carrier.OccupiedVolume-carrier.ReservedCapacity-reserved;
            if (b.Memory.Enterprise!=null && plan==null)
                room+=Math.Min(Free(carrier,item),InventoryPolicy.Evaluate(b,item).Free)*b.Volume(item);
            q=Math.Min(q,room/b.Volume(item));
            if (q<t.Quantity && plan!=null) return Reply(n,TradeReason.Busy);
        }
        if (q<=0) return Reply(n,TradeReason.NoRoom);
        long time=4*b.Settings.DecisionIntervalTicks;
        long remaining=busy?Math.Max(b.Settings.DecisionIntervalTicks,
            (b.O.Participant.ArrivalTick??(b.Tick+b.Settings.BlockedRetryTicks))-b.Tick):0;
        if (b.Memory.Enterprise!=null)
        {
            // Время до прибытия входит в длительность текущего задания.
            occupied=Math.Max(remaining,delay)+(driving?b.Settings.DecisionIntervalTicks:0);
            time+=occupied;
        }
        else time+=remaining+delay;
        long cost=0;
        var output=b.Lines.Where(x=>x.Product==item && !b.Preparing(x))
            .OrderByDescending(l=>Free(l.Output,item)).FirstOrDefault();
        var here=b.O.Participant.Position;
        if (b.Memory.Enterprise!=null)
        {
            here=plan?.Steps.Skip(step).LastOrDefault(a=>a.Kind==ActionKind.MoveTo)?.Target??
                b.O.Participant.Destination??here;
            if (b.Travel(here,destination)>=1000000) return Reply(n,TradeReason.Unreachable);
        }
        if (b.Memory.Trade!=null && Free(carrier,item)>=q && InventoryPolicy.Evaluate(b,item).Free>=q)
        {
            var first=b.O.OwnDeliveryContracts.FirstOrDefault(d=>d.Supplier.Value==b.Actor && d.ClosedTick==null);
            time+=first==null?b.Travel(here,destination):b.Travel(here,first.Position)+
                Flow.Handling(b,first.RemainingQuantity*b.Volume(first.ItemId))+b.Travel(first.Position,destination);
            cost=q*(output==null?b.Base(item):Cost(b,output));
        }
        else if (output!=null)
        {
            long ready=Free(output.Output,item)+Free(carrier,item);
            if (b.Memory.Trade!=null) ready=Math.Min(ready,InventoryPolicy.Evaluate(b,item).Free);
            long future=ProduceSoon(output)?output.Recipe.OutputQuantity:0;
            q=Math.Min(q,ready+future);
            if (q<=0) return Reply(n,TradeReason.NoSupply);
            if (ready<q) time+=output.InProcess?Flow.Remaining(output):Flow.Cycle(output);
            long export=b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0;
            // Вывоз по лучшей доступной цене и затраты на воспроизводство — альтернативы.
            long shipping=b.O.ProductionContent is {} port?Math.Min(b.CrisisTicks,b.Travel(output.Output.Position,port.Terminal)):0;
            cost=Math.Max(q*Cost(b,output),export*q-Economics.Tax(b,export*q)-shipping);
            time+=b.Travel(here,output.Output.Position)+Flow.Handling(b,q*b.Volume(item))+b.Travel(output.Output.Position,destination);
        }
        else
        {
            var site=Sources(b,item,destination).FirstOrDefault();
            if (site==null) return Reply(n,TradeReason.NoSupply);
            q=Math.Min(q,site.Stock-site.Reserved);
            if (b.Memory.Trade!=null && Free(carrier,item)>0 && InventoryPolicy.Evaluate(b,item).Free<Free(carrier,item))
                return Reply(n,TradeReason.OwnUse);
            time+=b.Travel(here,site.Position)+q*b.O.Map.HarvestTicksPerUnit+b.Travel(site.Position,destination);
            foreach (var l in b.Lines.Where(l=>l.Recipe.Uses(item)))
            {
                var part=l.Recipe.Ingredients.First(i=>i.ItemId==item);
                long available=Free(l.Input,item);
                long loss=l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
                if (loss>0 && l.Buyers>l.Held && available<part.Quantity && !l.InProcess && l.Workshop.Enabled)
                    return Reply(n,TradeReason.OwnUse);
                if (b.Memory.Trade==null && loss>0 && l.Buyers>l.Held && Flow.Remaining(l)+available/part.Quantity*Flow.Cycle(l)<time)
                    cost+=Math.Min(loss,loss*q/part.Quantity);
            }
        }
        if (b.Forecast!=null && q>0)
        {
            // Работа по добыче до заказа ещё не выполнена. Для вывоза
            // нужны и добыча, и достижимый к моменту прибытия покупатель.
            long future=output==null ? 0 : Math.Max(0,q-Free(output.Output,item)-Free(carrier,item));
            var origin=Free(carrier,item)>=q ? here : output?.Output.Position??
                Sources(b,item,destination).First().Position;
            long work=Free(carrier,item)>=q ? 0 : b.Travel(here,origin)+(output==null ?
                q*b.O.Map.HarvestTicksPerUnit : Flow.Handling(b,q*b.Volume(item)));
            long trip=work+(b.O.ProductionContent is {} port ? b.Travel(origin,port.Terminal) : 0);
            long alternative=OpportunityPolicy.Export(b,item,q,occupied+trip);
            long forgone=alternative-Economics.Tax(b,alternative)-Math.Max(trip,OwnerCost.Marginal(b,occupied,trip));
            cost=Math.Max(0,Math.Max(forgone,output==null ? 0 : future*Cost(b,output)));
        }
        time+=Flow.Handling(b,q*b.Volume(item));
        if (time>CommerceV1.MaxLead) return Reply(n,TradeReason.Unreachable);
        if (b.Memory.Trade!=null)
        {
            long release=b.Lines.Where(l=>l.InProcess && l.Buyers>l.Held && l.Margin>0)
                .Select(Flow.Remaining).Where(x=>x>0 && x<time).DefaultIfEmpty().Min();
            if (b.Memory.Enterprise!=null)
            {
                release=Math.Max(0,release-occupied);
                if (occupied>0) time=Math.Max(time,occupied+2*b.Settings.DecisionIntervalTicks);
            }
            var response=Terms(b,n,q,time+release,cost,Math.Max(card.Terms.Price,t.UnitPriceMinor),release,occupied);
            if (occupied>0 && response.Terms is {} offer && offer.FulfillmentTicks>t.FulfillmentTicks)
            {
                b.Memory.Enterprise!.Stats.Delayed++;
                b.Memory.Enterprise.Note(b.Tick,"Deferred",item,q,offer.FulfillmentTicks,driving?"Driver":"Busy");
            }
            return response;
        }
        // Стоимость отвлечения владельца выражена в сотых за такт, как при сравнении рейсов V5.
        long net=cost+time+1;
        long floor=Economics.Ask(b,net,q);
        long price=Math.Max(t.UnitPriceMinor,floor);
        long lead=Math.Max(t.FulfillmentTicks,time);
        if (price>1000000000 || price*q*b.O.DeliveryRules.FineBasisPoints/10000>b.Cash-b.Reserve)
            return Reply(n,TradeReason.Reserve);
        if (floor>Math.Max(card.Terms.Price,t.UnitPriceMinor)*2) return Reply(n,TradeReason.Cost);
        if (q==t.Quantity && price==t.UnitPriceMinor && time<=t.FulfillmentTicks) return Reply(n);
        if (n.Current.Version>=b.O.NegotiationRules.MaxVersions) return Reply(n,TradeReason.NoAgreement);
        return Reply(n,q<t.Quantity?TradeReason.SmallerLot:time>t.FulfillmentTicks?TradeReason.Deadline:TradeReason.Price,
            t with {Quantity=q,UnitPriceMinor=price,FulfillmentTicks=(int)lead});
    }

    internal static GameAction? SingleDispatch(Business b,DeliveryContractView d)
    {
        var here=b.O.Participant.Position;
        string item=d.ItemId;
        GameAction Go(Cell where,GameAction action)=>here==where?action:new(ActionKind.MoveTo,Target:where);
        if (d.Packed>0) return Go(d.Position,new(ActionKind.DeliverContract,Quantity:d.Packed,ContractId:d.Id));
        long q=d.UnprovidedQuantity;
        if (q<=0) return null;
        long held=Free(b.Bag,item);
        if (held>0) return new(ActionKind.PackDelivery,Quantity:Math.Min(held,q),ContractId:d.Id);
        q=Math.Min(q,b.Room(b.Bag,item));
        if (q<=0) return null;
        var output=b.Lines.FirstOrDefault(x=>x.Product==item);
        if (output!=null)
        {
            long ready=Free(output.Output,item);
            if (ready>0) return Go(output.Output.Position,Transfer(output.Output,b.Bag,item,Math.Min(q,ready)));
            if (!output.Workshop.Enabled) return new(ActionKind.SetProductionEnabled,Enterprise:output.Plant.Id,
                WorkshopId:output.Workshop.Id,Enabled:true);
            if (ProduceSoon(output) && here!=output.Output.Position) return new(ActionKind.MoveTo,Target:output.Output.Position);
            return null;
        }
        var site=Sources(b,item,d.Position).FirstOrDefault();
        return site==null?null:Go(site.Position,new(ActionKind.Harvest,ItemId:item,Quantity:Math.Min(q,site.Stock-site.Reserved)));
    }
}

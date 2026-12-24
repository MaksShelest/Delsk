using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static class ChainPlanning
{
    internal static void Recovery(Business b,Options options)
    {
        if(b.O.Retail?.MunicipalOffice is not {} hall || b.O.Economics?.Industry?.City?.Policy is not {} p ||
            b.O.Account.BalanceMinor>=p.RecoveryMinor)return;
        long time=b.Travel(b.O.Participant.Position,hall);
        if(time>=1000000)return;
        options.Add(null,"RecoveryShift","WorkingCapital","",1,0,p.ShiftNetMinor,0,time+p.ShiftTicks,0,
            At(b.O.Participant.Position,hall,new(ActionKind.StartMunicipalShift)));
    }

    // Не суммируем конкурирующие заявки на одну партию. Срок проверяется
    // на момент появления товара в лавке, а не на момент выбора рецепта.
    internal static Outlet? PublicSale(Business b,Line l,string item,long load,long ready)
    {
        if(!b.Settings.TradeEnabled || b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is not {} shop)return null;
        var m=b.O.Retail!;
        var stock=b.Store(shop.InputId);
        long capacity=Math.Min(load,b.Room(stock,item));
        long shown=Free(stock,item);
        long travel=b.Travel(l.Output.Position,stock.Position);
        if(capacity<=0 || travel>=1000000)return null;
        Outlet? best=null;
        foreach(var a in m.InstitutionalOrders.Where(a=>a.Status=="Open" && a.Item==item && a.Held>=a.Ceiling))
        {
            long q=Math.Min(capacity,Math.Min(a.Remaining,a.Held/a.Ceiling)-shown);
            if(q<=0)continue;
            long time=ready+travel+2*Flow.Handling(b,q*b.Volume(item))+2;
            if(time+b.Tick<a.Deadline && q*a.Ceiling>(best?.Gross??0))best=new(q,q*a.Ceiling,time);
        }
        foreach(var a in m.Demand.Where(a=>a.Buyer!=b.Actor && a.Item==item && a.Funded>shown))
        {
            long q=Math.Min(capacity,a.Funded-shown);
            long price=Math.Min(a.Ceiling,b.Base(item));
            long time=ready+travel+2*Flow.Handling(b,q*b.Volume(item))+2;
            if((a.UntilTick==0 || b.Tick+time<a.UntilTick) && q*price>(best?.Gross??0))
                best=new(q,q*price,time,true);
        }
        return best;
    }

    internal static void Review(Business b,Options options)
    {
        var o=b.O;
        var m=o.Retail!;
        if(m.Kit is {Status:"Open"} kit && o.ProductionContent is {} port &&
            (b.Plan==null || !JointOrder.Consider(b,options,kit,port.Terminal)))
            Kit(b,options,kit,port.Terminal);
        if(o.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is not {} shop)return;
        var store=b.Store(shop.InputId);
        foreach(var l in b.Lines.DistinctBy(x=>(x.Id,x.Product)))
        {
            string item=l.Product;
            if(b.Preparing(l))continue;
            var mine=m.Offers.Where(x=>x.Shelf.Shop==shop.Id.Value).ToArray();
            var listing=mine.FirstOrDefault(x=>x.Shelf.Item==item);
            if(listing==null && mine.Length>=TradeRules.Slots(shop.Level))continue;
            long unit=LocalTrade.Cost(b,l);
            long current=listing?.Shelf.Price??0;
            long alternative=b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0;
            long ceiling=m.InstitutionalOrders.Where(a=>a.Status=="Open" && a.Item==item && a.Held>=a.Ceiling &&
                a.Deadline>b.Tick+1).Select(a=>a.Ceiling).DefaultIfEmpty().Max();
            GameAction Set(long price)=>new(ActionKind.SetShelf,Building:shop.Id,ItemId:item,Enabled:true,UnitPriceMinor:price);
            if(Free(store,item)>0 && (listing?.Shelf.Open!=true || current>ceiling) &&
                ceiling>=alternative && ceiling-Economics.Tax(b,ceiling)>unit)
                options.Add(l,"InstitutionPrice","Ceiling",item,1,Free(store,item),ceiling,unit,1,0,[Set(ceiling)]);
            long load=Math.Min(b.Room(b.Bag,item),LocalTrade.Surplus(b,l.Output,item,Free(l.Output,item)));
            long approach=b.Travel(o.Participant.Position,l.Output.Position);
            if(load<=0 || PublicSale(b,l,item,load,approach) is not {} sale)continue;
            long q=sale.Units;
            long ask=sale.Gross/q;
            long net=sale.Gross-Economics.Tax(b,sale.Gross,sale.Business);
            long road=LocalTrade.TimeCost(sale.PaidAt);
            if(net<=q*unit+road || alternative>ask)continue;
            List<GameAction> steps=[];
            if(listing?.Shelf.Open!=true || ask!=current)steps.Add(Set(ask));
            steps.AddRange(At(o.Participant.Position,l.Output.Position,Transfer(l.Output,b.Bag,item,q)));
            steps.AddRange(At(l.Output.Position,store.Position,Transfer(b.Bag,store,item,q)));
            options.Add(l,"FulfilNeed",sale.Business?"Funded":"Institution",item,q,load,net,q*unit,sale.PaidAt,0,[..steps]);
        }
    }

    // Запись участника сама по себе не доказывает наличие комплектующих.
    // Проверяем всю спецификацию и используем только видимую часть запаса.
    private static void Kit(Business b,Options options,PublicKit kit,Cell port)
    {
        bool joined=kit.Participants.Contains(b.Actor);
        if(!joined && kit.Participants.IsEmpty && b.Tick+1>=kit.AcceptUntil)return;
        long left(string item)=>kit.Parts.First(x=>x.Item==item).Quantity-kit.Delivered.Where(x=>x.ItemId==item).Sum(x=>x.Quantity);
        long time=0,total=0,cost=0,cash=0;
        bool producer=false;
        var here=b.O.Participant.Position;
        List<GameAction> steps=[];
        if(!joined)steps.Add(new(ActionKind.AcceptKit,ContractId:kit.Id));
        foreach(var part in kit.Parts)
        {
            long q=left(part.Item);
            if(q==0)continue;
            if(q>b.Room(b.Bag,part.Item))return;
            var own=b.Lines.FirstOrDefault(l=>l.Product==part.Item && Free(l.Output,part.Item)>=q && !b.Preparing(l));
            Cell source;
            GameAction take;
            long expense;
            if(own==null)
            {
                // Участник без подтверждённого вклада не обещает поставку за партнёра.
                // Для ещё не сданной детали нужен конкретный доступный лот и деньги.
                var shelf=b.O.Retail!.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==part.Item &&
                   x.Shelf.Open && x.Units>=q && x.Shelf.Price<part.Price)
                   .OrderBy(x=>x.Shelf.Price).ThenBy(x=>x.Shelf.Shop).FirstOrDefault();
                if(shelf==null)return;
                source=shelf.Position;
                expense=q*shelf.Shelf.Price;
                cash+=expense;
                if(cash+b.Reserve>b.Cash)return;
                take=new(ActionKind.BuyGoods,Building:new(shelf.Shelf.Shop),ItemId:part.Item,
                    Quantity:q,UnitPriceMinor:shelf.Shelf.Price,Enabled:true);
            }
            else
            {
                producer=true;
                source=own.Output.Position;
                expense=q*Math.Max(LocalTrade.Cost(b,own),b.Orders(part.Item).FirstOrDefault()?.UnitPriceMinor??0);
                take=Transfer(own.Output,b.Bag,part.Item,q);
            }
            long value=q*part.Price;
            long trip=b.Travel(here,source)+Flow.Handling(b,q*b.Volume(part.Item))+b.Travel(source,port)+2;
            if(value<=expense+LocalTrade.TimeCost(trip)+Economics.Tax(b,value))return;
            total+=value;
            cost+=expense+Economics.Tax(b,value);
            time+=trip;
            steps.AddRange(At(here,source,take));
            steps.AddRange(At(source,port,new(ActionKind.DeliverKit,ContractId:kit.Id,ItemId:part.Item,Quantity:q)));
            here=port;
        }
        // Готовую партию и налог с будущей выплаты учитываем в марже один раз.
        // В момент принятия заказа деньги нужны лишь на ещё не купленные части.
        if(producer && total>cost && b.Tick+time+steps.Count<kit.Expires)
            options.Add(null,"SupplyKit","ComponentsVisible","",kit.Parts.Length,0,total-cost+cash,cash,
                time+steps.Count,0,[..steps],key:"kit:"+kit.Id,latest:kit.Expires-1);
    }
}

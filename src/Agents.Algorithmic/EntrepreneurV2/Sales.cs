using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static class Sales
{
    // Объявления уже отсортированы по цене. Истечение окна торгов
    // не снимает оставшееся количество. Считаем только незаявленную
    // часть, а следующую личную продажу планируем после расчёта первой.
    internal static (long Quantity,long Gross) TerminalLot(CapitalOfferView[] orders,Cell terminal,
        long limit,long requestTick,int window)
    {
        long quantity=0, gross=0;
        foreach (var bid in orders)
        {
            if (bid.Position!=terminal || bid.ExpiresAtTick<requestTick) continue;
            long q=Math.Min(limit-quantity,bid.RemainingQuantity-bid.RequestedQuantity);
            if (q<=0) continue;
            gross+=q*bid.UnitPriceMinor;
            quantity+=q;
            if (quantity==limit) break;
            long close=bid.CutoffTick is {} cutoff && cutoff>=requestTick ? cutoff : requestTick+window;
            requestTick=Math.Min(close,bid.ExpiresAtTick??long.MaxValue)+1;
        }
        return (quantity,gross);
    }

    internal static void Generate(Business b, Options options,Line l,string item)
    {
        var o=b.O;
        var bag=b.Bag;
        long inBag=Free(bag,item), stock=Free(l.Output,item);
        if(b.Stage>0)
        {
            inBag=LocalTrade.Surplus(b,bag,item,inBag);
            stock=LocalTrade.Exportable(b,l,item,stock);
        }
        if (inBag+stock==0 || o.ProductionContent is not {} content) return;
        if (b.Memory.Trade!=null)
        {
            long free=InventoryPolicy.Evaluate(b,item).Free;
            inBag=Math.Min(inBag,free);
            stock=Math.Min(stock,free-inBag);
            if (inBag+stock==0) return;
        }
        if (l.Recipe.Uses(item) && (b.Recovery==null || RecipeMarket.Quote(b,l,l.Recipe) is {Margin:>0}) || b.Memory.Enterprise==null && o.Retail?.Waiting.Any(r=>r.Item==item && r.Remaining>0)==true ||
            inBag>0 && stock==0 && !b.Lines.Any(x=>x.Product==item) && b.Memory.Paid(item,b.Tick).Units==0) return;
        var here=o.Participant.Position;
        var orders=b.Orders(item).Where(a=>a.ExpiresAtTick==null ||
            a.ExpiresAtTick>=b.Tick+b.Travel(inBag>0?here:l.Output.Position,a.Position)+1).ToArray();
        var city=o.CityDemand?.Offers.Where(a=>a.ItemId==item && a.Quantity>0).MaxBy(a=>a.UnitPriceMinor);
        long price=Math.Max(orders.FirstOrDefault()?.UnitPriceMinor ?? 0,city?.UnitPriceMinor ?? 0);
        bool provincial=o.ProvincialProgram is { Status:"Open",NextStep:"sell" } && item==l.Product;
        long available=orders.Sum(a=>a.RemainingQuantity)+(city?.Quantity ?? 0);
        if (provincial) { available=Math.Max(available,l.Recipe.OutputQuantity); price=Math.Max(price,b.Base(item)); }
        int weight=b.Settings.CashWeight;
        long Receipt(long amount) => b.Forecast==null ? amount : amount-Economics.Tax(b,amount);
        if (inBag>0)
        {
            if (city!=null && city.UnitPriceMinor>=price)
            {
                long q=Math.Min(inBag,city.Quantity);
                options.Add(l,"SellCityGoods","CityDemand",item,city.Quantity,inBag,q*city.UnitPriceMinor,0,b.Travel(here,content.Terminal),0,
                    At(here,content.Terminal,new(ActionKind.SellCityGoods,ItemId:item,Quantity:q,UnitPriceMinor:city.UnitPriceMinor,
                        OfferId:city.Municipal?2:1)),weight:weight);
            }
            if (orders.FirstOrDefault() is {} offer)
            {
                long q=Math.Min(inBag,offer.RemainingQuantity);
                options.Add(l,"SellCapital","CapitalDemand",item,offer.RemainingQuantity,inBag,Receipt(q*offer.UnitPriceMinor),0,b.Travel(here,offer.Position),0,
                    At(here,offer.Position,new(ActionKind.SellAvailableToCapital,ItemId:item,OfferId:offer.Id,Quantity:q)),weight:weight);
            }
            if (provincial && inBag>=l.Recipe.OutputQuantity && price<=b.Base(item))
                options.Add(l,"SellProvincialOutput","FundedDemand",item,l.Recipe.OutputQuantity,inBag,b.Base(item)*l.Recipe.OutputQuantity,0,
                    b.Travel(here,content.Terminal),0,At(here,content.Terminal,new(ActionKind.SellProvincialOutput,ItemId:item,Quantity:l.Recipe.OutputQuantity)),weight:weight);
        }
        long load=Math.Min(b.Room(bag,item),Math.Min(stock,available-inBag));
        bool driver=o.Retail?.Routes.Any(r=>!r.Paused && r.State is not ("NoDriver" or "NoMoney") &&
            b.Memory.Stalled("delivery:"+r.Vehicle,b.Tick)<b.CrisisTicks*2 &&
            r.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Load && a.Inventory==l.Output.Id.Value && a.Item==item)))==true;
        if (load>0 && (inBag==0 || here==l.Output.Position) && (!driver || l.Full || b.Cash<b.Reserve))
        {
            bool pressure=b.Memory.Enterprise!=null && Provision.Pressure(b,l);
            long approach=b.Travel(here,l.Output.Position);
            long trip=b.Travel(l.Output.Position,content.Terminal);
            long gross=price*load;
            if (b.Portfolio?.StockReview==true && inBag==0 && !l.Full && !pressure && !provincial && city==null)
            {
                // Та же оценка подачи команд, что в OrderPlanner. Обе дороги и
                // погрузку считаем до подачи заявки. По прибытии цена проверяется снова.
                long request=b.Tick+approach+trip+Flow.Handling(b,load*b.Volume(item))+
                    (approach>0?1:0)+(trip>0?1:0)+1;
                (load,gross)=TerminalLot(orders,content.Terminal,load,request,o.Map.TradeWindowTicks);
                if (load==0) options.Exclude("HaulOutput","NoOrderAtArrival",l);
            }
            if (load>0)
            {
                var take=At(here,l.Output.Position,Transfer(l.Output,bag,item,load));
                options.Add(l,"HaulOutput",l.Full || pressure?"NoOutputSpace":"FundedDemand",item,available,stock,Receipt(gross),0,
                    approach+trip+Flow.Handling(b,load*b.Volume(item))+o.Map.TradeWindowTicks,10,
                    l.Output.Position==content.Terminal ? take : [..take,new(ActionKind.MoveTo,Target:content.Terminal)],weight:pressure?2*weight:weight);
            }
        }
        if (o.Retail is not {} market || !b.Settings.TradeEnabled) return;
        if (b.Memory.Market!=null)
        {
            if (stock>0 && b.Memory.Enterprise==null) ShopPolicy.Offer(b,options,l,item,stock,price);
            return;
        }
        foreach (var shop in o.Buildings.Where(x=>x.Kind==BuildingKind.Shop))
        {
            var mine=market.Offers.Where(x=>x.Shelf.Shop==shop.Id.Value).ToArray();
            var listing=mine.FirstOrDefault(x=>x.Shelf.Item==item);
            long local=market.Demand.Where(d=>d.Buyer!=b.Actor && d.Item==item).Sum(d=>d.Funded)
                +(market.Residents.IsDefault ? 0 : market.Residents.Where(x=>x.ItemId==item).Sum(x=>x.Quantity));
            if (local<=0)
            {
                options.Market("OpenShelf",item,listing==null?"NoDemand":"NoDemandListed");
                continue;
            }
            options.Market("OpenShelf",item,listing!=null?"Listed":mine.Length<market.Slots(shop.Level)?"FreeSlot":"NoSlot");
            long ask=b.Base(item)*b.Settings.SellPriceBasisPoints/10000;
            if (listing==null && mine.Length<market.Slots(shop.Level))
                options.Add(l,"OpenShelf","LocalDemand",item,local,stock,ask*Math.Min(stock,local),0,1,20,
                    [new(ActionKind.SetShelf,Building:shop.Id,ItemId:item,Enabled:true,UnitPriceMinor:ask)]);
            if (listing is not { Shelf.Open:true }) continue;
            var store=b.Store(shop.InputId);
            long q=Math.Min(Math.Min(b.Room(store,item),local-listing.Units),inBag>0 ? inBag : Math.Min(stock,b.Room(bag,item)));
            if (q<=0)
            {
                options.Market("StockShelf",item,listing.Units>=local?"Covered":"NoRoom");
                continue;
            }
            GameAction[] collect=inBag>0 ? [] : At(here,l.Output.Position,Transfer(l.Output,bag,item,q));
            var from=inBag>0 ? here : l.Output.Position;
            options.Add(l,"StockShelf","LocalDemand",item,local,listing.Units,q*listing.Shelf.Price,0,
                b.Travel(here,from)+b.Travel(from,store.Position),15,[..collect,..At(from,store.Position,Transfer(bag,store,item,q))],weight:weight);
        }
    }
}

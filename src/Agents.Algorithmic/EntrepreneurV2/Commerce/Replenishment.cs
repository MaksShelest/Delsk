using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal sealed record ShelfLot(ControllerInventory Store,string Item,long Quantity,long Price,GameAction? Publish);

internal static class Replenishment
{
    internal static ShelfLot? Lot(Business b,string item,long available,long volume,long detour,long basis)
    {
        var m=b.Memory.Market!;
        if (!b.Settings.TradeEnabled || m.Style=="off" || m.Active?.Item==item || m.Companion?.Item==item || b.O.Retail is not {} market ||
            b.O.ProvincialProgram is {Status:"Open",NextStep:"sell"} ||
            b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is not {} shop ||
            b.Memory.Trade?.Find(item) is not {Proven:true} trace || trace.Price<=0) return null;
        var listing=market.Offers.FirstOrDefault(x=>x.Shelf.Shop==shop.Id.Value && x.Shelf.Item==item);
        if (listing==null && market.Offers.Count(x=>x.Shelf.Shop==shop.Id.Value)>=TradeRules.Slots(shop.Level)) return null;
        var store=b.Store(shop.InputId);
        long price=Math.Min(trace.Price,Math.Max(b.Base(item),trace.Revenue/trace.Units));
        long lot=trace.Target(m.Window,b.Settings.BatchQuantity)-Free(store,item);
        if (b.Forecast!=null)
        {
            var forecast=b.Outlook(item);
            long lead=detour+b.CrisisTicks;
            long target=forecast.Target(b.Tick+detour,lead,b.Forecast.Interval,b.Settings.BatchQuantity,Free(store,item));
            if (forecast.Ceiling>0)
            {
                price=OpportunityPolicy.Ask(b.Base(item),forecast.Ceiling,forecast.Confidence,
                    forecast.Competitors,trace.Price,0,Free(store,item));
                lot=target;
            }
        }
        long q=Math.Min(Math.Min(lot,available),Math.Min(volume/b.Volume(item),b.Room(store,item)));
        long risk=Math.Max(1,b.Base(item));
        q=Math.Min(q,ShopPolicy.Budget(b)/risk);
        if (q<=0 || detour>=b.CrisisTicks || price<=0) return null;
        long gross=price*q;
        long holding=q*risk*Math.Min(m.Window,trace.BetweenSales+trace.Offered)/Math.Max(1,b.O.Economics?.EnterpriseSupply?.InvestmentHorizonTicks??24000);
        long receipt=(gross-Economics.Tax(b,gross))*trace.Sales/(trace.Sales+1);
        long opportunity=OwnerCost.Estimate(b,detour+Flow.Handling(b,q*b.Volume(item)));
        if (b.Memory.Enterprise!=null)
        {
            // Непроданная часть остаётся активом. Вероятность относится к чистой
            // марже, стоимость хранения и задержка относятся ко всей перевозке.
            long expected=(gross-Economics.Tax(b,gross)-basis*q)*trace.Sales/(trace.Sales+1);
            if (expected<=holding+opportunity) return null;
        }
        else if (receipt<=basis*q+holding+opportunity) return null;
        GameAction? publish=listing is {Shelf.Open:true} && listing.Shelf.Price==price ? null :
            new(ActionKind.SetShelf,Building:shop.Id,ItemId:item,Enabled:true,UnitPriceMinor:price);
        return new(store,item,q,price,publish);
    }

    internal static void Generate(Business b,Options options)
    {
        var trade=b.Memory.Trade!;
        if (b.Tick<trade.NextRestock || !b.Settings.TradeEnabled || b.O.Retail==null) return;
        trade.NextRestock=b.Tick+b.Settings.DecisionIntervalTicks;
        var shop=b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop);
        if (shop==null)
        {
            if (b.Tick<trade.NextShop) return;
            trade.NextShop=b.Tick+b.CrisisTicks;
            foreach (var l in b.Lines.Where(l=>l.Margin>0 && l.Paid>0))
            {
                if (Operations.Builder(b).TradingAccess(b.O,l.Plant,l.Recipe,b.Cash-Investment.WorkingCapital(b)) is not {} candidate)
                    continue;
                options.Add(l,"BuildShop","MarketAccess",l.Product,1,l.Paid,l.Margin,0,b.CrisisTicks,0,
                    [..candidate.Steps.Select(s=>s.Action)]);
                break;
            }
            return;
        }
        if (b.O.OwnDeliveryContracts.Any(d=>d.Supplier.Value==b.Actor && d.ClosedTick==null)) return;
        foreach (var trace in trade.Goods.Where(x=>x.Proven).OrderByDescending(x=>x.LastSold).Take(b.Depth))
        {
            string item=trace.Item;
            if (b.Forecast!=null && b.Lines.Any(x=>x.Product==item)) continue;
            if (trace.Target(b.Memory.Market!.Window,b.Settings.BatchQuantity)<=trace.Shelf) continue;
            var l=b.Lines.FirstOrDefault(x=>x.Product==item)??b.Lines.First();
            var allocation=InventoryPolicy.Evaluate(b,item);
            long free=allocation.Free;
            if (allocation.Safety>0 && trace.SupplyPrice>0 && trace.LastDemand+b.CrisisTicks>=b.Tick &&
                b.O.Retail.Offers.Any(x=>x.Seller!=b.Actor && x.Shelf.Item==item && x.CanOrder>=allocation.Safety &&
                    x.Shelf.Price<=trace.SupplyPrice && b.Travel(x.Position,l.Input.Position)<Flow.Remaining(l)))
            {
                long shortage=Math.Max(0,l.Margin)/Math.Max(1,allocation.Safety);
                free=allocation.Liquid(trace.Price-Economics.Tax(b,trace.Price),trace.SupplyPrice,shortage);
            }
            var stock=b.O.Inventories.Where(i=>i.Id==l.Output.Id || i.Id==l.Input.Id || i.Id==b.Bag.Id)
                .OrderByDescending(i=>Free(i,item)).First();
            long have=Math.Min(free,Free(stock,item));
            if (b.Memory.Enterprise!=null) have=Math.Min(have,Assortment.FreeStock(b,stock,item));
            if (have<=0)
            {
                // Регулярно оплаченный ресурс можно заготовить заранее. Запасы
                // действующего производства остаются на месте.
                if (b.Lines.Any(x=>x.Product==item || x.Recipe.Uses(item) &&
                    Free(x.Input,item)<x.Recipe.Ingredients.First(i=>i.ItemId==item).Quantity)) continue;
                if (Broker.Sources(b,item,shop.Position).FirstOrDefault() is not {} site) continue;
                long travel=b.Travel(b.O.Participant.Position,site.Position)+b.Travel(site.Position,shop.Position);
                long available=site.Stock-site.Reserved;
                long volume=b.Bag.Capacity-b.Bag.OccupiedVolume-b.Bag.ReservedCapacity;
                if (Lot(b,item,available,volume,travel,0) is not {} gathered) continue;
                long ticks=travel+gathered.Quantity*b.O.Map.HarvestTicksPerUnit+
                    Flow.Handling(b,gathered.Quantity*b.Volume(item));
                long gross=gathered.Quantity*gathered.Price;
                long net=(gross-Economics.Tax(b,gross))*trace.Sales/(trace.Sales+1);
                long cost=OwnerCost.Estimate(b,ticks);
                if (cost>=net) continue;
                List<GameAction> harvest=[];
                if (gathered.Publish!=null) harvest.Add(gathered.Publish);
                harvest.AddRange(At(b.O.Participant.Position,site.Position,new(ActionKind.Harvest,ItemId:item,Quantity:gathered.Quantity)));
                harvest.AddRange(At(site.Position,shop.Position,Transfer(b.Bag,gathered.Store,item,gathered.Quantity)));
                options.Add(l,"StockAhead","PaidDemand",item,gathered.Quantity,0,net,cost,ticks,0,[..harvest],weight:b.Settings.CashWeight);
                continue;
            }
            long time=b.Travel(b.O.Participant.Position,stock.Position)+b.Travel(stock.Position,shop.Position);
            long basis=Math.Max(b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0,
                l.Product==item?Flow.Ceil(l.BatchCost+l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)),l.Recipe.OutputQuantity):0);
            if (b.Memory.Enterprise!=null)
            {
                if (b.Memory.Enterprise.Evidence.Find(x=>x.Item==item) is {Misses:>0} old && old.At>=trace.LastSold) continue;
                long production=l.Product==item ? Flow.Ceil(l.BatchCost+l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId))-
                    Economics.Tax(b,l.Price*l.Recipe.OutputQuantity),l.Recipe.OutputQuantity):b.Base(item)*8/10;
                long export=b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0;
                basis=Math.Max(production,export-Economics.Tax(b,export));
            }
            long space=stock.Id==b.Bag.Id?have*b.Volume(item):b.Bag.Capacity-b.Bag.OccupiedVolume-b.Bag.ReservedCapacity;
            if (Lot(b,item,have,space,time,basis) is not {} lot) continue;
            List<GameAction> steps=[];
            if (lot.Publish!=null) steps.Add(lot.Publish);
            if (stock.Id!=b.Bag.Id) steps.AddRange(At(b.O.Participant.Position,stock.Position,Transfer(stock,b.Bag,item,lot.Quantity)));
            steps.AddRange(At(stock.Position,shop.Position,Transfer(b.Bag,lot.Store,item,lot.Quantity)));
            // Lot уже проверил чистый эффект после налога, риска и хранения.
            // Сравниваем выручку за время владельца на той же базе, что у вывоза.
            long sales=lot.Price*lot.Quantity;
            long value=b.Memory.Enterprise==null?sales:
                basis*lot.Quantity+(sales-Economics.Tax(b,sales))*trace.Sales/(trace.Sales+1);
            options.Add(l,"StockAhead","PaidDemand",item,lot.Quantity,have,value,basis*lot.Quantity,
                time+2*Flow.Handling(b,lot.Quantity*b.Volume(item)),0,[..steps],weight:b.Settings.CashWeight);
        }
    }
}

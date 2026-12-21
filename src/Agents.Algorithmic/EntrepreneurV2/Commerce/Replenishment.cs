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
        if (!b.Settings.TradeEnabled || m.Style=="off" || m.Active!=null || b.O.Retail is not {} market ||
            b.O.ProvincialProgram is {Status:"Open",NextStep:"sell"} ||
            b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is not {} shop ||
            b.Memory.Trade?.Find(item) is not {Proven:true} trace || trace.Price<=0) return null;
        var listing=market.Offers.FirstOrDefault(x=>x.Shelf.Shop==shop.Id.Value && x.Shelf.Item==item);
        if (listing==null && market.Offers.Count(x=>x.Shelf.Shop==shop.Id.Value)>=TradeRules.Slots(shop.Level)) return null;
        var store=b.Store(shop.InputId);
        long price=Math.Min(trace.Price,Math.Max(b.Base(item),trace.Revenue/trace.Units));
        long lot=trace.Target(m.Window,b.Settings.BatchQuantity)-Free(store,item);
        long q=Math.Min(Math.Min(lot,available),Math.Min(volume/b.Volume(item),b.Room(store,item)));
        long risk=Math.Max(1,b.Base(item));
        q=Math.Min(q,ShopPolicy.Budget(b)/risk);
        if (q<=0 || detour>=b.CrisisTicks || price<=0) return null;
        long gross=price*q;
        long holding=q*risk*Math.Min(m.Window,trace.BetweenSales+trace.Offered)/Math.Max(1,b.O.Economics?.EnterpriseSupply?.InvestmentHorizonTicks??24000);
        long receipt=(gross-Economics.Tax(b,gross))*trace.Sales/(trace.Sales+1);
        if (receipt<=basis*q+holding+OwnerCost.Estimate(b,detour+Flow.Handling(b,q*b.Volume(item)))) return null;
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
        if (b.Memory.Market!.Active!=null || b.O.OwnDeliveryContracts.Any(d=>d.Supplier.Value==b.Actor && d.ClosedTick==null)) return;
        foreach (var trace in trade.Goods.Where(x=>x.Proven).OrderByDescending(x=>x.LastSold).Take(b.Depth))
        {
            string item=trace.Item;
            if (trace.Target(b.Memory.Market.Window,b.Settings.BatchQuantity)<=trace.Shelf) continue;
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
            if (have<=0) continue;
            long time=b.Travel(b.O.Participant.Position,stock.Position)+b.Travel(stock.Position,shop.Position);
            long basis=Math.Max(b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0,
                l.Product==item?Flow.Ceil(l.BatchCost+l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)),l.Recipe.OutputQuantity):0);
            long space=stock.Id==b.Bag.Id?have*b.Volume(item):b.Bag.Capacity-b.Bag.OccupiedVolume-b.Bag.ReservedCapacity;
            if (Lot(b,item,have,space,time,basis) is not {} lot) continue;
            List<GameAction> steps=[];
            if (lot.Publish!=null) steps.Add(lot.Publish);
            if (stock.Id!=b.Bag.Id) steps.AddRange(At(b.O.Participant.Position,stock.Position,Transfer(stock,b.Bag,item,lot.Quantity)));
            steps.AddRange(At(stock.Position,shop.Position,Transfer(b.Bag,lot.Store,item,lot.Quantity)));
            options.Add(l,"StockAhead","PaidDemand",item,lot.Quantity,have,lot.Price*lot.Quantity,basis*lot.Quantity,
                time+2*Flow.Handling(b,lot.Quantity*b.Volume(item)),0,[..steps],weight:b.Settings.CashWeight);
        }
    }
}

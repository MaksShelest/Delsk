using Simulation.Core;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

// Один пересмотр точки на весь бизнес. Используются только собственные остатки,
// подтверждённые платежи и ограниченное окно публичного потребления.
internal static class ShopDevelopment
{
    internal static long Surplus(Business b,string item,long available)
    {
        if (available==0) return 0;
        var service=b.O.Retail!.Service;
        long keep=service.IsDefault ? 0 : service.SelectMany(s=>s.Parts).Where(p=>p.Item==item)
            .Sum(p=>Math.Max(0,p.Due+1-p.Stock));
        if (item=="box" && b.O.Economics?.Industry?.Packaging==true)
            keep+=b.Lines.Count(l=>l.Workshop.Enabled);
        if (b.Plan is {Kit:>0} plan && plan.Component==item) keep+=plan.KitUnits;
        return Math.Max(0,available-keep);
    }

    internal static bool Replaceable(Business b,Listing listing)
    {
        string item=listing.Shelf.Item;
        var memory=b.Memory.Market!;
        if (memory.Active?.Item==item || memory.Companion?.Item==item) return false;
        var row=b.Memory.Trade!.Find(item);
        if (row?.LastSold>0 && b.Tick-row.LastSold<memory.Window) return false;
        if (listing.Units==0)
            return !b.O.Retail!.Routes.Any(r=>!r.Finishing && !r.Paused && r.Plan.Stops.Any(s=>
                s.Actions.Any(a=>!a.Load && a.Item==item && b.O.Buildings.Any(x=>
                    x.Id.Value==listing.Shelf.Shop && x.InputId.Value==a.Inventory))));
        return row!=null && row.Offered>=memory.Window/2;
    }

    internal static void Relist(Business b,Options options,ControllerBuilding shop)
    {
        var market=b.O.Retail!;
        var store=b.Store(shop.InputId);
        var shelves=market.Offers.Where(x=>x.Shelf.Shop==shop.Id.Value).ToArray();
        if (shelves.Length>=market.Slots(shop.Level)) return;
        foreach (var s in store.Stock)
        {
            string item=s.ItemId;
            if (s.Quantity<=s.Reserved || shelves.Any(x=>x.Shelf.Item==item) ||
                b.Memory.Avoid("relist:"+item,b.Tick)) continue;
            var evidence=b.Memory.Enterprise!.Evidence.Find(x=>x.Item==item);
            var view=b.Outlook(item);
            long available=Free(store,item);
            long qty=Math.Min(available,view.Volume(b.Tick));
            if (qty<=0 || view.Ceiling<=0 || Surplus(b,item,InventoryPolicy.Evaluate(b,item,available).Free)<available)
                continue;
            long ask=OpportunityPolicy.Ask(b.Base(item),view.Ceiling,view.Confidence,view.Competitors,
                evidence?.Price??0,evidence?.Misses??0,available);
            if (evidence is {Misses:>0} && evidence.Rationale(b.Tick,ask,0,view.Competitors,qty,
                b.Memory.Market!.Window,b.Memory.Market.Pause)==null) continue;
            options.Add(null,"Relist","StoredGoods",item,qty,available,qty*ask*view.Confidence/100,0,1,0,
                [new(ActionKind.SetShelf,Building:shop.Id,ItemId:item,Enabled:true,UnitPriceMinor:ask)],"relist:"+item);
        }
    }

    internal static void Review(Business b)
    {
        if (!b.Settings.TradeEnabled || b.Memory.Market?.Style=="off" || b.O.Retail is not {} market ||
            b.O.Economics?.Industry is not {} industry || b.Lines.Length==0) return;
        var forecast=b.Forecast!;
        var portfolio=b.Portfolio!;
        long funds=b.Cash-Investment.WorkingCapital(b);
        long horizon=industry.ShopPaybackTicks;
        foreach (var shop in b.O.Buildings.Where(x=>x.Kind==BuildingKind.Shop))
        {
            var next=b.O.BuildingTypes.First(t=>t.Id==shop.TypeId).Levels.FirstOrDefault(x=>x.Level==shop.Level+1);
            var shelves=market.Offers.Where(x=>x.Shelf.Shop==shop.Id.Value).ToArray();
            int slots=market.Slots(shop.Level);
            long cost=next==null ? 0 : next.PriceMinor+next.Materials.Sum(i=>i.Quantity*(b.O.ProductionContent?.Rules.Imports
                .FirstOrDefault(p=>p.ItemId==i.ItemId)?.UnitPriceMinor??b.Base(i.ItemId)));
            bool rotate=shelves.Any(x=>Replaceable(b,x));
            var store=b.Store(shop.InputId);
            var sources=b.Lines.Select(x=>x.Output).Concat(b.O.Buildings.Where(x=>x.Kind==BuildingKind.Warehouse)
                .Select(x=>b.Store(x.InputId))).Append(store).DistinctBy(x=>x.Id);
            Proposal? best=null;
            foreach (var source in sources)
            foreach (var stock in Candidates(b,source,portfolio.ShopForecast))
            {
                string item=stock.ItemId;
                long free=Assortment.FreeStock(b,source,item);
                var line=b.Lines.FirstOrDefault(x=>x.Output.Id==source.Id)??b.Lines[0];
                var current=b.Lines.FirstOrDefault(x=>x.Product==item && x.Output.Id==source.Id);
                var outlook=b.Outlook(item);
                var observed=forecast.Windows.Find(x=>x.Item==item);
                long demand=outlook.Volume(b.Tick);
                long batches=current==null ? 0 : b.Plan!.Activity.FirstOrDefault(x=>x.Id==current.Workshop.Id)?.Recent??0;
                long future=portfolio.ShopForecast && current is {Full:false} && current.Workshop.Enabled &&
                    current.Stalled<b.CrisisTicks && current.Margin>0 && batches>=2 ?
                    Surplus(b,item,current.Recipe.OutputQuantity) : 0;
                long lot=source.Id==store.Id ? free : Math.Min(Math.Max(free,future),Math.Min(b.Bag.Capacity/b.Volume(item),
                    Math.Max(b.Room(store,item),((next?.InputCapacity??0)-store.OccupiedVolume-store.ReservedCapacity)/b.Volume(item))));
                long price=OpportunityPolicy.Ask(b.Base(item),outlook.Ceiling,outlook.Confidence,outlook.Competitors,0,0,0);
                long export=b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0;
                long unit=OpportunityPolicy.Reproduction(b,line,item);
                long margin=price-Economics.Tax(b,price)-Math.Max(unit,export);
                long distance=source.Id==store.Id ? 0 : b.Travel(source.Position,store.Position);
                long periods=RepeatPeriods(horizon,forecast.Interval,observed?.Evidence??0);
                long waves=Flow.Ceil(periods,forecast.Settings.HorizonPeriods);
                long projected=outlook.City*waves+outlook.Business;
                projected=Math.Max(demand,projected);
                long output=portfolio.ShopForecast ? future : current?.Recipe.OutputQuantity??0;
                long units=Math.Min(projected,free+Math.Min(batches,periods)*output);
                long travel=lot<=0?0:Flow.Ceil(units,lot)*distance+2*Flow.Handling(b,units*b.Volume(item));
                if(portfolio.ShopForecast && lot>0)
                {
                    if(source.Id==store.Id) travel=0;
                    else travel+=Math.Max(0,Flow.Ceil(units,lot)-1)*distance;
                }
                long gain=units*margin-b.TimeCost(travel);
                int risk=(int)Math.Clamp(100-outlook.Confidence,15,90);
                string reason=shelves.Any(x=>x.Shelf.Item==item) ? "Listed" : free==0 && future==0 ? "ProductionReserve" :
                    slots>shelves.Length ? "FreeSlot" : next==null ? "MaxLevel" :
                    rotate ? "Rotate" : demand==0 || periods<2 ? "NoRepeat" :
                    lot<=0 || distance>=1000000 ? "NoRoom" : funds<cost ? "WorkingReserve" :
                    gain*(100-risk)<=100*cost ? "Payback" : "Feasible";
                portfolio.Report?.Invoke(new(b.Tick,b.Actor,"ShopReview",reason=="Feasible"?"candidate":"declined",
                    reason,line.Id,item,new {Shop=shop.Id.Value,shop.Level,Slots=slots,Occupied=shelves.Length,
                        Stock=stock.Quantity,Free=free,CurrentRecipe=current!=null,Demand=demand,Periods=periods,
                        Price=price,Units=units,Margin=margin,Travel=travel,Cost=cost,Funds=funds,Gain=gain,Risk=risk},true));
                if(portfolio.ShopForecast && !shelves.Any(x=>x.Shelf.Item==item) && projected>0)
                    portfolio.Report?.Invoke(new(b.Tick,b.Actor,"ShopReturn","compared",reason,line.Id,item,
                        new {Shop=shop.Id.Value,FutureBatch=future,Export=export,Production=unit,OwnerMinor=b.TimeCost(travel),
                            Net=gain*(100-risk)/100-cost,Payback=gain>0 ? (long?)Flow.Ceil(cost*horizon*100,gain*(100-risk)):null,
                            Rotate=rotate,Horizon=horizon},true));
                if (reason=="Feasible" && (best==null || gain*(100-risk)>best.Benefit*(100-best.Risk)))
                    best=new(line.Id,"UpgradeShop",item,"",shop.Position,cost,gain,horizon,risk);
            }
            if (best!=null && b.Memory.Proposals.Count<32) b.Memory.Proposals.Add(best);
        }
    }

    private static IEnumerable<(string ItemId,long Quantity)> Candidates(Business b,ControllerInventory source,bool forecast)
    {
        foreach(var stock in source.Stock) yield return (stock.ItemId,stock.Quantity);
        if(!forecast) yield break;
        // Один и тот же товар разных цехов претендует на одну полку.
        foreach(var product in b.Lines.Where(l=>l.Output.Id==source.Id).Select(l=>l.Product).Distinct())
            if(!source.Stock.Any(s=>s.ItemId==product)) yield return (product,0);
    }

    internal static long RepeatPeriods(long horizon,long interval,int evidence) =>
        Math.Min(horizon/Math.Max(1,interval),Math.Max(1,evidence));
}

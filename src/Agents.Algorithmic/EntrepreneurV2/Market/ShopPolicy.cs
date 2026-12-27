using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static class ShopPolicy
{
    internal static (long Qty,long Price) Demand(Business b,string item)
    {
        if (b.Forecast!=null)
        {
            var forecast=b.Outlook(item);
            return (forecast.Volume(b.Tick),forecast.Ceiling);
        }
        var m=b.O.Retail!;
        var buyer=m.Demand.Where(d=>d.Item==item && d.Buyer!=b.Actor && d.Funded>0)
            .OrderByDescending(d=>d.Ceiling).ThenBy(d=>d.Buyer).FirstOrDefault();
        var city=m.Residents.IsDefault ? null : m.Residents.FirstOrDefault(x=>x.ItemId==item);
        if (city!=null && buyer!=null) b.Memory.Audit?.Invoke(b.Actor,"Demand",item,"MultipleChannels");
        if (city!=null && (buyer==null || city.Quantity*city.UnitPriceMinor>=buyer.Funded*buyer.Ceiling))
            return (city.Quantity,city.UnitPriceMinor);
        return (buyer?.Funded??0,buyer?.Ceiling??0);
    }

    internal static Outlet? Outlet(Business b,Line l,string item,long load,long ready)
    {
        if (b.O.Retail==null || !b.Settings.TradeEnabled ||
            b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is not {} shop) return null;
        if (b.Forecast!=null)
        {
            var forecast=b.Outlook(item);
            long travel=ready+b.Travel(l.Output.Position,shop.Position)+2*Flow.Handling(b,load*b.Volume(item));
            long units=Math.Min(Math.Min(load,b.Room(b.Store(shop.InputId),item)),forecast.Volume(b.Tick+travel));
            if (units<=0) return null;
            long ask=OpportunityPolicy.Ask(b.Base(item),forecast.Ceiling,forecast.Confidence,forecast.Competitors,0,0,0);
            return new(units,units*ask*forecast.Confidence/100,travel+b.Forecast.Interval/2,forecast.IsBusiness);
        }
        var (qty,price)=Demand(b,item);
        if (b.Memory.Trade?.Find(item) is {Proven:true} trace && trace.Price>0)
        {
            long extra=InventoryPolicy.ExtraDemand(b,item,load,price);
            if (extra>qty) (qty,price)=(extra,trace.Price);
        }
        long q=Math.Min(qty,Math.Min(load,b.Room(b.Store(shop.InputId),item)));
        if (q<=0) return null;
        long at=ready+b.Travel(l.Output.Position,shop.Position)+2*Flow.Handling(b,q*b.Volume(item))+50;
        b.Memory.Audit?.Invoke(b.Actor,"Outlet",item,price>b.Base(item)?"Capped":"Uncapped");
        return new(q,q*Math.Min(price,b.Base(item)),at);
    }

    internal static long Budget(Business b)
    {
        var memory=b.Memory.Market!;
        long working=b.Lines.Sum(l=>l.BatchCost+l.Recipe.Ingredients.Sum(i=>
            Math.Max(0,i.Quantity-Free(l.Input,i.ItemId))*b.Base(i.ItemId)));
        long available=b.Cash-b.Reserve-working;
        if (available<=0 || memory.Style=="off") return 0;
        bool automated=b.O.Retail!.Routes.Any(r=>!r.Paused && r.DeliveredVolume>0);
        return available*memory.Exposure/(automated?80:100);
    }

    internal static void Offer(Business b,Options options,Line l,string item,long stock,long export,RetailCandidate? candidate=null)
    {
        var m=b.O.Retail!;
        var memory=b.Memory.Market!;
        if (memory.Active!=null || b.Preparing(l) || b.O.ProvincialProgram is {Status:"Open",NextStep:"sell"}) return;
        var prior=memory.Last(item,b.Tick);
        var (qty,ceiling)=Demand(b,item);
        bool regular=prior is {Failures:0} && b.Tick-prior.At<2*memory.Window;
        bool testPrice=!regular && memory.Style!="off" && b.Tick>=memory.NextTrial &&
            !m.Residents.IsDefault && m.Residents.Any(x=>x.ItemId==item && x.Quantity>0) && prior==null;
        bool trial=(qty==0 || testPrice) && !regular;
        if (candidate!=null)
        {
            regular=candidate.Reason=="RepeatSales" && prior!=null;
            trial=!regular && memory.Style!="off" && (qty==0 || prior==null);
            if (memory.Style=="off" && qty==0) return;
        }
        if (candidate==null && trial && (memory.Style=="off" || b.Tick<memory.NextTrial || l.Blocker=="NoBoxes" ||
            prior is {Failures:>0} && b.Tick-prior.At<memory.Pause*prior.Failures))
        { options.Market("OpenShelf",item,"NoDemand"); return; }
        if (!trial && prior is {Failures:>0} && b.Tick-prior.At<60) return;
        if (b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is not {} shop) return;
        var mine=m.Offers.Where(x=>x.Shelf.Shop==shop.Id.Value).ToArray();
        var listing=mine.FirstOrDefault(x=>x.Shelf.Item==item);
        if (listing is {Units:>0} || listing==null && mine.Length>=m.Slots(shop.Level))
        {
            string cause=listing==null?"NoSlot":"Covered";
            options.Assess(l,"StockShelf",item,cause,demand:qty,export:export);
            options.Market("OpenShelf",item,cause);
            return;
        }

        var store=b.Store(shop.InputId);
        long basis=b.Base(item);
        long ask=regular?Math.Min(basis*115/100,prior!.Price+Math.Max(1,prior.Price/20)):basis;
        if (trial && prior==null) ask=Math.Max(ask,basis*110/100);
        if (ceiling>0 && !testPrice) ask=Math.Min(ceiling,Math.Max(ask,(basis+ceiling)/2));
        if (candidate!=null) ask=candidate.Price;
        if (ask<=0 || ask<export) { options.Assess(l,"StockShelf",item,"BetterExport",demand:qty,price:ask,export:export); options.Market("OpenShelf",item,"BetterExport"); return; }
        long unitCost=Math.Max(export-Economics.Tax(b,export),l.Product==item ?
            Flow.Ceil(l.BatchCost,l.Recipe.OutputQuantity) : basis*80/100);
        if (candidate!=null && l.Product==item)
        {
            long inputs=l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
            unitCost=Math.Max(unitCost,Flow.Ceil(l.BatchCost+inputs-Economics.Tax(b,l.Price*l.Recipe.OutputQuantity),l.Recipe.OutputQuantity));
        }
        long limit=trial?Budget(b):Math.Max(0,b.Cash-Math.Min(b.Reserve,l.BatchCost));
        long lot=regular?Math.Max(qty,Math.Min(prior!.Sold*2,b.Settings.BatchQuantity)):qty;
        if (trial) lot=Math.Max(1,b.Settings.BatchQuantity*memory.Exposure/24);
        if (testPrice) lot=Math.Min(qty,lot);
        if (trial && candidate!=null && b.O.Economics?.Industry?.City!=null &&
            !m.Residents.IsDefault && m.Residents.Any(x=>x.ItemId==item && x.Quantity>0))
        {
            // Мелкая проба дешёвого товара не покрывает время пути. Верхние
            // границы по свободному запасу, объёму, спросу и кассе остаются.
            lot=Math.Max(lot,Math.Min(qty,b.Settings.BatchQuantity));
        }
        long free=stock-b.Lines.Where(x=>x.Recipe.Uses(item)).Sum(x=>x.Recipe.Ingredients
            .Where(i=>i.ItemId==item).Sum(i=>Math.Max(0,i.Quantity-Free(x.Input,item))));
        if (candidate!=null)
        {
            free=stock;
            if (trial)
            {
                long minimum=1;
                // При узкой марже одиночная единица не покрывает время разгрузки.
                long margin=ask-Economics.Tax(b,ask)-unitCost;
                if (margin>0 && l.Product==item)
                    minimum=Flow.Ceil(b.Travel(candidate.Source.Position,store.Position)+2*Flow.Handling(b,b.Volume(item)),margin);
                lot=Math.Min(lot,Math.Max(minimum,1+candidate.Interest));
            }
            if (regular) lot=Math.Min(lot,Math.Max(1,b.Settings.BatchQuantity));
        }
        long q=Math.Min(lot,Math.Min(free,Math.Min(b.Room(store,item),b.Room(b.Bag,item))));
        q=Math.Min(q,limit/Math.Max(1,Math.Max(basis,unitCost)));
        if (q<=0) { options.Assess(l,"StockShelf",item,limit<basis?"Reserve":"NoRoom",demand:qty,price:ask); options.Market("StockShelf",item,limit<basis?"Reserve":"NoRoom"); return; }
        var here=b.O.Participant.Position;
        var source=candidate?.Source??l.Output;
        long time=b.Travel(here,source.Position)+b.Travel(source.Position,store.Position)+2*Flow.Handling(b,q*b.Volume(item))+1;
        long information=0;
        if (candidate!=null && trial)
        {
            var priorEvidence=b.Memory.Enterprise!.Evidence.Find(x=>x.Item==item);
            if (candidate.Reason=="LargerLot" && q<=(priorEvidence?.LastLot??0)) return;
            long misses=priorEvidence?.Misses??0;
            long potential=Math.Max(0,ask-Economics.Tax(b,ask)-unitCost)*Math.Min(b.Settings.BatchQuantity,2+candidate.Interest);
            information=Math.Min(limit/5,potential/(1+misses));
            if (l.Margin>0 && l.Buyers>l.Held && Flow.Remaining(l)<time && l.Workshop.Enabled &&
                l.Recipe.Ingredients.Any(i=>Free(l.Input,i.ItemId)<i.Quantity))
                information=Math.Max(0,information-OwnerCost.Estimate(b,time));
        }
        if (b.Memory.OpportunityObserver!=null)
        {
            long tax=Economics.Tax(b,q*ask);
            long margin=q*ask-tax+information-q*unitCost-time;
            string rejection=time>memory.Window/2 ? "TooLate" : margin<=0 ? "LowMargin" :
                trial && time+q*basis>limit ? "TrialBudget" : trial && l.Full && export>0 ? "FullExport" : "";
            options.Assess(l,trial?"Trial":"StockShelf",item,rejection,regular?"History":"Spot",qty,q,ask,export,
                unitCost,tax,time,time,margin,capital:q*basis);
            if (trial && l.Full && export>0) b.Memory.Audit?.Invoke(b.Actor,"Guard",item,"FullExport");
            if (trial && time+q*basis>limit) b.Memory.Audit?.Invoke(b.Actor,"Guard",item,"TrialBudget");
        }
        if (time>memory.Window/2 || q*ask-Economics.Tax(b,q*ask)+information<=q*unitCost+time ||
            trial && (time+q*basis>limit || l.Full && export>0))
        { options.Market("StockShelf",item,"OpportunityCost"); return; }
        List<GameAction> steps=[];
        if (listing==null || !listing.Shelf.Open || listing.Shelf.Price!=ask)
            steps.Add(new(ActionKind.SetShelf,Building:shop.Id,ItemId:item,Enabled:true,UnitPriceMinor:ask));
        // Везём оба груза за один выход. После выгрузки цена и наличие столичного заказа
        // проверяются заново. Полка получает ровно одобренную партию.
        long other=Math.Max(0,Math.Min(Math.Min(free,b.Room(b.Bag,item))-q,
            b.Orders(item).Sum(x=>x.RemainingQuantity)-Free(b.Bag,item)));
        if (source.Id!=l.Output.Id) other=0;
        steps.AddRange(At(here,source.Position,Transfer(source,b.Bag,item,q+other)));
        steps.AddRange(At(source.Position,store.Position,Transfer(b.Bag,store,item,q)));
        // Риск относится к дополнительному доходу. Себестоимость остатка при отсутствии продажи не списывается.
        int risk=trial?Math.Max(20,50-memory.Exposure*2):regular?5:12;
        // Вывоз оценивается по валовой выручке за время владельца. Сравниваем
        // те же величины после проверки маржи, без повторного вычитания экспорта.
        long net=(q*ask-Economics.Tax(b,q*ask)-time)*(100-risk)/100;
        string reason=candidate!=null && trial?candidate.Reason:trial?"TestDemand":regular?"RepeatSales":"FundedDemand";
        options.Add(l,trial?"Trial":"StockShelf",reason,
            item,q,limit,q*unitCost+net,q*unitCost,time,0,[..steps],weight:b.Settings.CashWeight);
    }

    internal static void Review(Business b,Options options)
    {
        if (b.O.Retail is not {} m || !b.Settings.TradeEnabled) return;
        var memory=b.Memory.Market!;
        foreach (var x in m.Offers.Where(x=>x.Seller==b.Actor))
        {
            var s=x.Shelf;
            if (b.Memory.Trade?.Find(s.Item) is {Proven:true} trace && trace.Offered<memory.Window &&
                trace.Target(memory.Window,b.Settings.BatchQuantity)>0 && memory.Active==null &&
                memory.Companion?.Item!=s.Item) continue;
            var active=memory.Active?.Item==s.Item?memory.Active:memory.Companion;
            bool expired=active is {Stocked:>0} running && running.Shop==s.Shop &&
                running.Item==s.Item && b.Tick-running.Stocked>=memory.Window;
            if (!expired && active is {} a && s.Shop==a.Shop && s.Item==a.Item)
            {
                if (a.Stocked==0 || a.Discounted || b.Tick-a.Stocked<memory.Window/2 || x.Sold>a.SoldBefore) continue;
                long price=Math.Max(a.UnitCost*104/100+1,s.Price*95/100);
                if (price<s.Price)
                    options.Add(null,"Reprice","SlowSales",s.Item,x.Units,x.Units,price*x.Units,0,1,0,
                        [new(ActionKind.SetShelf,Building:new(s.Shop),ItemId:s.Item,Enabled:true,UnitPriceMinor:price)]);
                continue;
            }
            var last=memory.Last(s.Item,b.Tick);
            if (!expired && last is {Failures:0} && b.Tick-last.At<memory.Window && x.Units==0) continue;
            long released=expired && b.Memory.Enterprise!=null ? Assortment.Release(b,x) : 0;
            if (b.Portfolio?.ReviewRetail==true && !expired && !ShopDevelopment.Replaceable(b,x)) continue;
            Withdraw(b,options,x,released>0?"Rotate":"EndWindow",released);
        }
    }

    internal static void Withdraw(Business b,Options options,Listing x,string reason,long benefit)
    {
        var s=x.Shelf;
        var shop=b.O.Buildings.Single(f=>f.Id.Value==s.Shop);
        var store=b.Store(shop.InputId);
        long q=Math.Min(Free(store,s.Item),b.Room(b.Bag,s.Item));
        if (b.O.Retail!.Development?.FlexibleRotation == true) q=0;
        else if (q<x.Units) return;
        var close=new GameAction(ActionKind.SetShelf,Building:shop.Id,ItemId:s.Item);
        var here=b.O.Participant.Position;
        GameAction[] steps=q>0?[close,..At(here,store.Position,Transfer(store,b.Bag,s.Item,q))]:[close];
        options.Add(null,"Withdraw",reason,s.Item,q,q,benefit+b.Base(s.Item)*Math.Max(1,q),0,
            q>0?b.Travel(here,store.Position)+Flow.Handling(b,q*b.Volume(s.Item)):1,0,steps);
    }
}

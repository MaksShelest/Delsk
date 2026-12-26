using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal readonly record struct SaleComparison(long Gross,long Tax,long Alternative,long Holding,long Time,long Gain);

// На решение о сбыте влияет только разница будущих поступлений. Затраты
// воспроизводства проверяются отдельно при выборе следующей партии.
internal static class OpportunityPolicy
{
    internal static long Ask(long basis,long ceiling,long confidence,long rivals,long last,long misses,long shelf)
    {
        if (ceiling<=0) return 0;
        long anchor=Math.Min(basis,ceiling);
        long share=Math.Clamp(confidence-5*rivals-2*Math.Min(10,shelf),25,90);
        long price=anchor+(ceiling-anchor)*share/100;
        if (last>0 && misses>0) price=Math.Min(price,last*9/10);
        if (last>0 && misses==0 && Math.Abs(price-last)*20<last) price=last;
        return Math.Clamp(price,1,ceiling);
    }

    internal static SaleComparison Compare(IndustrialRules? policy,int carry,bool business,long q,long price,
        long export,long alternativeTime,long time,long basis,long delay,long horizon,long confidence)
    {
        long gross=q*price;
        long tax=policy?.TaxOn(gross,carry,business).Tax??0;
        long alternative=Math.Max(0,export-(policy?.TaxOn(export,carry).Tax??0)-alternativeTime);
        long holding=Flow.Ceil(q*basis*delay,horizon);
        // Непроданный остаток не исчезает. Риск потери возможности вывоза
        // относится к сроку замораживания и обесценению отложенного запаса.
        long risk=(100-confidence)*Math.Max(alternative,q*basis)/1000;
        long gain=(gross-tax-alternative)*confidence/100-time-holding-risk;
        return new(gross,tax,alternative,holding,time,gain);
    }

    internal static long Reproduction(Business b,Line l,string item)
    {
        if (l.Product!=item) return b.Base(item);
        var r=l.Recipe;
        long input=r.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
        return Flow.Ceil(l.BatchCost+input-Economics.Tax(b,l.Price*r.OutputQuantity),r.OutputQuantity);
    }

    internal static long Extension(Business b,Line l,ControllerBuildingType type,ControllerBuildingLevel next,
        long horizon,long funds)
    {
        if (funds<=0 || horizon<=next.ConstructionTicks) return 0;
        var forecast=b.Forecast!;
        var previous=type.Levels.Where(x=>x.Level<=l.Plant.Level).SelectMany(x=>x.UnlockedRecipes).ToHashSet();
        long best=0;
        foreach (var id in next.UnlockedRecipes.Where(x=>!previous.Contains(x)).Take(b.Depth))
        {
            var r=b.O.Map.Recipes.First(x=>x.Id==id);
            if (!r.Uses(l.Product) || r.MinimumStaff>l.Workshop.Staff+b.O.Unemployed ||
                !r.Ingredients.All(i=>i.ItemId==l.Product || Flow.CanObtain(b,i.ItemId))) continue;
            var market=b.Outlook(r.OutputItem);
            if (market.City<=0 || market.Confidence<forecast.Settings.ConfidencePercent) continue;
            long volumes=market.City*market.Confidence/(100);
            long batches=Math.Min((horizon-next.ConstructionTicks)/r.FullStaffTicks,
                volumes*horizon/(forecast.Interval*forecast.Settings.HorizonPeriods*r.OutputQuantity));
            long inputs=0;
            foreach (var p in r.Ingredients)
            {
                long landed=p.ItemId==l.Product ? Math.Max(l.Price,OpportunityPolicy.Reproduction(b,l,l.Product)) :
                    b.O.ProductionContent?.Rules.Imports.FirstOrDefault(x=>x.ItemId==p.ItemId)?.UnitPriceMinor??b.Base(p.ItemId);
                inputs+=landed*p.Quantity;
            }
            long gross=r.OutputQuantity*Ask(b.Base(r.OutputItem),market.Ceiling,market.Confidence,market.Competitors,0,0,0);
            long cost=b.Expense(r,b.Settings.BaseWageMinor,next.Level,gross/r.OutputQuantity)+inputs;
            if (cost>funds) continue;
            long diversion=Math.Max(0,l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)));
            long lost=diversion*(next.ConstructionTicks+2*b.Settings.DecisionIntervalTicks)/Flow.Cycle(l);
            best=Math.Max(best,batches*(gross-cost)-lost);
        }
        return best;
    }

    internal static long Export(Business b,string item,long units,long arrival)
    {
        long gross=0;
        foreach (var bid in b.Orders(item).Take(12))
        {
            if (bid.ExpiresAtTick<=b.Tick+arrival || bid.CutoffTick<=b.Tick+arrival) continue;
            long q=Math.Min(units,Math.Max(0,bid.RemainingQuantity-bid.RequestedQuantity));
            gross+=q*bid.UnitPriceMinor;
            units-=q;
            if (units==0) break;
        }
        return gross;
    }

    // Короткая заготовка по повторным оплатам или обеспеченному запросу.
    // Доступ к месторождению и физические действия те же, что для снабжения.
    internal static void Gather(Business b,Options options,ControllerBuilding shop)
    {
        var forecast=b.Forecast!;
        var candidates=forecast.Windows.Where(x=>x.Evidence>=2).Select(x=>x.Item)
            .Concat(b.O.Retail!.Demand.Where(x=>x.Buyer!=b.Actor && x.Funded>0).Select(x=>x.Item))
            .Distinct().Where(x=>b.Outlook(x).Confidence>=forecast.Settings.ConfidencePercent)
            .OrderByDescending(x=>b.Outlook(x).Volume(b.Tick)*b.Outlook(x).Ceiling);
        int examined=0;
        foreach (var item in candidates)
        {
            if (b.Lines.Any(x=>x.Product==item || x.Recipe.Uses(item) && !x.InProcess &&
                Free(x.Input,item)<x.Recipe.Ingredients.First(i=>i.ItemId==item).Quantity) ||
                b.Memory.Trade!.Find(item)?.Proven==true || Broker.Sources(b,item,shop.Position).FirstOrDefault() is not {} site)
                continue;
            Offer(b,options,b.Lines[0],b.Bag,item,site.Stock-site.Reserved,shop,site);
            if (++examined>=b.Depth) break;
        }
    }

    // Объявление о покупке из накоплений не входит в историю регулярной корзины.
    // Это не оплаченный заказ. До проверки на полке учитываем только конкурирующую
    // долю одного окна, без суммирования с уже известным срочным спросом.
    internal static MarketOutlook Announced(MarketOutlook forecast,CityPolicy policy,long tick,string item,
        System.Collections.Immutable.ImmutableArray<CityOrder> notices)
    {
        long left=policy.DurablePeriod-tick%policy.DurablePeriod;
        if (left>policy.DurableWait || notices.IsDefaultOrEmpty ||
            !policy.Durables.Any(x=>x.Item==item)) return forecast;
        var offer=notices.LastOrDefault(x=>!x.Municipal && x.ItemId==item);
        if (offer is not {Quantity:>0,UnitPriceMinor:>0}) return forecast;
        long share=Flow.Ceil(offer.Quantity,1+forecast.Competitors);
        if (share<=forecast.Spot) return forecast;
        return forecast with {Spot=share,Deadline=tick+left-1,
            Ceiling=forecast.Ceiling>0 ? Math.Min(forecast.Ceiling,offer.UnitPriceMinor) : offer.UnitPriceMinor,
            Confidence=Math.Max(forecast.Confidence,50),Source="SavingsNotice"};
    }

    internal static void Offer(Business b,Options options,Line l,ControllerInventory source,string item,long free,
        ControllerBuilding shop,ResourceSiteView? site=null)
    {
        var memory=b.Memory.Market!;
        if (memory.Style=="off" || b.Preparing(l) || b.O.ProvincialProgram is {Status:"Open",NextStep:"sell"}) return;
        var outlook=b.Outlook(item);
        var market=b.O.Retail!;
        if (b.Industry!=null && b.Memory.Trade?.AnnouncedRetail==true && site==null &&
            source.Id==l.Output.Id && b.O.Economics?.Industry?.City?.Policy is {} policy)
            outlook=Announced(outlook,policy,b.Tick,item,market.Residents);
        var own=market.Offers.Where(x=>x.Shelf.Shop==shop.Id.Value).ToArray();
        var listing=own.FirstOrDefault(x=>x.Shelf.Item==item);
        long shelf=listing?.Units??0;
        var store=b.Store(shop.InputId);
        long capacity=Math.Min(b.Room(store,item),b.Room(b.Bag,item));
        long lot=Math.Min(free,Math.Min(capacity,b.Settings.BatchQuantity));
        var trace=b.Memory.Trade!.Find(item);
        var evidence=b.Memory.Enterprise!.Evidence.Find(x=>x.Item==item);
        bool regular=outlook.OwnRate>0 || trace?.Proven==true && trace.Offered<memory.Window;
        string goal=shelf>0 ? "StockAhead" : regular ? "StockShelf" : "Trial";
        long basis=b.Base(item), production=site==null ? Reproduction(b,l,item) : 0;
        long ask=Ask(basis,outlook.Ceiling,outlook.Confidence,outlook.Competitors,
            evidence?.Price??trace?.Price??0,evidence?.Misses??0,shelf);
        long export=b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0;
        long available=outlook.Volume(b.Tick);
        void Reject(string why) => options.Assess(l,goal,item,why,outlook.Source,available,price:ask,export:export,
            production:production,confidence:outlook.Confidence);
        if (available==0 && outlook.OwnRate==0) { Reject("NoDemand"); return; }
        Listing? replace=null;
        long displaced=0;
        bool full=listing==null && own.Length>=TradeRules.Slots(shop.Level);
        if (full && outlook.Source=="SavingsNotice" && store.ReservedCapacity==0)
        {
            // До объявления полка могла приносить выручку. Учитываем её возможное
            // пополнение до следующего расчёта, защищаем маршрут и любой остаток.
            long period=outlook.Deadline-b.Tick+1;
            foreach (var incumbent in own)
            {
                string x=incumbent.Shelf.Item;
                if (incumbent.Units!=0 || incumbent.PaidVolume!=0 || incumbent.Shelf.Target!=null ||
                    store.Stock.Any(s=>s.ItemId==x && s.Quantity>0) ||
                    market.Routes.Any(r=>r.Plan.Stops.Any(s=>s.Actions.Any(a=>
                        !a.Load && a.Inventory==store.Id.Value && a.Item==x)))) continue;
                long units=b.Outlook(x).Target(b.Tick,period,b.Forecast!.Interval,b.Settings.BatchQuantity,0);
                long forgone=units*incumbent.Shelf.Price;
                if (replace!=null && displaced<=forgone) continue;
                replace=incumbent;
                displaced=forgone;
            }
        }
        if (full && replace==null)
        {
            Assortment.Rotate(b,options,shop.Id.Value,item,available);
            Reject("NoSlot");
            return;
        }
        if (lot<=0 || ask<=0) { Reject("NoRoom"); return; }
        if (evidence is {Misses:>0} old && old.Rationale(b.Tick,ask,trace?.LastBuyer??0,outlook.Competitors,
                available,memory.Window,memory.Pause)==null)
        { Reject("NoNewEvidence"); return; }
        long budget=regular ? Math.Max(0,b.Cash-Investment.WorkingCapital(b)) : ShopPolicy.Budget(b);
        long risk=Math.Max(production,basis);
        // Пробная выкладка уже изготовленного товара не требует второй закупки.
        // Можно рискнуть одной штукой при сохранённом оборотном капитале.
        if (outlook.Source=="SavingsNotice" && budget<risk && b.Cash>Investment.WorkingCapital(b))
            lot=Math.Min(lot,1);
        else lot=Math.Min(lot,budget/Math.Max(1,risk));
        if (lot<=0) { Reject("Reserve"); return; }
        if (!regular && outlook.Confidence<b.Forecast!.Settings.ConfidencePercent)
            lot=Math.Min(lot,Math.Max(1,b.Settings.BatchQuantity*memory.Exposure/50));
        var origin=site?.Position??source.Position;
        long here=b.Travel(b.O.Participant.Position,origin);
        long leg=b.Travel(origin,store.Position);
        long Load(long units)=>site==null ? Flow.Handling(b,units*b.Volume(item)) : units*b.O.Map.HarvestTicksPerUnit;
        long Time(long units) => here+leg+Load(units)+Flow.Handling(b,units*b.Volume(item))+
            b.Settings.DecisionIntervalTicks*(replace==null?1:2);
        long lead=Time(lot);
        if (lead>memory.Window/2) { Reject("TooLate"); return; }
        long q=outlook.Target(b.Tick+lead,lead+b.CrisisTicks,b.Forecast!.Interval,
            Math.Min(b.Settings.BatchQuantity,capacity+shelf),shelf);
        q=Math.Min(q,lot);
        if (q<=0) { Reject(shelf>0?"Covered":"Deadline"); return; }
        long time=Time(q);
        var port=b.O.ProductionContent!;
        long direct=here+Load(q)+b.Travel(origin,port.Terminal)+b.O.Map.TradeWindowTicks;
        long gross=Export(b,item,q,direct-b.O.Map.TradeWindowTicks);
        long opportunity=Math.Max(time,OwnerCost.Estimate(b,time));
        long avoided=gross==0 ? 0 : Math.Max(direct,OwnerCost.Estimate(b,direct));
        long confidence=outlook.Confidence;
        if (outlook.Spot>0 && b.Tick+time>outlook.Deadline && outlook.OwnRate==0)
            confidence=Math.Min(confidence,50+5*(b.Forecast.Windows.Find(x=>x.Item==item)?.Evidence??0));
        long wait=outlook.Spot>0 && b.Tick+time<=outlook.Deadline ? time : time+b.Forecast.Interval;
        var quote=Compare(b.O.Economics?.Industry,market.TaxCarry,outlook.IsBusiness,q,ask,gross,
            avoided,opportunity,basis,wait,b.O.Economics?.EnterpriseSupply?.InvestmentHorizonTicks??24000,confidence);
        string reason=quote.Gain>displaced ? "" : quote.Gain>0 ? "KeepShelf" :
            quote.Gross-quote.Tax<=quote.Alternative ? "BetterExport" :
            quote.Gross-quote.Tax<=opportunity ? "DeliveryCost" : "LowMargin";
        options.Assess(l,goal,item,reason,outlook.Source,available,q,ask,export,production,quote.Tax,time,
            quote.Alternative+opportunity+displaced,quote.Gain-displaced,confidence,q*risk);
        if (reason!="") return;
        List<GameAction> steps=[];
        if (replace!=null) steps.Add(new(ActionKind.SetShelf,Building:shop.Id,ItemId:replace.Shelf.Item));
        if (listing==null || !listing.Shelf.Open || listing.Shelf.Price!=ask)
            steps.Add(new(ActionKind.SetShelf,Building:shop.Id,ItemId:item,Enabled:true,UnitPriceMinor:ask));
        // Попутный остаток допускается только сверх защищённого запаса и спроса полки.
        long other=source.Id==l.Output.Id && gross>0 ?
            Math.Max(0,Math.Min(Math.Min(free,b.Room(b.Bag,item))-q,b.Orders(item).Sum(x=>x.RemainingQuantity)-Free(b.Bag,item))) : 0;
        var take=site==null ? Transfer(source,b.Bag,item,q+other) : new GameAction(ActionKind.Harvest,ItemId:item,Quantity:q);
        steps.AddRange(At(b.O.Participant.Position,origin,take));
        steps.AddRange(At(origin,store.Position,Transfer(b.Bag,store,item,q)));
        long expected=(quote.Gross-quote.Tax)*confidence/100-quote.Holding-displaced;
        // Options ранжирует поступление за занятый такт. Цена замещения нужна
        // памяти продаж, поэтому передаём её симметрично в обеих частях сметы.
        options.Add(l,goal,outlook.Source,item,q,budget,expected+production*q,production*q,
            time,0,[..steps],weight:b.Settings.CashWeight);
    }
}

using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

// Цены в сотых долях монеты. Договор даёт право отбора, источником наличия
// остаётся двустороннее наблюдение. Новых прав на склад у покупателя нет.
internal static class LocalTrade
{
    internal static long TimeCost(long ticks) => Flow.Ceil(ticks*1000,60);

    internal static long Surplus(Business b,ControllerInventory store,string item,long free)
    {
        if(free<=0)return 0;
        long protect=0;
        foreach(var l in b.Lines.Where(l=>l.Workshop.Enabled && !l.Full && l.Buyers>l.Held && l.Recipe.Uses(item)))
        {
            long batch=l.Recipe.Ingredients.First(i=>i.ItemId==item).Quantity;
            long value=l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
            if(value<=0)continue;
            long horizon=Flow.Ceil(2*b.Travel(store.Position,l.Input.Position)+b.Settings.WageReviewTicks,Flow.Cycle(l));
            long target=batch*Math.Min(horizon,Flow.Ceil(l.Buyers-l.Held,l.Recipe.OutputQuantity));
            protect+=Math.Max(0,target-(l.Input.Id==store.Id?0:Free(l.Input,item)));
        }
        // Предложение не резервирует выпуск. На короткое время оставляем одну
        // исполнимую партию и не берём её для собственной витрины.
        if(b.O.Retail!.Wholesale.Any(w=>w.Order.Seller==b.Actor && w.Order.Item==item &&
           w.Order.Status is "Offered" or "Active" && b.Tick-w.Order.Start<b.CrisisTicks &&
           b.Lines.Any(l=>l.Id==w.Order.Plant && store.Id==l.Output.Id)))
            protect+=Math.Min(free,b.Settings.BatchQuantity);
        return Math.Max(0,free-protect);
    }

    internal static long Exportable(Business b,Line l,string item,long stock)
    {
        if(stock==0)return 0;
        if (b.Plan is {Kit:>0} plan && plan.Component==item) stock=Math.Max(0,stock-plan.KitUnits);
        long free=Surplus(b,l.Output,item,stock);
        var m=b.O.Retail!;
        var listing=m.Offers.FirstOrDefault(x=>x.Seller==b.Actor && x.Shelf.Item==item && x.Shelf.Open);
        if(listing==null || l.Full || listing.Units>0 || b.Cash<b.Reserve)return free;
        long external=b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0;
        long demand=m.Residents.Where(x=>x.ItemId==item && x.UnitPriceMinor>=listing.Shelf.Price).Sum(x=>x.Quantity);
        if(listing.Shelf.Price<=external || demand==0 || b.Room(b.Store(b.O.Buildings.First(x=>x.Id.Value==listing.Shelf.Shop).InputId),item)==0)
            return free;
        return Math.Max(0,free-Math.Min(demand,b.Settings.BatchQuantity));
    }

    internal static long Cost(Business b,Line line)
    {
        long inputs=line.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
        long gross=line.Recipe.OutputQuantity*line.Price;
        return Flow.Ceil(line.BatchCost-Economics.Tax(b,gross)+inputs,line.Recipe.OutputQuantity);
    }

    internal static void Review(Business b,Options options)
    {
        var m=b.O.Retail!;
        if (b.Plan!=null) WholesalePlanning.Review(b,options);
        if (b.Portfolio?.PickupPolicy=="bid-v1") PickupNegotiation.Respond(b,options);
        if(b.Stage>=2)PickupRoutes.Retire(b,options);
        if(b.Stage>=3)StockControl.Review(b,options);
        foreach(var need in m.Demand.Where(d=>d.Buyer!=b.Actor && d.Quantity>0 && d.Funded>0))
        {
            var l=b.Lines.FirstOrDefault(x=>x.Product==need.Item && !b.Preparing(x));
            if(l==null || m.Wholesale.Any(w=>w.Order.Buyer==need.Buyer && w.Order.Item==need.Item &&
                (w.Order.Status is "Offered" or "Active" || b.Tick-w.Order.Start<b.CrisisTicks)))continue;
            long free=Free(l.Output,l.Product);
            long batch=l.Recipe.OutputQuantity;
            if (b.Plan!=null) free=Surplus(b,l.Output,l.Product,free);
            if(free<1 || need.Funded<Math.Min(2,batch) || need.Quantity<2 && l.Workshop.CompletedBatches<2)continue;
            long price=Math.Min(need.Ceiling,b.Base(need.Item));
            long best=b.Orders(need.Item).FirstOrDefault()?.UnitPriceMinor??0;
            long shelf=m.Offers.FirstOrDefault(x=>x.Seller==b.Actor && x.Shelf.Item==need.Item && x.Shelf.Open)?.Shelf.Price??0;
            long minimum=Economics.Ask(b,Cost(b,l),1);
            // Прямой отпуск исключает собственный подвоз. Проверяем альтернативу сбыта.
            long q=Math.Min(free,need.Funded);
            long avoided=b.TradeTime(b.Travel(l.Output.Position,b.O.ProductionContent!.Terminal)+Flow.Handling(b,q*b.Volume(l.Product)));
            if(b.Cooperative && best>0)
            {
                var alternative=b.Orders(need.Item).First();
                long export=Math.Min(q,Math.Max(0,alternative.RemainingQuantity-alternative.RequestedQuantity));
                long gross=best*export;
                best=Economics.Ask(b,gross-Economics.Tax(b,gross),q);
            }
            bool bulk=false;
            if ((b.Stable || b.Balanced) && q>=2*batch)
            {
                long reference=shelf>0 ? Math.Min(shelf,b.Base(need.Item)) : b.Base(need.Item);
                long competing=m.Demand.Where(d=>d.Item==l.Product && d.Buyer!=b.Actor && d.Buyer!=need.Buyer &&
                    d.Funded>0).Select(d=>Math.Min(reference,d.Ceiling)*Math.Min(q,d.Funded)/q).DefaultIfEmpty().Max();
                long floor=Math.Max(minimum+1,Math.Max(competing,best-avoided/q));
                long saving=avoided+(l.Full ? l.BatchCost : 0);
                long discounted=WholesalePlanning.BulkPrice(reference,need.Ceiling,floor,q,batch,saving);
                if (discounted>0) { price=discounted; bulk=true; }
                else if (price<floor || price<reference)
                {
                    if (b.Tick>=b.Portfolio!.NextDiscount)
                    {
                        b.Portfolio.NextDiscount=b.Tick+b.Living!.StrategyTicks;
                        b.Portfolio.Report?.Invoke(new(b.Tick,b.Actor,"BulkPrice","declined","SellerFloor",l.Id,l.Product,
                            new {q,reference,floor,need.Ceiling,competing,saving,best},true));
                    }
                    continue;
                }
            }
            if(!b.Balanced && !bulk && shelf>0 && q>1 && shelf*95/100>minimum)price=Math.Min(price,shelf*95/100);
            if(price<=minimum || (best-price)*q>avoided && !l.Full)continue;
            long supply=Math.Min(need.Funded*3,free+(l.Workshop.Enabled && l.Workshop.CompletedBatches>0?batch*4:0));
            if (b.Plan!=null)
            {
                // Не обещаем продолжение из неоплаченной заявки. Будущий выпуск
                // ограничен реальным сырьём, доступной сменой и текущей партией.
                long cycles=l.Workshop.Enabled && l.Workshop.Staff>=l.Recipe.MinimumStaff
                    ?l.Recipe.Ingredients.Min(x=>Free(l.Input,x.ItemId)/x.Quantity):0;
                long future=(cycles+(l.InProcess?1:0))*batch;
                supply=Math.Min(supply,free+future);
                if (need.Funded<2 && future==0 || supply<2) continue;
                long floor=Math.Max(minimum+1,best-avoided/q);
                if (floor>price) continue;
                if (!b.Balanced && !bulk) price=Math.Max(floor,price-Math.Min(price-floor,avoided/q));
                else supply=Math.Min(need.Funded,free+future);
            }
            long term=Math.Min(m.Supply!.MaxTerm,Math.Max(2*b.CrisisTicks,Flow.Cycle(l)*Flow.Ceil(supply,batch)*2));
            options.Add(l,"OfferWholesale",b.Portfolio?.PickupPolicy=="bid-v1"?"PickupCounter":bulk?"BulkDiscount":"PublicNeed",l.Product,need.Funded,free,q*(price-minimum),0,1,0,
                [new(ActionKind.OfferWholesale,Building:new(l.Id),ItemId:l.Product,Quantity:supply,UnitPriceMinor:price,
                    Wholesale:new(need.Buyer,bulk?Math.Min(q,Math.Max(2,Math.Min(q/2,b.Bag.Capacity/b.Volume(l.Product)))):b.Plan==null?Math.Min(q,batch):Math.Max(1,Math.Min(q,batch)/2),(int)term))],key:$"offer:{need.Buyer}:{l.Id}:{l.Product}");
        }
        foreach(var n in m.Demand.Where(n=>n.Buyer==b.Actor && !n.Automatic && n.UntilTick==0 &&
            !b.Lines.Any(l=>l.Recipe.Uses(n.Item)) && !m.Service.Any(s=>s.Parts.Any(p=>p.Item==n.Item))))
            options.Add(null,"CancelNeed","RecipeChanged",n.Item,0,0,n.Ceiling,0,1,0,[new(ActionKind.PublishNeed,ItemId:n.Item)]);
    }

    internal static bool Source(Business b,Options options,Line l,ControllerInventory dest,string item,
        long load,long missing,long have,string why,bool urgent,long deadline,Func<long,long> benefit)
    {
        var o=b.O;
        var m=o.Retail!;
        if(o.ProductionContent is not {} port || load<1 || b.Preparing(l))return false;
        if(m.Waiting.Any(r=>r.Item==item) || port.Pickup is {} portId && Free(b.Store(portId),item)>0)return true;
        bool input=l.Recipe.Uses(item) && dest.Id==l.Input.Id;
        bool service=why is "PlantService" or "FleetService";
        if(!input && !service)return false;
        if(m.Routes.Any(r=>!r.Paused && !r.Finishing && r.Plan.Stops.Any(s=>s.Actions.Any(a=>
           a.Item==item && a.Purchase!=null)) && r.State is not ("ContractExpired" or "NoMoney" or "NoDriver" or "AwaitingLot" or "NoStock")))return true;
        long budget=Math.Max(0,b.Cash-Math.Max(l.BatchCost,b.Reserve));
        var quote=port.Rules.Imports.FirstOrDefault(r=>r.ItemId==item);
        long limit=Math.Min(quote?.UnitPriceMinor??b.Base(item)*b.Settings.MaximumBuyPriceBasisPoints/10000,
            (benefit(load)-1)/load);
        bool compare=b.Portfolio?.ComparePrices==true;
        if(compare)limit=Math.Min(b.Base(item)*b.Settings.MaximumBuyPriceBasisPoints/10000,
            Math.Min(budget,(benefit(load)-1)/load));
        if(limit<=0 || budget<limit)return false;
        long trip(Cell site)=>b.Travel(o.Participant.Position,site)+b.Travel(site,dest.Position);
        long idle=input && urgent?Math.Max(0,l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)))/Flow.Cycle(l):0;
        long cost(long ticks)=>b.Cooperative ? Math.Max(b.TradeTime(ticks),idle*Math.Max(0,ticks-deadline)) :
            b.TradeTime(ticks)+idle*Math.Max(0,ticks-deadline);
        long unit=b.Volume(item);
        long alternative=long.MaxValue;
        var site=o.Resources.Where(r=>r.ItemId==item && r.Stock-r.Reserved>=load && Manual(o,r)).MinBy(r=>trip(r.Position));
        if(site!=null)alternative=Flow.Ceil(cost(trip(site.Position)+load*o.Map.HarvestTicksPerUnit+Flow.Handling(b,load*unit)),load);
        if(quote!=null && port.Imports.Any(x=>x.ItemId==item && x.Remaining>=load))
            alternative=Math.Min(alternative,quote.UnitPriceMinor+Flow.Ceil(cost(trip(port.Terminal)+2*Flow.Handling(b,load*unit)),load));
        long outside=alternative;
        if (b.Plan!=null)
        {
            b.Plan.Note("Need");
            foreach (var x in m.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Open && x.Shelf.Item==item && x.Units>0))
            {
                if(compare)continue;
                long n=Math.Min(load,x.Units);
                alternative=Math.Min(alternative,x.Shelf.Price+Flow.Ceil(cost(trip(x.Position)+2*Flow.Handling(b,n*unit)),n));
            }
        }
        long best=alternative;
        (long Id,long Price,long Quantity,long Ticks,Cell At,bool Contract)? source=null;
        void Consider(long id,long price,long stock,long minimum,Cell at,bool contract,long end)
        {
            if(price>limit || b.Memory.Avoid(Options.PathKey(at),b.Tick))return;
            long q=Math.Min(load,Math.Min(stock,budget/price));
            if(q<minimum)return;
            long duration=trip(at)+2*Flow.Handling(b,q*unit);
            if(duration>=1000000 || b.Tick+duration>=end)return;
            long landed=price+Flow.Ceil(cost(duration),q);
            if(compare)
            {
                if(!contract && b.Memory.Market is {} m0 && m0.FailedShop==id && m0.FailedUntil>b.Tick)
                    landed+=Flow.Ceil(b.TradeTime(duration),q);
                b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"PickupCost","compared",
                    landed>best?"HigherCost":benefit(q)<=q*price+b.TradeTime(duration)?"DeliveredCost":"ViableQuote",
                    l.Id,item,new {Supplier=id,Wholesale=contract,Units=q,PriceMinor=price,Ticks=duration,
                        LandedMinor=landed,OutsideMinor=outside==long.MaxValue?(long?)null:outside,
                        Deadline=deadline,BudgetMinor=budget},true));
            }
            if(landed>best || landed==best && source!=null || benefit(q)<=q*price+b.TradeTime(duration))return;
            source=(id,price,q,duration,at,contract);
            best=landed;
        }
        foreach(var v in m.Wholesale.Where(w=>(w.Order.Buyer==b.Actor ||
            (b.Stable || b.Cooperative) && w.Order.Buyer==0 && w.Order.Seller!=b.Actor && w.Order.Status=="Active") &&
            w.Order.Item==item && w.Order.End>b.Tick))
        {
            var w=v.Order;
            if (b.Plan!=null)
            {
                if (!WholesalePlanning.Evaluate(b,l,options,dest,v,missing,have,load,budget,limit,alternative,deadline,idle,benefit))
                    continue;
                if (w.Status=="Active" && b.Plan.Lots.Any(x=>x.Contract==w.Id && x.Outcome=="TruckCandidate")) return true;
            }
            // До подписания известны только условия. Не считаем лимит наличием.
            if(b.Plan==null && w.Status=="Offered" && w.Price<=limit && w.Minimum<=load && w.Minimum*w.Price<=budget)
            {
                long time=trip(w.Position)+2*Flow.Handling(b,w.Minimum*unit)+1;
                if(time<1000000 && b.Tick+time<w.End && w.Price+Flow.Ceil(cost(time),w.Minimum)<=alternative &&
                    benefit(w.Minimum)>w.Price*w.Minimum+b.TradeTime(time))
                    options.Add(l,"AcceptWholesale","ViableQuote",item,missing,have,benefit(w.Minimum),w.Price*w.Minimum,1,0,
                        [new(ActionKind.AcceptWholesale,ContractId:w.Id)],key:"accept:"+w.Id);
            }
            if(w.Status=="Active")Consider(w.Id,w.Price,v.Available,Math.Min(w.Minimum,w.Remaining),w.Position,true,w.End);
        }
        foreach(var x in m.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==item && x.Units>0 && (!compare || x.Shelf.Open)))
            Consider(x.Shelf.Shop,x.Shelf.Price,x.Units,1,x.Position,false,long.MaxValue);
        if(source is {} s)
        {
            if(b.Stage>=2 && PickupRoutes.Purchase(b,options,l,dest,item,missing,have,s.Id,s.Price,s.Quantity,s.At,s.Contract,benefit(s.Quantity),
                b.Plan!=null && s.Contract?m.Wholesale.First(v=>v.Order.Id==s.Id).Order.End:long.MaxValue))return true;
            var buy=s.Contract?new GameAction(ActionKind.CollectWholesale,ContractId:s.Id,Quantity:s.Quantity,ItemId:item):
                new GameAction(ActionKind.BuyGoods,Building:new(s.Id),ItemId:item,Quantity:s.Quantity,UnitPriceMinor:s.Price,Enabled:true);
            options.Add(l,s.Contract?"WholesalePickup":"ShopPickup",why,item,missing,have,benefit(s.Quantity),s.Quantity*s.Price,s.Ticks,0,
                [..At(o.Participant.Position,s.At,buy),..At(s.At,dest.Position,Transfer(b.Bag,dest,item,s.Quantity))],
                key:$"pickup:{s.Id}:{item}",weight:b.Settings.ProductionWeight);
            return true;
        }
        // Публичная потребность без автосписания. Core сам уменьшает остаток по мере поступлений.
        if((input || b.Stage>=3) && missing>0 && limit>=b.Base(item) && !m.Demand.Any(n=>n.Buyer==b.Actor && n.Item==item)
            && (l.Plant.SupplyPlans.IsDefaultOrEmpty || !l.Plant.SupplyPlans.Any(x=>x.ItemId==item)))
        {
            long count=Math.Min(missing,budget/limit);
            long owned=o.Inventories.Sum(i=>i.Stock.Where(s=>s.ItemId==item).Sum(s=>s.Quantity));
            if(count>0 && owned+count<=1000000 && b.Plan!=null)
                WholesalePlanning.StandingNeed(b,options,l,item,count,owned,limit,benefit(count),alternative,deadline);
            else if(count>0 && owned+count<=1000000)
                options.Add(l,"RequestWholesale",why,item,count,have,Math.Min(benefit(count),count*limit),0,1,0,
                    [new(ActionKind.PublishNeed,ItemId:item,Quantity:owned+count,MaximumPriceMinor:limit,WageMinor:b.Reserve)]);
        }
        return false;
    }
}

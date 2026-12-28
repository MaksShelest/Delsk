using Simulation.Core;

namespace Agents.Algorithmic;

internal sealed record SourceOffer(long Shop,long Units,long Price,long Ticks,long Fees,long Penalty)
{
    internal long Delivered=>Price*Units+Ticks+Fees+Penalty;
    internal bool Beats(SourceOffer other)=>(Int128)Delivered*other.Units<(Int128)other.Delivered*Units ||
        (Int128)Delivered*other.Units==(Int128)other.Delivered*Units &&
        (Units>other.Units || Units==other.Units && (Ticks<other.Ticks || Ticks==other.Ticks && Shop<other.Shop));
}

internal static class MarketSourcing
{
    internal static void Compare(Business b,Options options,Line l,ControllerInventory dest,string item,
        long load,long missing,long have,string why,bool urgent,long budget,bool own,Func<long,long> benefit,bool stocked=false,long bestOwn=long.MaxValue,long replacement=0,long deadline=0)
    {
        var o=b.O;
        var memory=b.Memory.Market!;
        var m=o.Retail!;
        var port=o.ProductionContent!;
        var here=o.Participant.Position;
        var rule=port.Rules.Imports.FirstOrDefault(r=>r.ItemId==item);
        long price=rule?.UnitPriceMinor??0;
        var compare=b.Portfolio?.ComparePrices==true ? b.Portfolio : null;
        var hold=m.Demand.FirstOrDefault(n=>n.Buyer==b.Actor && n.UntilTick>0);
        bool waiting=hold?.Item==item;
        bool material=why is "MissingInput" or "Buffer";
        bool project=why is "WorkshopMaterials" or "ExpansionMaterials" or "ShopMaterials";
        long ceiling=material?b.Base(item)*b.Settings.MaximumBuyPriceBasisPoints/10000:
            Math.Max(price,b.Base(item)*b.Settings.MaximumBuyPriceBasisPoints/10000);
        long Allowance(long q)=>project?q*(price>0?price:b.Base(item)):0;
        long profit=l.Margin;
        if (b.Forecast!=null) profit-=l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
        long idle=urgent?Math.Max(0,profit)/Math.Max(1,Flow.Cycle(l)):0;
        SourceOffer? Quote(long shop,long ask,long stock,Cell pickup)
        {
            string goal=shop==0?"BuyImport":"BuyLocal";
            if (ask<=0 || stock<=0 || b.Memory.Avoid(Options.PathKey(pickup),b.Tick) ||
                b.Memory.Avoid($"{goal}:{l.Id}:{item}:{shop}",b.Tick)) return null;
            long q=Math.Min(load,Math.Min(stock,budget/ask));
            if (waiting && shop!=0)
            {
                if (ask>hold!.Ceiling) return null;
                q=Math.Min(load,Math.Min(stock,hold.Funded));
            }
            if (q<=0 || ask>ceiling || benefit(q)+Allowance(q)<=q*ask ||
                material && RecipeMarket.Quote(b,l,l.Recipe,item,ask) is not {Margin:>0})
            {
                options.Assess(l,goal,item,q==0?"Reserve":"DeliveredCost","Input",missing,q,ask,capital:q*ask);
                options.Market(goal,item,q==0?"Reserve":"DeliveredCost");
                return null;
            }
            long ticks=b.Travel(here,pickup)+b.Travel(pickup,dest.Position)+2*Flow.Handling(b,q*b.Volume(item))+b.Settings.DecisionIntervalTicks;
            if (ticks>=1000000) return null;
            long fees=0;
            if (o.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Driver==b.Actor) is {} truck)
            {
                var a=Freight.Quote(b,here,pickup,truck.Model,truck.Vehicle.Id);
                var z=Freight.Quote(b,pickup,dest.Position,truck.Model,truck.Vehicle.Id);
                if (a==null || z==null) return null;
                fees=a.RoadMinor+z.RoadMinor+a.WearMinor+z.WearMinor;
            }
            long risk=shop!=0 && memory.FailedShop==shop && memory.FailedUntil>b.Tick?ticks:0;
            if(b.Cooperative)
            {
                // SourceOffer.Delivered включает Ticks. Заменяем этот член на
                // стоимость личного участия или срыва цикла без второй надбавки.
                long loss=Math.Max(b.TradeTime(ticks),idle*Math.Max(0,ticks-deadline));
                return new(shop,q,ask,ticks,fees,b.TradeTime(risk)+loss-ticks);
            }
            long opportunity=ticks*idle;
            if (b.Forecast!=null) opportunity=Math.Max(opportunity,Math.Max(0,OwnerCost.Estimate(b,ticks)-ticks));
            if(compare!=null)
            {
                opportunity=Math.Max(opportunity,LocalTrade.TimeCost(ticks)-ticks);
                if(risk>0)risk=LocalTrade.TimeCost(ticks);
            }
            return new(shop,q,ask,ticks,fees,risk+opportunity);
        }
        var import=Quote(0,price,port.Imports.FirstOrDefault(i=>i.ItemId==item)?.Remaining??0,port.Terminal);
        SourceOffer? local=null;
        foreach (var x in m.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==item && x.CanOrder>0)
                     .OrderBy(x=>x.Shelf.Price).ThenBy(x=>x.Shelf.Shop).Take(b.Depth))
        {
            options.Market("BuyLocal",item,"Available");
            var offer=Quote(x.Shelf.Shop,x.Shelf.Price,x.CanOrder,x.Position);
            if (offer!=null && (local==null || offer.Beats(local))) local=offer;
        }
        if (local!=null && import!=null)
        {
            memory.Stats.Compared++;
            memory.Stats.LocalDelivered+=Flow.Ceil(local.Delivered,local.Units);
            memory.Stats.ImportDelivered+=Flow.Ceil(import.Delivered,import.Units);
            if (local.Beats(import)) memory.Stats.LocalBetter++;
        }
        var best=local!=null && (import==null || local.Beats(import))?local:import;
        if(compare?.Report!=null)
            compare.Report(new(b.Tick,b.Actor,"Sourcing","candidate",best==null?"Unavailable":
                best.Shop==0?"Import":"Local",l.Id,item,new { Local=local,Import=import,Load=load,
                    BudgetMinor=budget,OwnTicks=bestOwn==long.MaxValue?(long?)null:bestOwn,Stocked=stocked },true));
        if (b.Memory.Commerce!=null && !stocked && (local==null || b.Forecast!=null) && (!waiting || !urgent) &&
            Broker.Request(b,options,l,dest,item,load,missing,have,why,urgent,ceiling,b.Forecast!=null ? best : import,
                q=>benefit(q)+Allowance(q),own) && b.Forecast==null) return;
        if (b.Memory.Enterprise!=null && best!=null && bestOwn!=long.MaxValue)
        {
            long saved=Math.Max(0,bestOwn-best.Ticks);
            long avoided=Math.Max(OwnerCost.Marginal(b,best.Ticks,saved),saved*idle);
            if(compare!=null)
                avoided=Math.Max(avoided,LocalTrade.TimeCost(saved));
            if(b.Cooperative)
                avoided=replacement*best.Units+Math.Max(b.TradeTime(bestOwn),idle*Math.Max(0,bestOwn-deadline))-
                    Math.Max(b.TradeTime(best.Ticks),idle*Math.Max(0,best.Ticks-deadline));
            if (best.Price*best.Units+best.Fees>=avoided)
            {
                options.Exclude("Buy","OwnStockCheaper",l);
                return;
            }
        }
        if (waiting && best is not {Shop:>0})
        {
            if (urgent || own || hold!.Funded==0)
                options.Add(l,"CancelNeed","RevisedSupply",item,missing,have,Math.Max(1,benefit(load)),0,1,0,
                    [new(ActionKind.PublishNeed,ItemId:item)]);
            return;
        }
        // Запрос предшествует срочному импорту только при допустимой стоимости ожидания.
        if (b.Stage==0 && hold==null && !own && !b.Lines.Any(x=>x.Product==item && x.Workshop.Enabled) && local==null && b.Tick>=memory.NextRequest && price>0 &&
            !o.Enterprises.Any(x=>!x.SupplyPlans.IsDefault && x.SupplyPlans.Any(p=>p.ItemId==item)))
        {
            long floor=b.Reserve+b.Lines.Sum(x=>x.BatchCost);
            long ask=Math.Min(ceiling,price-1);
            long q=Math.Min(load,Math.Max(0,b.Cash-floor)/Math.Max(1,ask));
            long wait=urgent?b.Settings.DecisionIntervalTicks:Math.Min(120,memory.Window/3);
            long savings=q*(price-b.Base(item))+(import?.Ticks??0)/2-idle*wait;
            if (q>0 && ask>0 && savings>0 && benefit(q)+Allowance(q)>ask*q &&
                (!material || RecipeMarket.Quote(b,l,l.Recipe,item,Math.Min(ask,b.Base(item))) is {Margin:>0}))
            {
                long owned=o.Inventories.Sum(i=>i.Stock.Where(s=>s.ItemId==item).Sum(s=>s.Quantity));
                options.Add(l,"PublishNeed",why,item,missing,have,Math.Max(1,savings),0,1,0,
                    [new(ActionKind.PublishNeed,ItemId:item,Quantity:owned+q,MaximumPriceMinor:ask,WageMinor:floor,
                        NeedUntilTick:b.Tick+Math.Max(10,wait))],weight:b.Settings.ProductionWeight);
                // Публикация пока лишь один из вариантов. Блокировать повторную закупку
                // можно только после реального резервирования средств в Core.
            }
        }
        if (best==null) { options.Market("BuyLocal",item,"NoOffer"); return; }
        bool external=best.Shop==0;
        var action=external ? new GameAction(ActionKind.BuyImport,ItemId:item,Quantity:best.Units,MaximumPriceMinor:best.Price)
            : new GameAction(ActionKind.BuyGoods,Building:new(best.Shop),ItemId:item,Quantity:best.Units,UnitPriceMinor:best.Price);
        string name=external?"BuyImport":"BuyLocal";
        long expense=best.Price*best.Units;
        if (b.Forecast!=null)
        {
            options.Assess(l,name,item,"","Input",missing,best.Units,best.Price,duration:best.Ticks,
                opportunity:best.Penalty,profit:benefit(best.Units)+Allowance(best.Units)-best.Delivered,
                capital:expense,delivery:best.Fees);
            if (external && local!=null)
                options.Assess(l,"BuyLocal",item,"BetterImport","Input",missing,local.Units,local.Price,
                    duration:local.Ticks,capital:local.Price*local.Units,delivery:local.Fees);
        }
        long covered=waiting && !external?expense:0;
        options.Add(l,name,why,item,missing,have,benefit(best.Units)+Allowance(best.Units)-covered-best.Fees,
            expense-covered,best.Ticks,4,[action],$"{name}:{l.Id}:{item}:{best.Shop}",b.Settings.ProductionWeight);
    }
}

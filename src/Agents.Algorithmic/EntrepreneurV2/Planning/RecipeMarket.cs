using Simulation.Core;

namespace Agents.Algorithmic;

internal readonly record struct Outlet(long Units,long Gross,long PaidAt);
internal readonly record struct SourceCost(string Source,long Cash,long Foregone,long Ticks)
{
    internal long Economic => Cash+Foregone;
}

internal sealed record RecipePlan(RecipeDefinition First,RecipeDefinition Product,long Gross,long Cash,
    long Foregone,long Duration,long Units,string Source)
{
    internal long Margin => Gross-Cash-Foregone;
    internal bool Beats(RecipePlan? prior) => Margin>0 && (prior==null ||
        (Int128)Margin*prior.Duration>(Int128)prior.Margin*Duration);
}

// Одна партия, не более одного предшественника. Остатки без покупателя не монетизируются.
internal static class RecipeMarket
{
    internal static Outlet Sell(Business b,Line l,string item,long count,long ready)
    {
        if (b.O.ProductionContent is not {} port || count<=0) return default;
        long volume=b.Volume(item);
        long load=Math.Min(count,b.Bag.Capacity/volume);
        if (load<=0) return default;
        long arrival=ready+Flow.Handling(b,load*volume)+b.Travel(l.Output.Position,port.Terminal)+1;
        if (arrival>=1000000) return default;
        long at=arrival,remaining=load,gross=0;
        var city=b.O.CityDemand?.Offers.Where(a=>a.ItemId==item && a.Quantity>0).MaxBy(a=>a.UnitPriceMinor);
        long local=city==null?0:Math.Min(load,city.Quantity)*city.UnitPriceMinor;
        foreach (var o in b.Orders(item).Where(x=>x.Position==port.Terminal).Take(12))
        {
            long request=at+1;
            long end=(o.ExpiresAtTick??long.MaxValue)-b.Tick;
            long close=o.CutoffTick is {} cutoff ? cutoff-b.Tick : Math.Min(end,request+b.O.Map.TradeWindowTicks);
            if (request>close || close>end) continue;
            long q=Math.Min(remaining,Math.Max(0,o.RemainingQuantity-o.RequestedQuantity));
            if (q==0) continue;
            gross+=q*o.UnitPriceMinor;
            at=close;
            remaining-=q;
            if (remaining==0) break;
        }
        if (b.Memory.Market!=null && ShopPolicy.Outlet(b,l,item,load,ready) is {} shop && shop.Gross>Math.Max(local,gross))
            return shop;
        if (city!=null && local>gross) return new(Math.Min(load,city.Quantity),local,arrival+1);
        return new(load-remaining,gross,at);
    }

    internal static long Surplus(Business b,ControllerInventory source,string item)
    {
        long keep=b.Lines.Where(x=>x.Input.Id==source.Id).Sum(x=>x.Recipe.Ingredients.Where(m=>m.ItemId==item).Sum(m=>m.Quantity));
        if (b.Lines.Any(x=>x.Service?.Inventory==source.Id.Value)) keep++;
        return Math.Max(0,Business.Free(source,item)-keep);
    }

    internal static SourceCost? Source(Business b,Line l,string item,long count,long? forcedPrice=null)
    {
        long here=Math.Min(count,Business.Free(l.Input,item));
        long q=count-here;
        if (q==0 && forcedPrice==null) return new("Input",0,Alternative(b,l,item,count),0);
        if (forcedPrice!=null) q=count;
        if (q*b.Volume(item)>b.Bag.Capacity) return null;
        long handling=Flow.Handling(b,q*b.Volume(item));
        long Trip(Cell source) => b.Travel(b.O.Participant.Position,source)+b.Travel(source,l.Input.Position)+
            (source==b.O.Participant.Position?0:1)+(source==l.Input.Position?0:1);
        SourceCost? best=null;
        void Offer(SourceCost c)
        {
            if (c.Ticks is <0 or >=1000000 || c.Cash>b.Cash) return;
            if (best==null || c.Economic<best.Value.Economic ||
                c.Economic==best.Value.Economic && c.Ticks<best.Value.Ticks) best=c;
        }
        if (forcedPrice==null)
        {
            foreach (var store in b.O.Inventories.Where(i=>i.Id!=l.Input.Id && i.Id.Value!=l.Service?.Inventory &&
                         Business.Free(i,item)>=q && !b.O.OwnLogistics.Any(t=>t.CargoInventory==i.Id))
                         .OrderBy(i=>AlgorithmicController.Distance(b.O.Map,b.O.Participant.Position,i.Position)).Take(b.Depth))
            {
                if (b.Memory.Avoid(Options.PathKey(store.Position),b.Tick) || Surplus(b,store,item)<q) continue;
                Offer(new("Stock",0,Alternative(b,l,item,q),Trip(store.Position)+(store.Id==b.Bag.Id?1:2)*handling));
            }
            foreach (var site in b.O.Resources.Where(x=>x.ItemId==item && x.Stock-x.Reserved>=q && Execution.Manual(b.O,x))
                         .OrderBy(x=>AlgorithmicController.Distance(b.O.Map,l.Input.Position,x.Position)).Take(b.Depth))
                if (!b.Memory.Avoid(Options.PathKey(site.Position),b.Tick))
                    Offer(new("Harvest",0,0,Trip(site.Position)+q*b.O.Map.HarvestTicksPerUnit+1+handling));
        }
        if (b.Settings.TradeEnabled)
        {
            void Buy(string source,long price,long stock,Cell pickup)
            {
                if (price<=0 || stock<q || forcedPrice!=null && price!=forcedPrice ||
                    b.Memory.Avoid(Options.PathKey(pickup),b.Tick)) return;
                Offer(new(source,q*price,0,Trip(pickup)+2*handling+b.Settings.DecisionIntervalTicks));
            }
            if (b.O.Retail is {} retail)
                foreach (var s in retail.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==item && x.CanOrder>0)
                             .OrderBy(x=>x.Shelf.Price).ThenBy(x=>x.Shelf.Shop).Take(b.Depth))
                    Buy("Market",s.Shelf.Price,s.CanOrder,s.Position);
            if (b.O.ProductionContent is {} port && port.Rules.Imports.FirstOrDefault(x=>x.ItemId==item) is {} rule)
                Buy("Import",rule.UnitPriceMinor,port.Imports.FirstOrDefault(x=>x.ItemId==item)?.Remaining??0,port.Terminal);
        }
        if (best is {} result && here>0 && forcedPrice==null)
            return result with { Foregone=result.Foregone+Alternative(b,l,item,here) };
        return best;
    }

    private static long Alternative(Business b,Line l,string item,long q)
    {
        long sale=Sell(b,l,item,q,0).Gross;
        return sale-Economics.Tax(b,sale);
    }

    internal static RecipePlan? Quote(Business b,Line l,RecipeDefinition recipe,string? force=null,long price=0,
        RecipePlan? precursor=null)
    {
        if (b.Room(l.Output,recipe.OutputItem)<recipe.OutputQuantity) return null;
        long cash=0,foregone=0,time=0;
        string source="";
        bool change=recipe.Id!=l.Recipe.Id;
        if (change) time+=2*b.Settings.DecisionIntervalTicks;
        foreach (var part in recipe.Ingredients)
        {
            if (precursor!=null && precursor.Product.OutputItem==part.ItemId)
            {
                if (precursor.Product.OutputQuantity<part.Quantity ||
                    b.Room(l.Output,recipe.OutputItem)*b.Volume(recipe.OutputItem)<
                        recipe.OutputQuantity*b.Volume(recipe.OutputItem)+
                        (precursor.Product.OutputQuantity-part.Quantity)*b.Volume(part.ItemId)) return null;
                // Считаем полную смету предшественника вместо ценника входа. Прямую продажу
                // той же партии сравниваем отдельной строкой. Нет выручки за остаток впрок.
                cash+=precursor.Cash-Economics.Tax(b,precursor.Gross);
                foregone+=precursor.Foregone;
                time+=precursor.Duration+2*Flow.Handling(b,part.Quantity*b.Volume(part.ItemId))+2*b.Settings.DecisionIntervalTicks;
                source="Produce";
                continue;
            }
            if (Source(b,l,part.ItemId,part.Quantity,force==part.ItemId?price:null) is not {} supply) return null;
            cash+=supply.Cash;
            foregone+=supply.Foregone;
            time+=supply.Ticks;
            if (source!="Produce") source=supply.Source;
        }
        long wage=l.Group?.WageMinor??b.Settings.BaseWageMinor;
        long cycle=recipe.FullStaffTicks;
        long staff=recipe.RequiredStaff;
        if (l.Workshop.Staff>=recipe.MinimumStaff && b.O.Economics?.Workshops is {} rules)
        {
            staff=Math.Min(staff,l.Workshop.Staff);
            cycle=Flow.Ceil(cycle*100,Math.Max(1,rules.Productivity((int)staff,recipe)*(l.Service?.Efficiency??100)/100));
        }
        var sale=Sell(b,l,recipe.OutputItem,recipe.OutputQuantity,time+cycle);
        var quote=Economics.Quote(b,recipe,wage,l.Plant.Level,sale.Gross,cash,0,time);
        long cost=quote.Cost-quote.Processing+Economics.Payroll(b,wage,staff,cycle)+recipe.EnergyPerBatchMinor;
        long duration=Math.Max(sale.PaidAt,time+cycle);
        return new(precursor?.First??recipe,recipe,sale.Gross,cost,foregone,Math.Max(1,duration),sale.Units,source);
    }

    internal static bool Affordable(Business b,Line l,string item,long price)
    {
        var actual=Quote(b,l,l.Recipe,item,price);
        return actual is {Margin:>0} && actual.Cash<=b.Cash &&
            (Source(b,l,item,l.Recipe.Ingredients.First(x=>x.ItemId==item).Quantity) is not {} best ||
             best.Economic>=price*l.Recipe.Ingredients.First(x=>x.ItemId==item).Quantity);
    }

    internal static void Choose(Business b,Options options,Line l,ControllerBuilding plant,ControllerBuildingType type)
    {
        var content=b.O.ProductionContent;
        int version=content?.Technologies.FirstOrDefault(x=>x.Workshop==l.Workshop.Id)?.Version??1;
        var recipes=type.Levels.Where(x=>x.Level<=plant.Level).SelectMany(x=>x.UnlockedRecipes).Distinct()
            .Where(id=>(content?.Rules.Versions.FirstOrDefault(x=>x.RecipeId==id)?.Version??1)<=version)
            .Select(id=>b.O.Map.Recipes.First(r=>r.Id==id)).ToArray();
        var current=Quote(b,l,l.Recipe);
        var best=current;
        var direct=recipes.Select(r=>r.Id==l.Recipe.Id?current:Quote(b,l,r)).OfType<RecipePlan>().ToArray();
        foreach (var plan in direct)
            if (plan.Beats(best)) best=plan;
        foreach (var pre in direct)
        foreach (var r in recipes.Where(r=>r.Uses(pre.Product.OutputItem)))
        {
            var chain=Quote(b,l,r,precursor:pre);
            if (chain!=null && chain.Beats(best)) best=chain;
        }
        if (best is not {Margin:>0})
        {
            options.Exclude("SelectRecipe","AwaitProfitableDemand",l);
            return;
        }
        if (best.First.Id==l.Recipe.Id) return;
        if (b.Room(l.Output,best.First.OutputItem)<best.First.OutputQuantity) return;
        List<GameAction> steps=[];
        if (l.Workshop.Enabled) steps.Add(new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Enabled:false));
        steps.Add(new(ActionKind.SetRecipe,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,RecipeId:best.First.Id));
        steps.Add(new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Enabled:true));
        options.Add(l,"SelectRecipe","DeliveredReturn",best.First.OutputItem,best.First.OutputQuantity,best.Units,
            best.Gross-best.Foregone,best.Cash,steps.Count,0,[..steps],weight:b.Settings.ProductionWeight);
    }
}

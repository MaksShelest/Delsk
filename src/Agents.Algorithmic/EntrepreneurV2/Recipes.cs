using Simulation.Core;

namespace Agents.Algorithmic;

internal static class Recipes
{
    internal static void Compare(Business b,Options options,Line l)
    {
        if (b.Plan is {Kit:>0} plan && plan.Component==l.Product) return;
        if (l.InProcess || b.Preparing(l) || l.Full || l.Workshop.CompletedBatches>0 && l.Stalled<b.CrisisTicks &&
            !(b.Forecast!=null && b.Outlook(l.Product).Confidence>=b.Forecast.Settings.ConfidencePercent &&
                b.Tick/Math.Max(1,b.Settings.DecisionIntervalTicks)%6==0) &&
            !(b.Memory.Market!=null && b.Tick/Math.Max(1,b.Settings.DecisionIntervalTicks)%12==0 &&
                b.O.Retail is {Residents.IsDefaultOrEmpty:false})) return;
        // Даже не запустившийся новый цех должен дождаться снабжения и найма.
        var last=b.Memory.Processes.Find(x=>x.Key=="recipe:"+l.Workshop.Id);
        if (last!=null && b.Tick-last.Changed<b.CrisisTicks) return;
        var o=b.O;
        var plant=o.Buildings.FirstOrDefault(x=>x.Id.Value==l.Id);
        if (plant==null) return;
        var type=o.BuildingTypes.First(t=>t.Id==plant.TypeId);
        if (b.Recovery!=null)
        {
            RecipeMarket.Choose(b,options,l,plant,type);
            return;
        }
        foreach (var id in type.Levels.Where(x=>x.Level<=plant.Level).SelectMany(x=>x.UnlockedRecipes).Distinct())
        {
            if (id==l.Recipe.Id) continue;
            var r=o.Map.Recipes.First(x=>x.Id==id);
            if (!r.Ingredients.All(i=>o.Inventories.Sum(s=>Business.Free(s,i.ItemId))>=i.Quantity ||
                o.Resources.Any(x=>x.ItemId==i.ItemId && x.Stock>x.Reserved && Execution.Manual(o,x)))) continue;
            var bid=b.Orders(r.OutputItem).FirstOrDefault();
            bool preferred=r.Uses(b.Settings.PreferredInput);
            if (bid==null && (!preferred || o.ProvincialProgram?.Status!="Open")) continue;
            long price=bid?.UnitPriceMinor ?? b.Base(r.OutputItem);
            long expense=b.Expense(r,b.Settings.BaseWageMinor,plant.Level,price);
            long revenue=r.OutputQuantity*price;
            if (b.Memory.Economy!=null)
            {
                var proposed=Economics.Recipe(b,l,r,price,bid);
                var current=Economics.Recipe(b,l,l.Recipe,l.Price,b.Orders(l.Product).FirstOrDefault());
                if (proposed==null || proposed.Value.Margin<=0 ||
                    current is {} continuing && (Int128)proposed.Value.Margin*continuing.Duration<=
                        (Int128)continuing.Margin*proposed.Value.Duration)
                { options.Exclude("SelectRecipe","DeliveredMargin",l); continue; }
                revenue=proposed.Value.Revenue;
                expense=proposed.Value.Cost;
            }
            bool focus=preferred && !l.Recipe.Uses(b.Settings.PreferredInput);
            if (b.Memory.Economy==null && !focus && l.Margin>0 && (revenue-expense)*l.Recipe.FullStaffTicks<=l.Margin*r.FullStaffTicks) continue;
            // Два рецепта одной специализации могут требовать одно дефицитное
            // сырьё. Смена названия продукта не устраняет такое ограничение.
            if (preferred && !focus && r.Ingredients.Any(i=>l.Recipe.Uses(i.ItemId) &&
                Business.Free(l.Input,i.ItemId)<i.Quantity))
            { options.Exclude("SelectRecipe","SameShortage",l); continue; }
            if (b.Room(l.Output,r.OutputItem)<r.OutputQuantity) continue;
            List<GameAction> steps=[];
            if (l.Workshop.Enabled) steps.Add(new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Enabled:false));
            steps.Add(new(ActionKind.SetRecipe,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,RecipeId:id));
            steps.Add(new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Enabled:true));
            options.Add(l,"SelectRecipe",preferred?"Specialization":"AlternativeInputs",r.OutputItem,r.OutputQuantity,
                bid?.RemainingQuantity ?? 0,revenue,expense,steps.Count,10,[..steps],weight:b.Settings.ProductionWeight);
        }
    }
}

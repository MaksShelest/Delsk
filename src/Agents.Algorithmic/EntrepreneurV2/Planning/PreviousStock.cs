using Simulation.Core;

namespace Agents.Algorithmic;

// Прежняя партия остаётся на выходе при смене рецепта. Её можно предложить
// для самовывоза, не обещая возобновления выпуска и не занимая полку.
internal static class PreviousStock
{
    internal static void Review(Business b, Options options, LivingRules rules)
    {
        var market = b.O.Retail!;
        foreach (var line in b.Lines.DistinctBy(l => l.Id))
        {
            if (b.Preparing(line) || line.Output.Stock.IsDefaultOrEmpty) continue;
            foreach (var item in line.Output.Stock.Select(s => s.ItemId).Distinct())
            {
                if (b.Lines.Any(l => l.Id == line.Id && l.Product == item) ||
                    b.Plan is { Kit: > 0 } kit && kit.Component == item ||
                    market.Wholesale.Any(w => w.Order.Seller == b.Actor && w.Order.Item == item &&
                        (w.Order.Status is "Active" or "Offered" || b.Tick-w.Order.Start < rules.StrategyTicks)))
                    continue;
                long stock = Business.Free(line.Output, item);
                if (stock <= 0) continue;
                var demand = market.Demand.Where(d => d.Buyer != b.Actor && d.Item == item &&
                    d.Quantity > 0 && d.Funded > 0).ToArray();
                if (demand.Length == 0) continue;
                long free = Math.Min(InventoryPolicy.Evaluate(b,item).Free,
                    LocalTrade.Surplus(b,line.Output,item,stock));
                if (free <= 0) continue;

                var plant = b.O.Buildings.First(x => x.Id.Value == line.Id);
                var sector = b.O.Development!.Rules.Industries.FirstOrDefault(x => x.Id == plant.TypeId);
                if (sector == null || !sector.Products.Any(p => p.ItemId == item)) continue;
                var type = b.O.BuildingTypes.First(t => t.Id == plant.TypeId);
                var recipe = type.Levels.Where(x => x.Level <= plant.Level).SelectMany(x => x.UnlockedRecipes)
                    .Select(id => b.O.Map.Recipes.First(r => r.Id == id)).FirstOrDefault(r => r.OutputItem == item);
                if (recipe == null) continue;
                recipe = GrowthMemory.AtLevel(b,recipe,plant.Level);
                long wage = line.Group?.WageMinor ?? b.Settings.BaseWageMinor;
                long inputs = recipe.Ingredients.Sum(i => i.Quantity*b.Base(i.ItemId));
                long floor = Economics.Ask(b,inputs+b.Expense(recipe,wage,plant.Level,0),recipe.OutputQuantity);
                long alternative = b.Orders(item).FirstOrDefault()?.UnitPriceMinor ?? 0;
                long price = Math.Min(b.Base(item),demand.Max(d => d.Ceiling));
                if (price <= floor || price < alternative) continue;
                long units = Math.Min(free,demand.Where(d => d.Ceiling >= price).Sum(d => Math.Min(d.Quantity,d.Funded)));
                if (units <= 0) continue;
                options.Add(line,"OfferWholesale","PreviousStock",item,units,stock,(price-floor)*units,0,1,1,
                    [new(ActionKind.OfferWholesale,Building:new(line.Id),ItemId:item,Quantity:units,UnitPriceMinor:price,
                        Wholesale:new(0,1,Math.Min(rules.StrategyTicks,market.Supply!.MaxTerm),stock-units))],
                    key:$"public:{line.Id}:{item}");
            }
        }
    }
}

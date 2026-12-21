using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;

// Не создаёт мир. Вычисляем только те величины, которые определяются самим профилем.
internal static class BalanceInput
{
    internal static int Export(string path)
    {
        var profile = EconomyProfile.Load(path);
        var w = profile.World;
        var rules = w.Rules;
        if (rules is not { Industry: { } policy, Workshops: { } shop, ProductionContent.Trade: { } trade,
            Development: { } development, Movement: { } movement })
            throw new ArgumentException("Для анализа нужен промышленный профиль с рыночными ценами.");
        var content = rules.ProductionContent;
        var sectors = development.Industries.SelectMany(i => i.Products.Select(p => (p.RecipeId, i.Id)))
            .ToDictionary(x => x.RecipeId, x => x.Id);
        var versions = content.Versions.ToDictionary(x => x.RecipeId);
        var quotes = content.Imports.Select(i =>
        {
            long basis = w.Items.Single(x => x.Id == i.ItemId).BasePriceMinor;
            long Import(int change) => trade.DeliveredPrice(basis, i, change);
            long floor = Import(-trade.PriceSwingPercent);
            var (bid, ask) = policy.Terms(i.ItemId);
            long export = Math.Min(floor - 1, basis * w.CapitalDemand.PriceScaleBasisPoints / 10000 * bid / 100);
            return new { i.ItemId, bid, ask, floor, normal = Import(0), peak = Import(trade.PriceSwingPercent), export };
        }).ToArray();
        var rows = w.Recipes.Select(r =>
        {
            var v = versions[r.Id];
            var sector = sectors[r.Id];
            var building = w.BuildingTypes.Single(b => b.Id == sector);
            var level = building.Levels.First(l => l.Level >= v.TechnologyLevel && l.UnlockedRecipes.Contains(r.Id));
            var staff = Enumerable.Range(r.MinimumStaff, r.RequiredStaff - r.MinimumStaff + 1).Select(n =>
            {
                int speed = shop.Productivity(n, r);
                long ticks = (r.FullStaffTicks * 100 + speed - 1) / speed;
                var (paid, carry) = shop.Accrue(level.WageMinor, n, 0);
                return new { n, ticks, speed, rate100 = shop.Rate100(level.WageMinor),
                    payroll100 = (paid * 100 + carry) * ticks, reserve = WorkshopRules.Payroll(shop, level.WageMinor, n * ticks) };
            });
            long revenue = quotes.Single(i => i.ItemId == r.OutputItem).export * r.OutputQuantity;
            int perBox = policy.PerBox(r.OutputItem, level.Level);
            return new { r.Id, sector, v.Version, v.BaseRecipe, v.TechnologyLevel, level.Level, staff, perBox,
                boxesByLevel = building.Levels.Select(l => policy.PerBox(r.OutputItem, l.Level)),
                serviceByLevel = building.Levels.Select(l => new { materials = IndustrialRules.Upkeep(l.Level) }),
                tax = policy.TaxOn(revenue).Tax, upkeep = IndustrialRules.Upkeep(level.Level) };
        });
        double PerCell(int speed) => (double)movement.EdgeTime(speed) / movement.TimeScale;
        var travel = new { walking = PerCell(movement.RunningSpeed(true)),
            offroad = PerCell(movement.RunningSpeed(false)),
            trucking = rules.Fleet!.Models.ToDictionary(m => m.Id,
                m => rules.Roads!.Stages.Select(s => PerCell(Math.Min(m.Speed, s.Speed)))) };
        Console.WriteLine(JsonSerializer.Serialize(new { profile.Id, quotes, rows, travel }, SimulationJson.Options));
        return 0;
    }
}

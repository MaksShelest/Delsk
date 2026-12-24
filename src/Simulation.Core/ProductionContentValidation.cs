namespace Simulation.Core;

public static partial class ScenarioValidation
{
    public static RecipeDefinition RecipeVariant(RecipeDefinition basis, int version)
    {
        if (version == 1) return basis;
        if (version is not (2 or 3)) throw new ArgumentOutOfRangeException(nameof(version));
        return basis with
        {
            OutputQuantity = checked(basis.OutputQuantity * (version == 2 ? 5 : 3)),
            FullStaffTicks = checked((basis.FullStaffTicks * (version == 2 ? 9 : 5) + 1) / 2),
            Inputs = [..basis.Ingredients.Select(m => m with { Quantity = checked(m.Quantity * (version == 2 ? 4 : 2)) })]
        };
    }

    private static void ValidateProductionContent(ScenarioDefinition s)
    {
        if(s.Economy?.ProductionContent is not {} c)return;
        if(s.Economy.Development is null||s.Economy.Workshops is null||s.CapitalDemand is null||c.Imports.IsDefaultOrEmpty||c.Versions.IsDefaultOrEmpty||c.Modernizations.IsDefaultOrEmpty)
            throw new ArgumentException("Production content requires development/workshops/terminal");
        if(c.Imports.Select(i=>i.ItemId).Distinct().Count()!=c.Imports.Length||c.Imports.Any(i=>!s.Items.Any(item=>item.Id==i.ItemId)||i.Package<=0||i.Package>1000000||i.RefreshTicks<1||i.UnitPriceMinor<=0))
            throw new ArgumentException("Invalid finite import supply");
        if (c.Trade is { } trade &&
            (trade.CyclePeriods is < 3 or > 24 || trade.ShortagePeriods is < 0 or > 2 ||
             trade.ShortagePeriods >= trade.CyclePeriods || trade.PriceSwingPercent is < 0 or > 20 ||
             trade.VolumeSwingPercent is < 0 or > 80 || trade.SpreadPercent is < 25 or > 250 ||
             c.Imports.Any(i => i.RefreshTicks > 1_000_000 ||
                 i.UnitPriceMinor < 2 || i.UnitPriceMinor > long.MaxValue / (6 * i.Package) ||
                 s.Items.Single(item => item.Id == i.ItemId).BasePriceMinor > i.UnitPriceMinor)))
            throw new ArgumentException("Invalid external trade cycle");
        if(c.Versions.Select(v=>v.RecipeId).Distinct().Count()!=c.Versions.Length||c.Versions.Length!=s.Recipes.Length)throw new ArgumentException("Invalid recipe version mapping");
        foreach(var v in c.Versions)
        {
            var basis=s.Recipes.SingleOrDefault(r=>r.Id==v.BaseRecipe);var recipe=s.Recipes.SingleOrDefault(r=>r.Id==v.RecipeId);
            if(basis is null||recipe is null||v.Version is <1 or >3||v.TechnologyLevel is <1 or >5||v.Version==2&&v.TechnologyLevel!=4||v.Version==3&&v.TechnologyLevel!=5)throw new ArgumentException("Invalid recipe version");
            var expected = RecipeVariant(basis, v.Version);
            if (s.Economy.Workshops.CyclePercent.HasValue)
            {
                if (basis.BaseFullStaffTicks is not > 0) throw new ArgumentException("Missing base duration");
                var original = RecipeVariant(basis with { FullStaffTicks = basis.BaseFullStaffTicks.Value }, v.Version);
                if (recipe.BaseFullStaffTicks != original.FullStaffTicks ||
                    recipe.EnergyPerBatchMinor != checked(original.FullStaffTicks * s.Economy.Workshops.ServiceMinorPerFullTick))
                    throw new ArgumentException("Invalid base duration or batch service");
                expected = expected with { FullStaffTicks = s.Economy.Workshops.Duration(original.FullStaffTicks, basis.Id, v.Version) };
            }
            if(recipe.OutputItem!=basis.OutputItem||recipe.OutputQuantity!=expected.OutputQuantity||recipe.FullStaffTicks!=expected.FullStaffTicks||
                !recipe.Ingredients.SequenceEqual(expected.Ingredients))throw new ArgumentException("Invalid recipe version formula");
        }
        if(!c.Modernizations.OrderBy(m=>m.Version).Select(m=>m.Version).SequenceEqual(new[]{2,3})||c.Modernizations.Any(m=>m.PriceMinor<=0||m.Ticks<=0||m.Materials.IsDefaultOrEmpty||m.Materials.Any(i=>i.Quantity<=0||!s.Items.Any(item=>item.Id==i.ItemId))||m.Materials.DistinctBy(i=>i.ItemId).Count()!=m.Materials.Length))throw new ArgumentException("Invalid workshop modernization costs");
        foreach(var type in s.BuildingTypes!.Where(t=>t.Kind==BuildingKind.Production))
            if(type.Levels[0].Materials.Sum(m=>checked(m.Quantity*s.Items.Single(i=>i.Id==m.ItemId).UnitVolume))>s.Economy.Storage!.GroundCapacity)
                throw new ArgumentException("Initial construction materials do not fit bare ground");
    }
}

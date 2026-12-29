using System.Text.Json;
using System.Text.Json.Nodes;
using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Laboratory variants of the ordinary I6-C8D profile.</summary>
public static class VNextLabEconomyProfile
{
    public const string CustomId = "vnext-lab-custom-1";

    // Поддерживаем связанные представления одного рецепта и одной единицы техники согласованными.
    public static EconomyProfile ResolveCustom(EconomyProfile profile)
    {
        var world = profile.World;
        var rules = world.Rules;
        if(rules.Industry is {} policy)
        {
            var content=rules.ProductionContent!;
            rules=rules with {ProductionContent=content with {Imports=[..content.Imports.Select(i=>i with
            {
                UnitPriceMinor=checked((world.Items.Single(x=>x.Id==i.ItemId).BasePriceMinor*policy.Terms(i.ItemId).Ask+99)/100)
            })]}};
        }
        var versions = rules.ProductionContent!.Versions.ToDictionary(v => v.RecipeId);
        var recipes = world.Recipes.Select(r =>
        {
            var v = versions[r.Id];
            bool staffing = rules.Workshops?.RecipeStaffing == true;
            if (v.Version == 1 && !staffing) return r;
            var expected = ScenarioValidation.RecipeVariant(world.Recipes.Single(b => b.Id == v.BaseRecipe), v.Version);
            if (rules.Workshops?.CyclePercent is not null)
            {
                var basis = world.Recipes.Single(b => b.Id == v.BaseRecipe);
                var original = ScenarioValidation.RecipeVariant(basis with
                    { FullStaffTicks = basis.BaseFullStaffTicks ?? basis.FullStaffTicks }, v.Version);
                return original with
                {
                    Id = r.Id, BaseFullStaffTicks = original.FullStaffTicks,
                    FullStaffTicks = rules.Workshops.Duration(original.FullStaffTicks, basis.Id, v.Version),
                    EnergyPerBatchMinor = checked(original.FullStaffTicks * rules.Workshops.ServiceMinorPerFullTick)
                };
            }
            if (staffing) return expected with
            {
                Id = r.Id, EnergyPerBatchMinor = checked(expected.FullStaffTicks * rules.Workshops!.ServiceMinorPerFullTick)
            };
            return r with { Inputs = expected.Inputs, OutputQuantity = expected.OutputQuantity, FullStaffTicks = expected.FullStaffTicks };
        }).ToArray();
        var development = rules.Development!;
        var fleet = rules.Fleet!;
        VehicleModel ResolveModel(VehicleModel model)
        {
            if (model.EquipmentTypeId is null) return model;
            var level = world.EquipmentTypes.Single(t => t.Id == model.EquipmentTypeId).Levels.Single(l => l.Level == model.EquipmentLevel);
            return model with { PriceMinor = level.PriceMinor, CapacityVolume = level.StorageCapacity };
        }
        var industries = development.Industries.Select(i => i with
        {
            Products = [..i.Products.Select(p => p with { Quantity = recipes.Single(r => r.Id == p.RecipeId).OutputQuantity })]
        });
        return profile with { World = world with { Recipes = recipes, Rules = rules with
        {
            IndustrialParcels = rules.IndustrialParcels! with { ResearchCellMinor = world.PlotPriceMinor == IndustrialParcelRules.CellPriceMinor ? null : world.PlotPriceMinor },
            Development = development with { Industries = [..industries] },
            Fleet = fleet with { Models = [..fleet.Models.Select(ResolveModel)] }
        } } };
    }

    public const string DemandId = "vnext-lab-demand-1";
    public const string DevelopmentId = "vnext-lab-development-1";
    public const string CombinedId = "vnext-lab-demand-development-1";

    public static IEnumerable<string> RebalancingVariants => Rebalancing.Keys;
    private static readonly Dictionary<string, (int Duration, long Wage, long Vehicle)> Rebalancing = new()
    {
        ["cycle-150"] = (150, 15, 90_000),
        ["cycle-200"] = (200, 15, 90_000),
        ["wage-10"] = (100, 10, 90_000),
        ["wage-08"] = (100, 8, 90_000),
        ["sputnik-675"] = (100, 15, 67_500),
        ["sputnik-450"] = (100, 15, 45_000),
        ["cycle-150-wage-10"] = (150, 10, 90_000),
        ["cycle-150-wage-10-sputnik-675"] = (150, 10, 67_500),
    };

    internal static bool Contains(string id) => CapacityEconomy.Contains(id) || id is StableCityEconomy.ProfileId or DevelopmentEconomy.ProfileId or SupplyBufferEconomy.ProfileId or BalancedCityEconomy.ProfileId or GrowingCityEconomy.ProfileId or IndustrialEconomy.ProfileId or LivingEconomy.ProfileId or SupplyEconomy.ProfileId or TradeEconomy.ProfileId or RealEconomyV115.ProfileId or RealEconomyV114.ProfileId or RealEconomyV113.ProfileId or RealEconomyV112.ProfileId or RealEconomyV111.ProfileId or RealEconomyV110.ProfileId or RealEconomyV19.ProfileId or RealEconomyV18.ProfileId or RealEconomyV17.ProfileId or RealEconomyV16.ProfileId or RealEconomyV15.ProfileId or RealEconomyV14.ProfileId or RealEconomyV13.ProfileId or RealEconomyV12.ProfileId or RealEconomyV11.ProfileId or RealEconomyV1.ProfileId or CustomId or DemandId or DevelopmentId or CombinedId ||
        id.StartsWith("vnext-lab-e2-", StringComparison.Ordinal) &&
        id.EndsWith("-1", StringComparison.Ordinal) && Rebalancing.ContainsKey(id[13..^2]);

    public static EconomyProfile Rebalance(EconomyProfile control, string variant)
    {
        if (control.Id != VNextI6C8DBalanceProfile.ProfileId || control.VNext is not { } provenance ||
            !Rebalancing.TryGetValue(variant, out var settings))
            throw new ArgumentException("Rebalancing requires a named experiment based on I6-C8D");
        var (duration, wage, vehicle) = settings;
        var world = control.World;
        var npc = JsonNode.Parse(control.Npc.GetRawText())!.AsObject();
        npc["baseWageMinor"] = wage;
        long RetargetWage(long current) => current == VNextWageScheduleProfile.StartingWageMinor ? wage : current;
        var production = world.Rules.ProductionContent!;
        var starters = new HashSet<string>(StringComparer.Ordinal) { "saw_planks", "mill_flour", "crush_stone", "make_cheese" };
        var recipes = production.Versions.Where(row => starters.Contains(row.BaseRecipe)).Select(row => row.RecipeId)
            .Concat(starters).ToHashSet(StringComparer.Ordinal);
        var fleet = world.Rules.Fleet!;
        var roads = world.Rules.Roads!;
        world = world with
        {
            Recipes = world.Recipes.Select(recipe => recipes.Contains(recipe.Id) ? recipe with
            { FullStaffTicks = checked((recipe.FullStaffTicks * duration + 99) / 100) } : recipe).ToArray(),
            BuildingTypes = world.BuildingTypes.Select(type => type with
            { Levels = type.Levels.Select(level => level with { WageMinor = RetargetWage(level.WageMinor) }).ToArray() }).ToArray(),
            EquipmentTypes = world.EquipmentTypes.Select(type => type with
            { Levels = type.Levels.Select(level => level with { WageMinor = RetargetWage(level.WageMinor) }).ToArray() }).ToArray(),
            Logistics = world.Logistics with { WageMinor = RetargetWage(world.Logistics.WageMinor) },
            Rules = world.Rules with
            {
                Fleet = fleet with { WageMinor = RetargetWage(fleet.WageMinor),
                    Models = [..fleet.Models.Select(model => model.Id == "sputnik20" ? model with { PriceMinor = vehicle } : model)] },
                Roads = roads with { WageMinor = RetargetWage(roads.WageMinor) }
            }
        };
        string id = "vnext-lab-e2-" + variant + "-1";
        var profile = control with { Id = id, World = world, Npc = JsonSerializer.SerializeToElement(npc, SimulationJson.Options), VNext = null };
        return profile with
        {
            VNext = provenance with
            {
                ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
                ActiveCapabilities = [..provenance.ActiveCapabilities, id],
                Limitations = [FormattableString.Invariant($"E2 experiment: starter recipe time {duration}%, starting wage {wage} minor, Sputnik-20 price {vehicle} minor.")]
            }
        };
    }

    public static EconomyProfile Create(EconomyProfile control, bool demand, bool development)
    {
        if (control.Id != VNextI6C8DBalanceProfile.ProfileId || control.VNext is not { } provenance)
            throw new ArgumentException("Expected the ordinary I6-C8D control profile");
        if (!demand && !development) return control;

        var world = control.World;
        if (demand)
            world = world with { CapitalDemand = world.CapitalDemand with
            { Allocation = world.CapitalDemand.Allocation! with { ProductionBudgetPercent = 65 } } };
        if (development)
        {
            var rules = world.Rules;
            var fleet = rules.Fleet!;
            var industry = rules.Development!;
            world = world with
            {
                BuildingTypes = world.BuildingTypes.Select(type =>
                    StartingSpecializations.Direction(type.Id) is null ? type : type with
                    {
                        Levels = type.Levels.Select(level => level.Level != 2 ? level : level with
                        {
                            // The parcel already includes the entire tier-II footprint.
                            PriceMinor = checked(48_000 - level.Materials.Sum(material =>
                                material.Quantity * world.Items.Single(item => item.Id == material.ItemId).BasePriceMinor))
                        }).ToArray()
                    }).ToArray(),
                Rules = rules with
                {
                    Fleet = fleet with { Models = [..fleet.Models.Select(model => model.Id == "sputnik20"
                        ? model with { Name = "Спутник-35", PriceMinor = 52_000, CapacityVolume = 35 }
                        : model)] },
                    Development = industry with
                    {
                        StarterExpansionXp = 200,
                        Industries = [..industry.Industries.Select(row => row.Id != "dairy" ? row : row with
                        { Products = [..row.Products.Select(product => product.ItemId == "cheese"
                            ? product with { XpPerUnit = 5 } : product)] })]
                    }
                }
            };
        }
        var id = demand && development ? CombinedId : demand ? DemandId : DevelopmentId;
        var profile = control with { Id = id, World = world, VNext = null };
        return profile with
        {
            VNext = provenance with
            {
                ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
                ActiveCapabilities = [..provenance.ActiveCapabilities, id],
                Limitations = ["Laboratory variant of the ordinary I6-C8D control. Compare each factor separately using matched seeds."]
            }
        };
    }
}

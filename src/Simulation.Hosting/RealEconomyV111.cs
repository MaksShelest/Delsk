using Simulation.Core;

namespace Simulation.Hosting;

// Варианты, справочник продукции, цены импорта и проекция собираются тем же путём, что в 1.10.
public static class RealEconomyV111
{
    public const string ProfileId = TradeRules.BalancedMarketProfile;

    public static EconomyProfile Create(EconomyProfile control)
    {
        var baseline = RealEconomyV110.Create(control);
        var world = baseline.World;
        var rules = world.Rules;
        var demand = world.CapitalDemand;
        var policy = rules.Industry! with
        {
            RawSell = 125, BuildingSell = 125, MetalSell = 120, PartsSell = 120, TechSell = 115,
            Bread = 30, Dairy = 35, Pastry = 15
        };
        var profile = VNextLabEconomyProfile.ResolveCustom(baseline with
        {
            Id = ProfileId, VNext = null,
            World = world with
            {
                Rules = rules with { Industry = policy },
                CapitalDemand = demand with { Allocation = demand.Allocation! with { LotPercent = 15 } },
                Items = [.. world.Items.Select(AdjustItem)],
                Recipes = [.. world.Recipes.Select(AdjustRecipe)]
            }
        });
        return profile with { VNext = baseline.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [.. baseline.VNext.ActiveCapabilities, ProfileId]
        }};
    }

    private static ItemDefinition AdjustItem(ItemDefinition item) => item.Id switch
    {
        "milk" => item with { BasePriceMinor = 165 },
        "cheese" => item with { BasePriceMinor = 640 },
        "curd" => item with { BasePriceMinor = 385 },
        "cream" => item with { BasePriceMinor = 340 },
        "copper_ore" => item with { UnitVolume = 2 },
        "coal" => item with { UnitVolume = 1 },
        _ => item
    };

    private static RecipeDefinition AdjustRecipe(RecipeDefinition r) => r.Id switch
    {
        "saw_planks" => Input(r, "wood", 14),
        "mill_flour" => Input(r, "grain", 13),
        "crush_stone" => r with { OutputQuantity = 13 },
        "smelt_copper" => Input(r, "copper_ore", 20) with { RequiredStaff = 12 },
        "smelt_steel" => Input(Input(r, "iron_ore", 12), "coke", 5),
        "make_coke" => Input(r, "coal", 10) with { OutputQuantity = 12 },
        "make_lubricant" => r with { OutputQuantity = 9 },
        "make_bitumen" => Input(r, "oil", 10),
        "make_sugar" => Input(r, "beet", 30),
        "bake_bread" => Input(r, "flour", 2) with { OutputQuantity = 24, BaseFullStaffTicks = 8, RequiredStaff = 7 },
        "assemble_furniture" => Input(r, "plank", 5),
        "mix_concrete" => r with { OutputQuantity = 11 },
        "draw_wire" => Input(r, "copper", 6),
        "roll_beams" or "roll_sheet" => Input(r, "steel", 7),
        "assemble_motor" => Input(r, "steel", 3),
        "assemble_conveyor" => Input(r, "steel", 8),
        "make_board" => Input(r, "chip", 3),
        "make_controller" => r with { BaseFullStaffTicks = 11 },
        _ => r
    };

    private static RecipeDefinition Input(RecipeDefinition recipe, string item, long quantity) =>
        recipe with { Inputs = [.. recipe.Ingredients.Select(i => i.ItemId == item ? i with { Quantity = quantity } : i)] };
}

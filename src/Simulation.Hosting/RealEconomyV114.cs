using Simulation.Core;

namespace Simulation.Hosting;

public static class RealEconomyV114
{
    public const string ProfileId = "real-economy-v1-14";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var baseline = RealEconomyV113.Create(control);
        var world = baseline.World;
        var industry = world.Rules.Industry!;
        var city = industry.City!;
        var consumer = city.Consumer! with { Windows = new() };
        var policy = industry with { City = city with { Consumer = consumer, BusinessTax = 1 } };
        var profile = VNextLabEconomyProfile.ResolveCustom(baseline with
        {
            Id = ProfileId, VNext = null,
            World = world with { Rules = world.Rules with { Industry = policy }, Recipes = [..world.Recipes.Select(Balance)] }
        });
        return profile with { VNext = baseline.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..baseline.VNext.ActiveCapabilities, ProfileId]
        }};
    }

    // Размеры серий согласованы с текущими ценами сырья. ResolveCustom заново
    // строит модернизированные версии и справочник развития из базовых строк.
    private static RecipeDefinition Balance(RecipeDefinition r)
    {
        long output = r.Id switch
        {
            "saw_planks" => 14, "smelt_steel" => 10, "crush_stone" => 8,
            "mill_flour" => 14, "make_sugar" => 30, "make_cheese" => 4,
            "make_curd" => 7, "make_cream" => 7, "make_coke" => 9,
            "make_lubricant" => 10, "make_bitumen" => 9,
            "draw_wire" => 10, "roll_beams" or "roll_sheet" => 12,
            "make_glass" => 11, "mix_concrete" => 15, "mix_asphalt" => 18,
            "assemble_furniture" or "assemble_windows" => 2,
            "bake_milk" => 76, "bake_curd" => 80, "bake_cream" => 81,
            "make_box" => 31, "make_aluminum" => 11, "make_spare" => 6,
            "make_plastic" => 14, "make_chip" => 11,
            "assemble_motor" or "assemble_conveyor" or "make_controller" or "make_electronics" => 2,
            "make_board" => 8,
            _ => r.OutputQuantity
        };
        r = r with { OutputQuantity = output };
        return r.Id switch
        {
            "smelt_copper" => Add(r, "copper_ore", 2),
            "mill_flour" => Add(r, "grain", 1),
            "assemble_furniture" => Add(r, "plank", 4),
            "assemble_windows" => Add(r, "glass", 3),
            "assemble_motor" => Add(r, "steel", 2),
            "assemble_conveyor" => Add(Add(r, "motor", 1), "steel", 2),
            "make_controller" => Add(r, "aluminum", 2),
            "make_electronics" => Add(r, "board", 1),
            _ => r
        };
    }

    private static RecipeDefinition Add(RecipeDefinition r, string item, long quantity) =>
        r with { Inputs = [..r.Ingredients.Select(i => i.ItemId == item ? i with { Quantity = i.Quantity + quantity } : i)] };
}

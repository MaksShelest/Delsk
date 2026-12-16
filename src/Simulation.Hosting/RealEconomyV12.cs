using System.Text.Json;
using System.Text.Json.Nodes;
using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Промышленная экономика. Профиль разрешается один раз при создании мира.</summary>
public static class RealEconomyV12
{
    public const string ProfileId = "real-economy-v1-2";
    private const int Wage = 5;

    private static RecipeDefinition Staff(RecipeDefinition recipe)
    {
        int full = recipe.Id switch
        {
            "mill_flour" or "make_cheese" or "make_curd" or "make_cream" => 6,
            "crush_stone" or "make_sugar" => 8,
            "saw_planks" or "bake_bread" or "bake_milk" or "bake_curd" or "bake_cream" => 9,
            "mix_asphalt" or "mix_concrete" or "make_glass" or "assemble_windows" or "draw_wire" => 10,
            "assemble_furniture" or "roll_beams" or "roll_sheet" => 12,
            "smelt_steel" or "smelt_copper" or "assemble_motor" => 16,
            "assemble_conveyor" => 20,
            _ => throw new ArgumentException(recipe.Id)
        };
        return recipe with { RequiredStaff = full, MinimumStaff = (full + 4) / 5 };
    }

    private static ItemDefinition Reprice(ItemDefinition item) => item.Id switch
    {
        // Навалочные грузы. Одна полная партия помещается в ручную тележку в обе стороны.
        "stone" or "grain" or "wood" or "plank" or "flour" => item with { UnitVolume = 2 },
        "gravel" => item with { UnitVolume = 2, BasePriceMinor = 65 },
        "concrete" => item with { BasePriceMinor = 135 },
        "asphalt" => item with { BasePriceMinor = 165 },
        // Учтён труд увеличенных бригад и промежуточный продукт в сборке конвейера.
        "motor" => item with { BasePriceMinor = 5700 },
        "conveyor" => item with { BasePriceMinor = 16100 },
        _ => item
    };

    private static EquipmentTypeDefinition Equipment(EquipmentTypeDefinition type)
    {
        int price = type.Id switch
        {
            "extract_field" => 24000, "extract_mine" => 18000,
            "extract_forest" => 20000, "extract_dairy" => 25000,
            _ => throw new ArgumentException(type.Id)
        };
        return type with { Levels = [..type.Levels.Select(level => level with
        {
            PriceMinor = level.Level == 1 ? price : 2 * price,
            WageMinor = Wage,
            OutputByResource = [..level.OutputByResource.Select(q => q.ItemId switch
            {
                "beet" => q with { Quantity = level.Level == 1 ? 6 : 12 },
                "copper_ore" => q with { Quantity = level.Level == 1 ? 6 : 12 },
                _ => q
            })]
        })] };
    }

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = RealEconomyV11.Create(control);
        var w = basis.World;
        var rules = w.Rules;
        var production = rules.ProductionContent!;
        var fleet = rules.Fleet!;
        var baseIds = production.Versions.Where(v => v.Version == 1).Select(v => v.RecipeId).ToHashSet();
        var npc = JsonNode.Parse(basis.Npc.GetRawText())!.AsObject();
        npc["baseWageMinor"] = Wage;
        var world = w with
        {
            Population = 8,
            Labor = w.Labor with { Industrial = new() },
            Items = [..w.Items.Select(Reprice)],
            Recipes = [..w.Recipes.Select(r => baseIds.Contains(r.Id) ? Staff(r) : r)],
            Resources = [..w.Resources!.Select(site => site with
            {
                // На второй версии тракта пара общедоступных клеток делит этот запас.
                Public = site.ItemId switch
                {
                    "grain" or "beet" => site.Public with { RegenerationQuantity = 4, RegenerationTicks = 12 },
                    "milk" => site.Public with { RegenerationQuantity = 2, RegenerationTicks = 8 },
                    "wood" => site.Public with { RegenerationQuantity = 4, RegenerationTicks = 60 },
                    "stone" => site.Public with { Capacity = 900 },
                    _ => site.Public
                },
                Private = site.ItemId switch
                {
                    "grain" or "beet" => site.Private with { RegenerationQuantity = 4, RegenerationTicks = 8 },
                    "milk" => site.Private with { RegenerationQuantity = 2, RegenerationTicks = 6 },
                    "wood" => site.Private with { RegenerationQuantity = 4, RegenerationTicks = 30 },
                    "stone" => site.Private with { Capacity = 1800 },
                    _ => site.Private
                }
            })],
            EquipmentTypes = [..w.EquipmentTypes.Select(Equipment)],
            BuildingTypes = [..w.BuildingTypes.Select(b => b.Kind != BuildingKind.Production ? b : b with
            {
                Levels = [..b.Levels.Select(l => l with { WageMinor = Wage, StaffCapacity = 20 })]
            })],
            Logistics = w.Logistics with { WageMinor = Wage },
            Delivery = w.Delivery with { OfferTtlTicks = 480 },
            Rules = rules with
            {
                Workshops = rules.Workshops! with { StaffLimit = 20 },
                EnterpriseSupply = rules.EnterpriseSupply! with { IndustrialPlanning = true, InvestmentHorizonTicks = 24000, StrategicHorizonTicks = 30000 },
                Services = rules.Services! with { DriverWageMinor = Wage },
                Roads = rules.Roads! with { WageMinor = Wage },
                Fleet = fleet with
                {
                    WageMinor = Wage,
                    Models = [..fleet.Models.Select(m => m.Id == "sputnik20"
                        ? m with { CapacityVolume = 100, PriceMinor = 35000 } : m)]
                },
                ProductionContent = production with
                {
                    Imports = [..production.Imports.Select(i => i.ItemId switch
                    {
                        "asphalt" => i with { UnitPriceMinor = 207 },
                        "concrete" => i with { UnitPriceMinor = 203 },
                        "motor" => i with { UnitPriceMinor = 8550 },
                        "conveyor" => i with { UnitPriceMinor = 24150 },
                        _ => i
                    })]
                }
            }
        };
        var profile = VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id = ProfileId, World = world, Npc = JsonSerializer.SerializeToElement(npc), VNext = null
        });
        return profile with { VNext = basis.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..basis.VNext.ActiveCapabilities, ProfileId]
        } };
    }
}

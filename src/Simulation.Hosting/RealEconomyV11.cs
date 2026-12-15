using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Добровольный профиль. Исходная проекция v1 и созданные с ней миры не редактируются.</summary>
public static class RealEconomyV11
{
    public const string ProfileId = "real-economy-v1-1";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = RealEconomyV1.Create(control);
        var w = basis.World;
        var rules = w.Rules;
        var production = rules.ProductionContent!;
        // 5 кг руды при 2% извлекаемой меди. Выход металла и последующие операции в кг.
        var recipes = w.Recipes.Select(r => r.Id != "smelt_copper" ? r : r with
        {
            OutputQuantity = 4, Inputs = [new("copper_ore",40)]
        }).ToArray();
        var development = rules.Development!;
        var versions = production.Versions.ToDictionary(v => v.RecipeId);
        var world = w with
        {
            Resources = [..w.Resources!.Select(d => d.ItemId == "wood" ? d with
            {
                Private = d.Private with { Capacity = 1280 },
                Public = d.Public with { Capacity = 640 }
            } : d)],
            Items = [..w.Items.Select(x => x.Id == "copper_ore" ? x with { BasePriceMinor = 50 } : x)],
            Recipes = recipes,
            EquipmentTypes = [..w.EquipmentTypes.Select(t => t with
            {
                Levels = [..t.Levels.Select(l => l with
                {
                    OutputByResource = [..t.CompatibleItems().Select(item => new MaterialCost(item,Yield(item,l.Level)))]
                })]
            })],
            Rules = rules with
            {
                EnterpriseSupply = new(3000,50,3),
                // Конечные партии на терминале. Доставка и хранение на стороне покупателя.
                ProductionContent = production with
                {
                    Imports = [..production.Imports, new("plank",48,600,255), new("concrete",48,600,158),
                        new("motor",2,1200,8100), new("conveyor",1,1800,21750)]
                },
                Development = development with
                {
                    Industries = [..development.Industries.Select(i => i with
                    {
                        Products = [..i.Products.Select(p => versions[p.RecipeId].BaseRecipe == "smelt_copper"
                            ? p with { XpPerUnit = 25 } : p)]
                    })]
                }
            }
        };
        var profile = VNextLabEconomyProfile.ResolveCustom(basis with { Id = ProfileId, World = world, VNext = null });
        return profile with { VNext = basis.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..basis.VNext.ActiveCapabilities,ProfileId]
        } };
    }

    private static long Yield(string item, int level) => (item, level) switch
    {
        ("stone",1) => 6, ("sand",1) => 8, ("wood" or "grain",1) => 4, ("beet" or "iron_ore",1) => 3,
        ("stone",2) => 12, ("sand",2) => 16, ("wood" or "grain" or "beet",2) => 8,
        _ => level == 1 ? 2 : 6
    };
}

using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Единая смета для обычного города и лаборатории. Применяется до расчёта импортных цен.</summary>
public static class RealEconomyV13Industry
{
    private static BuildingLevelDefinition Foundation(BuildingLevelDefinition level)
    {
        // Начальная помощь неизменна. На IV и V каркас и остекление
        // замещают часть стали и досок, а не дублируют весь прежний комплект.
        if (level.Level == 1) return level;
        if (level.Level is 2 or 3)
        {
            long quantity = level.Level == 2 ? 24 : 48;
            return level with { Materials = [new("gravel",quantity),new("plank",quantity),new("steel",quantity)] };
        }
        var materials = level.Materials.Select(m => (level.Level,m.ItemId) switch
        {
            (4,"steel") => m with { Quantity = m.Quantity - 6 },
            (5,"steel") => m with { Quantity = m.Quantity - 5 },
            (5,"plank") => m with { Quantity = m.Quantity - 8 },
            _ => m
        });
        return level with { Materials = level.Level == 4 ? [..materials,new("beam",4)] :
            [..materials,new("steel_sheet",4),new("window",4)] };
    }

    private static BuildingTypeDefinition Construction(BuildingTypeDefinition type) => type.Kind switch
    {
        BuildingKind.Production => type with { Levels = [..type.Levels.Select(Foundation)] },
        BuildingKind.Shop => type with
        {
            Levels = [..type.Levels.Select(level => level.Level == 1 ? level with { PriceMinor = 2500 } : level)]
        },
        _ => type
    };

    private static ItemDefinition IndustryPrice(ItemDefinition item) => item.Id switch
    {
        "stone" => item with { UnitVolume = 1 },
        "gravel" => item with { BasePriceMinor = 85, UnitVolume = 1 },
        // Шесть или семь единиц щебня на десять единиц готового материала.
        "concrete" => item with { BasePriceMinor = 147 },
        "asphalt" => item with { BasePriceMinor = 179 },
        _ => item
    };

    public static EconomyProfile Apply(EconomyProfile basis)
    {
        var world = basis.World;
        return basis with { World = world with
        {
            ShopSitePriceMinor = 1500,
            Items = [..world.Items.Select(IndustryPrice)],
            BuildingTypes = [..world.BuildingTypes.Select(Construction)],
            Rules = world.Rules with
            {
                EnterpriseSupply = world.Rules.EnterpriseSupply! with { CityPlanning = true, CurbsideDelivery = true }
            }
        }};
    }
}

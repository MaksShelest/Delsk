using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Laboratory variants of the ordinary I6-C8D profile.</summary>
public static class VNextLabEconomyProfile
{
    public const string DemandId = "vnext-lab-demand-1";
    public const string DevelopmentId = "vnext-lab-development-1";
    public const string CombinedId = "vnext-lab-demand-development-1";

    internal static bool Contains(string id) => id is DemandId or DevelopmentId or CombinedId;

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

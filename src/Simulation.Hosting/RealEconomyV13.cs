using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Единая проекция городского спроса, снабжения и ограниченной внешней торговли.</summary>
public static class RealEconomyV13
{
    public const string ProfileId = "real-economy-v1-3";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = RealEconomyV13Industry.Apply(RealEconomyV12.Create(control));
        var world = basis.World;
        var rules = world.Rules with
        {
            CityDemand = new(),
            EnterpriseSupply = world.Rules.EnterpriseSupply! with { Continuous = new() },
            ProductionContent = CapitalTradeProfile.Create(world.Rules.ProductionContent!, world.Items)
        };
        var profile = VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id = ProfileId, World = world with { Rules = rules }, VNext = null
        });
        return profile with { VNext = basis.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..basis.VNext.ActiveCapabilities, ProfileId]
        } };
    }
}

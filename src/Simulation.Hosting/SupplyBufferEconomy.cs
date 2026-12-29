namespace Simulation.Hosting;

// Отдельная исследовательская проекция. V18 остаётся доступен в обоих плечах.
public static class SupplyBufferEconomy
{
    public const string ProfileId = "real-economy-v1-22";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = DevelopmentEconomy.Create(control);
        var world = basis.World;
        var supply = world.Rules.EnterpriseSupply!;
        var variant = VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id = ProfileId, VNext = null, World = world with
            {
                Rules = world.Rules with
                {
                    EnterpriseSupply = supply with
                    {
                        Continuous = supply.Continuous! with { MaintenanceBatch = 3 }
                    }
                }
            }
        });
        return variant with { VNext=basis.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities=[..basis.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}

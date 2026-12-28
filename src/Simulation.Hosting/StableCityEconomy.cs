namespace Simulation.Hosting;

// Отдельная исследовательская ветвь на исходных правилах P4.
public static class StableCityEconomy
{
    public const string ProfileId = "real-economy-v1-20";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = GrowingCityEconomy.Create(control);
        var world = basis.World;
        var rules = world.Rules;
        var industry = rules.Industry!;
        var supply = industry.Supply! with { FinishAcceptedLoads=true };
        var variant = basis with
        {
            Id = ProfileId, VNext = null,
            World = world with
            {
                // 20 брёвен и 9 стали для машиностроения занимают 96 из 100.
                Items=[..world.Items.Select(i=>i.Id=="wood" ? i with { UnitVolume=3 } : i)],
                Rules = rules with
                {
                    Industry = industry with { Supply=supply },
                    EnterpriseSupply = rules.EnterpriseSupply! with
                    {
                        Continuous=rules.EnterpriseSupply!.Continuous! with { ForecastOrders=true }
                    },
                    Billing = BalancedCityEconomy.VanBilling(rules.Billing!),
                    Fleet = rules.Fleet! with
                    {
                        SmallVan=true, Models=[..rules.Fleet!.Models,BalancedCityEconomy.SmallVan]
                    }
                }
            }
        };
        return variant with { VNext=basis.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities=[..basis.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}

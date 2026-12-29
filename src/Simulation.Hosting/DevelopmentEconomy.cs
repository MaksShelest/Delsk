namespace Simulation.Hosting;

// Сохраняем партии P4, опыт и доступ к малому фургону из 1.20.
public static class DevelopmentEconomy
{
    public const string ProfileId = "real-economy-v1-21";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = StableCityEconomy.Create(control);
        var world = basis.World;
        var industry = world.Rules.Industry!;
        var city = industry.City!;
        var policy = city.Policy!;
        var exchange = policy.Exchange! with { SeparateComponents=true };
        var variant = VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id = ProfileId, VNext = null, World = world with
            {
                Rules=world.Rules with {Industry=industry with {City=city with {Policy=policy with {Exchange=exchange}}}}
            }
        });
        return variant with { VNext=basis.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities=[..basis.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}

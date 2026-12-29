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
                // Стартовый цех не включает стоимость последующих расширений.
                BuildingTypes=[..world.BuildingTypes.Select(b=>b.Id!="machinery" ? b : b with
                {
                    Levels=[..b.Levels.Select(l=>l.Level!=1 ? l : l with
                    {
                        PriceMinor=18000,
                        Materials=[..l.Materials.Select(m=>m.ItemId=="steel" ? m with {Quantity=5} : m)]
                    })]
                })],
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

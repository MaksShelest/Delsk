namespace Simulation.Hosting;

// Сохраняем партии P4, опыт и доступ к малому фургону из 1.20.
public static class DevelopmentEconomy
{
    public const string ProfileId = "real-economy-v1-21";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = StableCityEconomy.Create(control);
        var world = basis.World;
        var variant = VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id = ProfileId, VNext = null, World = world
        });
        return variant with { VNext=basis.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities=[..basis.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}

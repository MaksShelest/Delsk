namespace Simulation.Hosting;

// Отдельная исследовательская ветвь на исходных правилах P4.
public static class StableCityEconomy
{
    public const string ProfileId = "real-economy-v1-20";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = GrowingCityEconomy.Create(control);
        var variant = basis with { Id = ProfileId, VNext = null };
        return variant with { VNext=basis.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities=[..basis.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}

namespace Simulation.Hosting;

public static class RealEconomyV15
{
    public const string ProfileId = "real-economy-v1-5";

    public static EconomyProfile Create(EconomyProfile control, int cyclePercent = 150)
    {
        var basis = RealEconomyV14.Create(control);
        var rules = basis.World.Rules;
        var workshops = rules.Workshops! with { CyclePercent = cyclePercent };
        workshops.Validate();
        var profile = VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id = ProfileId, VNext = null,
            World = basis.World with { Rules = rules with { Workshops = workshops } }
        });
        return profile with { VNext = basis.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..basis.VNext.ActiveCapabilities, ProfileId]
        } };
    }
}

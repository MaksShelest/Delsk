namespace Simulation.Hosting;

public static class RealEconomyV18
{
    public const string ProfileId="real-economy-v1-8";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var baseline=RealEconomyV17.Create(control);
        var rules=baseline.World.Rules;
        var profile=baseline with {Id=ProfileId,VNext=null,World=baseline.World with
        {
            Rules=rules with {Industry=rules.Industry! with {Automation=true}}
        }};
        return profile with {VNext=baseline.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities=[..baseline.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}

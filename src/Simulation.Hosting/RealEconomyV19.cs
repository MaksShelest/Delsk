namespace Simulation.Hosting;

// Отдельный профиль лаборатории. Состав обычного клиента выбирает EconomyCatalog.
public static class RealEconomyV19
{
    public const string ProfileId="real-economy-v1-9";
    public static EconomyProfile Create(EconomyProfile control)
    {
        var baseline=RealEconomyV18.Create(control);
        var rules=baseline.World.Rules;
        var profile=baseline with {Id=ProfileId,VNext=null,World=baseline.World with
        {
            Rules=rules with {StartingSpecializations=rules.StartingSpecializations! with {IndustrialOpening=true}}
        }};
        return profile with {VNext=baseline.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities=[..baseline.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}

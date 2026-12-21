namespace Simulation.Hosting;

// Отдельный профиль лаборатории. Состав обычного клиента выбирает EconomyCatalog.
public static class RealEconomyV110
{
    public const string ProfileId=Simulation.Core.TradeRules.DomesticMarketProfile;
    public static EconomyProfile Create(EconomyProfile control)
    {
        var baseline=RealEconomyV19.Create(control);
        var rules=baseline.World.Rules;
        var profile=baseline with {Id=ProfileId,VNext=null,World=baseline.World with
        {
            Rules=rules with {StartingSpecializations=rules.StartingSpecializations! with {BasicSupport=true}}
        }};
        return profile with {VNext=baseline.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities=[..baseline.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}

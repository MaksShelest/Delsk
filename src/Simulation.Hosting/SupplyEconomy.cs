using Simulation.Core;

namespace Simulation.Hosting;

public static class SupplyEconomy
{
    public const string ProfileId = "real-economy-v1-15-supply";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var trade=TradeEconomy.Create(control);
        var supply=new SupplyRules([
            new("bread",50),new("cheese",24),new("cream",36),new("curd",24),new("milk",12),
            new("pastry",36),new("glass",12),new("spare",24),new("chip",24),new("board",18),
            new("controller",12),new("electronics",8),new("flour",25),new("sugar",40),
            new("window",4),new("prochip",24),new("drive",4),new("motor",4)]);
        var rules=trade.World.Rules;
        var industry=rules.Industry! with {Supply=supply,Packaging=false,PlantUse=100,
            WearTicks=4000,RepairTicks=1200,WarningTicks=150};
        var variant=trade with {Id=ProfileId,VNext=null,World=trade.World with { Rules=rules with {Industry=industry} }};
        return variant with {VNext=trade.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities=[..trade.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}

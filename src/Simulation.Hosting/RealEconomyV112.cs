using Simulation.Core;

namespace Simulation.Hosting;

public static class RealEconomyV112
{
    public const string ProfileId=TradeRules.LivingCityProfile;
    public static EconomyProfile Create(EconomyProfile control)
    {
        var baseline=RealEconomyV111.Create(control);
        var world=baseline.World;
        var rules=world.Rules;
        var policy=rules.Industry! with
        {
            SalesTax=0, City=new(), Bread=45, Dairy=35, Pastry=20, Furniture=0, Electronics=0,
            MetalBuy=94
        };
        var profile=VNextLabEconomyProfile.ResolveCustom(baseline with
        {
            Id=ProfileId, VNext=null,
            World=world with
            {
                Rules=rules with {Industry=policy,CityDemand=rules.CityDemand! with {WagePercent=65,PricePercent=150}},
                Items=[..world.Items.Select(Adjust)]
            }
        });
        return profile with { VNext=baseline.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities=[..baseline.VNext.ActiveCapabilities,ProfileId]
        }};
    }

    private static ItemDefinition Adjust(ItemDefinition item)=>item.Id switch
    {
        "milk"=>item with {BasePriceMinor=155},
        "cheese"=>item with {BasePriceMinor=600},
        "curd"=>item with {BasePriceMinor=365},
        "cream"=>item with {BasePriceMinor=325},
        "bread"=>item with {BasePriceMinor=55},
        "steel"=>item with {BasePriceMinor=435},
        "coke"=>item with {BasePriceMinor=128},
        "coal"=>item with {BasePriceMinor=42},
        _=>item
    };
}

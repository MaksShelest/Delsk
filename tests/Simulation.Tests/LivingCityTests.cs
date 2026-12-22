using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class LivingCityTests
{
    internal static readonly IndustrialRules Policy=new(SalesTax:0,Bread:45,Dairy:35,Pastry:20,
        Furniture:0,Electronics:0,City:new(),CityPurchases:0);
    private static ScenarioDefinition World(IndustrialRules? policy=null)
    {
        var d=Industry17Tests.Setup(share:65,settings:policy??Policy);
        return d with {Economy=d.Economy! with {CityDemand=d.Economy.CityDemand! with {PricePercent=150}}};
    }

    [Fact]
    public void OfficialProfilesRemainIndependent()
    {
        var control=VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var old=RealEconomyV111.Create(control);
        var bytes=VNextSupportedProfile.Serialize(old);
        var profile=RealEconomyV112.Create(control);
        Assert.Equal(bytes,VNextSupportedProfile.Serialize(RealEconomyV111.Create(control)));
        Assert.Null(RealEconomyV110.Create(control).World.Rules.Industry!.City);
        Assert.Equal(0,profile.World.Rules.Industry!.SalesTax);
        Assert.Equal(5,profile.World.Rules.Industry!.CommercialRate);
        Assert.DoesNotContain(EconomyCatalog.Choices,c=>c.Id==profile.Id);
        Assert.Equal(RealEconomyV18.ProfileId,EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile()).Id);
        Assert.Throws<ArgumentException>(()=>new SimulationEngine(World(Policy with {SalesTax=3})));
    }

    [Fact]
    public void WagesFundSeparateCashAndSavingsWithoutLosingFractions()
    {
        var policy=Policy.City!;
        var money=policy.Allocation(6175,Policy);
        Assert.Equal(3325,money.Take(3).Sum());
        Assert.Equal([950L,760,475,665],money.Skip(3));
        Assert.Equal(3325,9500-money.Sum());
        long[] last=new long[7];
        for(int n=0;n<1000;n++)
        {
            var next=policy.Allocation(n,Policy);
            Assert.Equal(n,next.Sum());
            Assert.All(next.Zip(last),p=>Assert.True(p.First>=p.Second));
            last=next;
        }
        var s=new GameSession(new(World()));
        s.AdvanceTo(103);
        var copy=Resume(s);
        s.AdvanceTo(300);
        copy.AdvanceTo(300);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        var c=s.Engine.Community()!;
        Assert.Equal(c.Income/20,c.Tax);
        Assert.Equal((c.Income-c.Tax)*65/100,c.Funded);
        Assert.Equal(c.Data.Salary.Skip(1).Sum(),s.Engine.Ledger().Where(l=>l.Reason is "OfficePay" or "UtilityPay" or "SocialPay").Sum(l=>l.AmountMinor));
        var a=c.Data.Living!;
        Assert.True(a.Reserve>=a.Allocated[4]&&a.Reserve>0);
        Assert.Equal(c.Income-c.Tax,a.Savings+a.Reserve+c.Data.Wallet.Sum());
        Assert.Equal(0,c.Paid+c.Error);
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="SalesTax");
    }

    [Theory]
    [InlineData("bread",50,0,1)]
    [InlineData("cheese",600,1,4)]
    [InlineData("pastry",65,2,1)]
    public void FiniteShelvesMeetBasicNeedsAndReplaceOnlyPartOfMissingFood(string item,long price,int category,int portions)
    {
        var d=World();
        var s=new GameSession(new(d));
        s.AdvanceTo(300);
        var stall=Stock(s,1,item,8);
        Step(s,Sale(stall,item,price));
        var previous=s.Engine.Community()!.Data.Living!;
        long end=(s.Engine.Tick/100+1)*100;
        var copy=Resume(s);
        s.AdvanceTo(end);
        copy.AdvanceTo(end);
        var c=s.Engine.Community()!;
        var a=c.Data.Living!;
        long units=a.Units.Sum()-previous.Units.Sum();
        Assert.InRange(units,1,8);
        Assert.True(a.Covered[category]>previous.Covered[category]);
        Assert.InRange(a.Portions.Sum()-previous.Portions.Sum(),units,units*portions);
        Assert.Equal(a.Units.Sum(),s.Engine.Inspect().Flows.Single(f=>f.ItemId==item).FinalUse);
        Assert.Equal(a.Covered.Sum()+c.Data.Demand.Sum()+c.Data.Unmet.Sum(),a.Needs.Sum());
        if(item=="cheese")Assert.True(a.Substituted.Sum()>0);
        Assert.Equal(0,c.Error);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(d,s.CommandTape,end).Engine.ComputeStateHash());
        Resume(s);
    }
}

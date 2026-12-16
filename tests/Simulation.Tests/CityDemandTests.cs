using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class CityDemandTests
{
    private static ScenarioDefinition City(CityDemandRules? policy = null, long treasury = 20000)
    {
        var world = Fixtures.Cycle();
        return world with
        {
            Population = 12,
            StartingTreasuryMinor = treasury,
            Items = [world.Items[0], new("bread", 1, 25)],
            Recipes = [world.Recipes[0] with { OutputItem = "bread", OutputQuantity = 8, EnergyPerBatchMinor = 0 }],
            CapitalOffers = [],
            CapitalDemand = new(new(10,0), PeriodTicks: 20, BootstrapBaseBudgetMinor: 500, OrderTtlTicks: 60),
            Economy = new(CityDemand: policy ?? new(PeriodTicks: 40))
        };
    }

    private static GameSession Bake(CityDemandRules? rules = null, long treasury = 20000)
    {
        var s = Fixtures.Session(City(rules, treasury));
        Fixtures.Supply(s);
        Fixtures.Command(s, new(ActionKind.SetProductionEnabled, Enterprise:new(1), Enabled:true));
        s.AdvanceTo(40);
        var player = s.Engine.Observe(new(1));
        Assert.Equal("Accepted", LandContentFixtures.Reason(s, new(ActionKind.Transfer, ItemId:"bread",Quantity:8,
            Source:player.OwnEnterprises[0].OutputId, Destination:player.Participant.InventoryId)));
        return s;
    }

    private static GameAction Sell(bool municipal = false, long limit = 0) =>
        new(ActionKind.SellCityGoods, ItemId:"bread", Quantity:8, OfferId:municipal ? 2 : 1, UnitPriceMinor:limit);

    [Fact]
    public void ActualIncomeIsTheOnlySourceAndASaleUsesTheSameFoodOnce()
    {
        var s = Bake();
        var before = s.Engine.CityDemand!;
        Assert.Equal(s.Engine.Ledger().Where(l => l.Reason == "Wages").Sum(l=>l.AmountMinor), before.EarnedMinor);
        Assert.Equal(before.EarnedMinor * 4 / 10, before.BudgetMinor);
        Assert.Equal("NotAvailable", LandContentFixtures.Reason(s, Sell(limit:1000)));
        Assert.Equal("Accepted",LandContentFixtures.Reason(s,Sell()));
        var after = s.Engine.CityDemand!;
        Assert.Equal(3, after.ResidentConsumed);
        Assert.Equal(0, after.Unmet);
        Assert.Equal(before.BudgetMinor - after.ResidentPaidMinor, after.BudgetMinor);
        Assert.Equal(after.ResidentPaidMinor, s.Engine.GoodsSalesMinor(new(1)));
        Assert.Equal(3, s.Engine.Inspect().Flows.Single(f=>f.ItemId=="bread").FinalUse);
        Assert.Equal(5, Fixtures.Count(s,s.Engine.Observe(new(1)).Participant.InventoryId,"bread"));
        Assert.Equal("NotAvailable",LandContentFixtures.Reason(s,Sell(true)));
        Assert.Equal("NotAvailable",LandContentFixtures.Reason(s,Sell()));
        s.AdvanceTo(60);
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(s));
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(City(),[..s.CommandTape],s.Engine.Tick).Engine.ComputeStateHash());
    }

    [Fact]
    public void EmptyTreasuryAndZeroShareCannotPurchaseEvenWhenFoodExists()
    {
        var s = Bake(new(WagePercent:0,PeriodTicks:40),0);
        Assert.Empty(s.Engine.CityDemand!.Offers);
        Assert.Equal("NotAvailable",LandContentFixtures.Reason(s,Sell(true)));
        Assert.Equal("NotAvailable",LandContentFixtures.Reason(s,Sell()));
        Assert.Equal(0,s.Engine.GoodsSalesMinor(new(1)));
    }

    [Fact]
    public void StockIsBoundedAndIssuedAtNextPeriodEvenAcrossRestore()
    {
        var s = Bake(new(PeriodTicks:40,ReserveLimit:1,TargetedAid:false));
        Assert.Equal("Accepted", LandContentFixtures.Reason(s,Sell(true)));
        var b = s.Engine.CityDemand!;
        Assert.Equal(1,b.Reserve);
        Assert.Equal(0,b.AidConsumed);
        Assert.Equal(25,b.AidPaidMinor);
        Assert.Equal("NotAvailable",LandContentFixtures.Reason(s,Sell(true)));
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(s));
        s.AdvanceTo(80); copy.AdvanceTo(80);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        b = copy.Engine.CityDemand!;
        Assert.Equal(0,b.Reserve);
        Assert.Equal(1,b.AidConsumed);
        Assert.Equal(2,b.Unmet);
        Assert.Equal(1,b.AidPurchased);
    }

    [Fact]
    public void AidAtCounterReducesHouseholdQuotaAndProtectsMoney()
    {
        var s = Bake(new(PeriodTicks:40,ReserveLimit:0));
        Assert.Equal("Accepted",LandContentFixtures.Reason(s,Sell(true)));
        Assert.Equal("Accepted",LandContentFixtures.Reason(s,Sell()));
        var b=s.Engine.CityDemand!;
        Assert.Equal(1,b.AidConsumed);
        Assert.Equal(2,b.ResidentConsumed);
        Assert.Equal(0,b.Unmet);
        Assert.Equal(b.ResidentPaidMinor + b.AidPaidMinor,s.Engine.GoodsSalesMinor(new(1)));
        Assert.Equal(b.Need,b.ResidentConsumed+b.AidConsumed+b.Missed);
        Assert.Equal(b.EarnedMinor,s.Engine.Inspect().Accounts.Single(a=>a.Kind=="WagesSink").BalanceMinor+b.ResidentPaidMinor);
    }

    [Fact]
    public void UnsatisfiedDemandCannotCreateMoneyOrFreeFood()
    {
        var s=Fixtures.Session(City());
        s.AdvanceTo(160);
        Assert.True(s.Engine.CityDemand!.Missed>0);
        Assert.Empty(s.Engine.CityDemand.Offers);
        Assert.Equal(0,s.Engine.CityDemand.FundedMinor);
        Assert.All(s.Engine.Inspect().Flows,f=>Assert.Equal(0,f.FinalUse));
        Assert.Throws<ArgumentException>(()=>new EconomicRules(CityDemand:new(WagePercent:101)).Validate());
    }
}

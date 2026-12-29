using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;

namespace Simulation.Tests;

public sealed partial class CityDevelopmentTests
{
    [Fact]
    public void TechnologyReviewKeepsSiteAndControllerStateUntouched()
    {
        var session = new GameSession(new(Start("food",3,economy:DevelopmentProfile())));
        var agent = new EntrepreneurController(Settings,"V18");
        var raw = session.Engine.ObserveController(agent.Actor,true);
        var b = new Business(raw,Settings,agent.Memory);
        var before = agent.Capture().StateJson;
        var type=raw.BuildingTypes.Single(t=>t.Id=="electronics");
        var site = GrowthMemory.TrialSite(b,type);
        Assert.NotNull(site);
        Assert.Contains(site.Position,raw.Development!.BuildAnchors);
        Assert.Null(site.BuildingId);
        Assert.Null(site.ReservedBy);
        Assert.Equal(before,agent.Capture().StateJson);
        var unavailable=raw with
        {
            Plots=[..raw.Plots.Select(p=>p with { ReservedBy=new ParticipantId(2) })]
        };
        Assert.Null(GrowthMemory.TrialSite(new(unavailable,Settings,agent.Memory),type));
        Assert.Equal(before,agent.Capture().StateJson);
    }

    [Fact]
    public void TechnologyReviewPricesInboundAndReturnToActualSite()
    {
        // Отдельные учебные и повторяющиеся рейсы. Обратный путь длиннее.
        Cell origin=new(87,16), port=new(113,12), shop=new(109,19);
        TechnologyTrip[] trips=[new("plank",shop,2,true),new("copper",port,3,false),
            new("glass",shop,1,false),new("prochip",port,1,false)];
        long Time(Cell a,Cell b) => a==origin ? b==port?50:40 : b==origin ? a==port?51:44 : 1000000;
        var result=TechnologyTrip.Times(origin,trips,Time);
        Assert.Equal((168L,488L),result);
        Assert.Null(TechnologyTrip.Times(origin,trips,(a,b)=>a==shop ? 1000000 : Time(a,b)));
    }

    [Fact]
    public void CapacityReviewRequiresDevelopmentAndExcludesTheStockExperiment()
    {
        var p=new PortfolioMemory {CapacityReview=true};
        Assert.False(p.Valid());
        p.Stable=true;
        p.CityStrategy="H";
        p.Development=true;
        Assert.True(p.Valid());
        p.StockReview=true;
        Assert.False(p.Valid());
        p.CapacityReview=false;
        Assert.True(p.Valid());
        Assert.DoesNotContain("capacityReview",System.Text.Json.JsonSerializer.Serialize(p,SimulationJson.Options));
    }

    [Fact]
    public void InvestmentSeparatesRecurringDemandFromOneExpiringOrder()
    {
        ObservationWindow Window(long period,long funded)=>new("steel",period,0,1,0,0,funded,0);
        ObservationWindow[] once=[Window(1,12), Window(2,0), Window(3,0)];
        ObservationWindow[] repeated=[Window(1,12), Window(2,12), Window(3,0)];
        static long Share(long live,ObservationWindow[] history,long rivals=0) =>
            GrowthMemory.OrderShare(live,history,x=>x.PublicNeed,rivals);
        Assert.Equal(0,Share(0,once));
        Assert.Equal(12,Share(12,once));
        Assert.Equal(8,Share(0,repeated));
        Assert.Equal(4,Share(8,repeated,1));
        Assert.Equal(3,Share(8,repeated,2));
    }

    [Fact]
    public void SpeedPaybackDependsOnSalesAndSuppliesButSavingsDoNotRequireExtraUnits()
    {
        var full=new CapacityHistory{Samples=100,Running=100};
        var hungry=new CapacityHistory{Samples=100,Running=10,Starved=90};
        var idle=new CapacityHistory{Samples=100,Running=10};
        Assert.Equal(600,GrowthMemory.RealizableGain(600,1200,12,24,full,0,100));
        Assert.Equal(60,GrowthMemory.RealizableGain(600,1200,12,24,hungry,100,100));
        Assert.Equal(60,GrowthMemory.RealizableGain(600,1200,12,24,idle,0,100));
        Assert.Equal(330,GrowthMemory.RealizableGain(600,1200,12,24,idle,50,100));
        Assert.Equal(600,GrowthMemory.RealizableGain(600,1200,12,12,hungry,0,100));
        Assert.Equal(-20,GrowthMemory.RealizableGain(-20,1200,12,24,full,100,100));
    }

    [Fact]
    public void OneInternalCustomerDoesNotProtectExternalSalesFromRivals()
    {
        Assert.Equal(1000,PortfolioMemory.EntryYield(1000,10,0,0));
        Assert.Equal(500,PortfolioMemory.EntryYield(1000,10,0,2));
        Assert.Equal(550,PortfolioMemory.EntryYield(1000,10,1,2));
        Assert.Equal(1000,PortfolioMemory.EntryYield(1000,10,10,2));
        Assert.Equal(-50,PortfolioMemory.EntryYield(-50,10,1,2));
    }
}

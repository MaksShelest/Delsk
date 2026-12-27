using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed partial class CityDevelopmentTests
{
    [Fact]
    public void TimeValueCountsOnlyUsableSeconds()
    {
        var s=new GameSession(new(Prepared()));
        var agent=new EntrepreneurController(Settings,"V15");
        var p=agent.Memory.Portfolio!;
        p.LastTick=2999;
        for(int i=0;i<12;i++)
            p.Windows.Add(new(){Period=i,Travel=250,Interventions=2,Paid=9000,BalanceChange=i==4?900000:5000});
        var full=View(s,agent);
        long cash=full.Cash;
        Assert.Equal(1200,full.Opportunity.PerMinute);
        Assert.Equal(400,full.TimeCost(30)-200);
        Assert.Equal(0,full.TimeCost(0));
        Assert.Equal(cash,full.Cash);
        foreach(var w in p.Windows) w.Interventions=0;
        Assert.Equal(0,View(s,agent).TimeCost(30));
        foreach(var w in p.Windows) { w.Interventions=2; w.Available=200; w.Travel=50; }
        Assert.InRange(View(s,agent).TimeCost(30),1,199);
        Assert.Equal(500,View(s,new(Settings,"V14")).TimeCost(30));
        Assert.Equal(1200,full.Opportunity.PerMinute);
    }

    [Fact]
    public void EfficiencyCheckpointKeepsTheArmAndRejectsAnUnknownOne()
    {
        var agent=new EntrepreneurController(Settings,"V15");
        agent.Memory.Portfolio!.EfficiencyStage="D";
        var restored=Assert.IsType<EntrepreneurController>(AlgorithmPolicies.Restore(agent.Capture()));
        Assert.Equal(EntrepreneurController.EfficiencyKind,restored.Capture().Kind);
        Assert.Equal("D",restored.Memory.Portfolio!.EfficiencyStage);
        Assert.True(restored.Memory.Portfolio.Dispatch);
        Assert.False(restored.Memory.Portfolio.InvestmentReview);
        agent.Memory.Portfolio.EfficiencyStage="unknown";
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(agent.Capture()));
    }

    [Fact]
    public void OneShotRouteReleasesVehicleAndDoesNotRunTwice()
    {
        var s=new GameSession(new(Prepared(level:3,shop:2)));
        var shop=Shop(s);
        Do(s,Sale(shop,"bread",9000));
        Do(s,new(ActionKind.ParkHandcart));
        var truck=SupplyTransportTests.Truck(s);
        var from=Line(s).OutputId;
        Produce(s,1,"flour",2,"bake_bread");
        var route=new Itinerary("Один рейс",[new([new(from.Value,"bread",true,3)]),
            new([new(shop.InputId.Value,"bread",false)])],false,ReturnHome:true);
        Do(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:route));
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)==null,1500);
        var job=Assert.Single(s.Engine.Inspect().Logistics);
        Assert.False(job.Enabled);
        Assert.False(job.InboundEnabled);
        Assert.Empty(job.Queue);
        Assert.Equal(3,Count(s,from,"bread"));
        Assert.Equal(0,Count(s,truck.CargoInventory,"bread"));
        Assert.Equal(3,Count(s,shop.InputId,"bread"));
        Replay(s);
    }
}

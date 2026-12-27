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
    public void PaidImportHasOnePaymentAndOnePhysicalDelivery()
    {
        var s=new GameSession(new(Prepared(level:3)));
        Do(s,new(ActionKind.ParkHandcart));
        var truck=SupplyTransportTests.Truck(s);
        var agent=new EntrepreneurController(Settings,"V15");
        Do(s,new(ActionKind.SetRecipe,Enterprise:Line(s).Id,RecipeId:"bake_bread"));
        Move(s,s.Engine.Configuration().CapitalDemand!.Terminal);
        Do(s,new(ActionKind.BuyImport,ItemId:"flour",Quantity:2));
        var b=View(s,agent);
        var l=b.Lines[0];
        var at=b.Store(b.O.ProductionContent!.Pickup!.Value);
        long initial=Count(s,l.Input.Id,"flour");
        var options=new Options(b,null);
        Assert.False(PickupRoutes.Paid(b,options,l,at,l.Input,"flour",2,0,10000));
        Assert.True(PickupRoutes.Paid(b,options,l,at,l.Input,"flour",2,1000,10000));
        var choice=options.Select(b.Tick+5).Item1;
        Assert.Equal("DispatchPaid",choice.Goal);
        Do(s,Assert.Single(choice.Steps));
        var pending=View(s,agent);
        var duplicate=new Options(pending,null);
        Assert.True(PickupRoutes.Paid(pending,duplicate,l,at,l.Input,"flour",2,1000,10000));
        Assert.Empty(duplicate.Candidates);
        var copy=Resume(s);
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)==null,1500);
        copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(initial+2,Count(s,l.Input.Id,"flour"));
        Assert.Equal(0,Count(s,truck.CargoInventory,"flour"));
        Assert.Equal(0,Count(s,at.Id,"flour"));
        Assert.Single(s.Engine.Ledger(),x=>x.Reason=="ImportPurchase");
        Assert.Contains(s.Engine.Ledger(),x=>x.Reason=="LogisticsWages");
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

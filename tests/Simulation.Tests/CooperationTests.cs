using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed partial class CityDevelopmentTests
{
    [Fact]
    public void CooperationIsExplicitAndSurvivesRestore()
    {
        var c=new EntrepreneurController(Settings,"V15.1").Capture();
        Assert.Equal(EntrepreneurController.CooperativeKind,c.Kind);
        var agent=Assert.IsType<EntrepreneurController>(AlgorithmPolicies.Restore(c));
        Assert.True(agent.Memory.Portfolio!.Cooperative);
        Assert.True(agent.Memory.Portfolio.Dispatch);
        Assert.Equal(c.StateJson,agent.Capture().StateJson);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(c with {Kind=EntrepreneurController.EfficiencyKind}));
        foreach(string name in new[]{"V14","V15"})
            Assert.False(new EntrepreneurController(Settings,name).Memory.Portfolio!.Cooperative);
    }

    [Fact]
    public void PassiveSalesDoNotPayForPersonalTravel()
    {
        var s=new GameSession(new(Prepared()));
        var agent=new EntrepreneurController(Settings,"V15.1");
        for(int i=0;i<12;i++)
            agent.Memory.Portfolio!.Windows.Add(new(){Period=i,Travel=250,Interventions=2,Paid=90000,BalanceChange=50000});
        Assert.Equal(0,View(s,agent).TimeCost(30));
        var job=new OwnerValue(OwnerValue.Personal(1200,100,1),1200,100,1,1,4);
        Assert.Equal(400,job.Cost(30)-200);
        Assert.Equal(0,OwnerValue.Personal(1200,0,0));
    }

    [Fact]
    public void DemandAndReservationsBoundTheSeries()
    {
        long horizon=Series.Horizon(30,15,80,100);
        Assert.Equal(300,horizon);
        Assert.Equal(45,5*Series.Cycles(30,horizon,80,100,9,20,20,1));
        Assert.Equal(3,Series.Cycles(30,horizon,80,100,9,3,20,1));
        Assert.Equal(2,Series.Cycles(30,horizon,80,100,9,20,2,1));
        Assert.Equal(0,Series.Cycles(30,horizon,80,100,0,20,20,1));
        Assert.Equal(500,Series.Horizon(15,400,80,100));
        Assert.Equal(100,Series.Horizon(10,4,0,100));
        Assert.False(Series.Wait(1,5,4,10,20,5));
        Assert.True(Series.Wait(1,5,20,80,20,5));
        var need=new Shortage(null!,"steel",5,15,100,10,45,20,2000);
        Assert.Equal(10,need.Missing);
    }

    [Fact]
    public void ReplacingSalesWithInternalUseKeepsAllBatchCosts()
    {
        // Из выручки 120 и расходов 90. Покупка за 8 выгоднее, за 11 дороже.
        Assert.Equal(-10,PortfolioMemory.InternalReturn(30,120,10,10,8));
        Assert.Equal(20,PortfolioMemory.InternalReturn(30,120,10,10,11));
        Assert.Equal(10,PortfolioMemory.InternalReturn(30,120,10,5,8));
    }

    [Fact]
    public void DelegatedSeriesHonoursBudgetAndRestores()
    {
        var s=new GameSession(new(Prepared()));
        var line=Line(s);
        Do(s,new(ActionKind.BuyLogistics,Enterprise:line.Id));
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:line.Id,
            Mandate:new(50000,5000,3000,StockMode.Series,Capital:true){Planned=true}));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true));
        for(int i=0;i<400;i++) s.Step();
        var e=s.Engine.Observe(new(1)).OwnEnterprises.Single(x=>x.Id==line.Id);
        Assert.InRange(e.Delegation!.SpentMinor,1,50000);
        Assert.Contains(s.Engine.EventsSince(0),x=>x.Type=="ImportPurchased" && x.Quantity>1);
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
    }
}

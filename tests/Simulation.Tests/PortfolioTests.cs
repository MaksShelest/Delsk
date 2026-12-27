using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed partial class PortfolioTests
{
    private static readonly ControllerSettings Settings=new(1,"wood",Difficulty:NpcDifficulty.Medium,
        NegotiationsEnabled:true,FutureContractsEnabled:true);
    private static GameSession City()=>new(new(Start("woodworking",1,economy:IndustrialProgressionTests.Profile())));
    private static Business View(GameSession s,EntrepreneurController agent) =>
        new(s.Engine.ObserveController(agent.Actor,true),Settings,agent.Memory);

    [Fact]
    public void TimeWindowsAreDisjointAndNoActionIsNotSpareTime()
    {
        var s=City();
        var agent=new EntrepreneurController(Settings,"V13");
        var p=agent.Memory.Portfolio!;
        var o=s.Engine.ObserveController(agent.Actor,true);
        var state=new EntrepreneurState(Settings,agent.Memory);
        for(int i=0;i<6000;i++)
        {
            state.LastWait=i%2==1?"Unavailable":"";
            p.Observe(o with {Tick=i,Participant=o.Participant with { Destination=i%4==0 ? new Cell(1,2):null }},state);
        }
        foreach(var n in new[]{1000,3000,5000})
        {
            var a=p.Budget(n);
            Assert.Equal(n,a.Ticks);
            Assert.Equal(n/4,a.Travel);
            Assert.Equal(n/2,a.Blocked);
            Assert.Equal(n/4,a.Available);
        }
        var snap=agent.Capture();
        var copy=EntrepreneurController.Restore(snap);
        Assert.Equal(p.Budget(),copy.Memory.Portfolio!.Budget());
        Assert.Throws<CheckpointException>(()=>EntrepreneurController.Restore(snap with {Kind=EntrepreneurController.IndustrialKind}));
        var old=new EntrepreneurController(Settings,"V12").Capture();
        Assert.DoesNotContain("portfolio",old.StateJson);
        Assert.Equal(old.StateJson,EntrepreneurController.Restore(old).Capture().StateJson);
    }

    [Theory]
    [InlineData(true,"OwnerCapacity")]
    [InlineData(false,"Feasible")]
    public void SameProfitableProjectCompetesWithExistingWork(bool busy,string result)
    {
        var b=View(City(),new EntrepreneurController(Settings,"V13"));
        var p=b.Portfolio!;
        p.LastTick=2999;
        for(int i=0;i<12;i++)
            p.Windows.Add(new(){Period=i,Travel=busy?225:60,Handling=25,Available=busy?0:165,Paid=15000,BalanceChange=2000});
        var line=b.Lines[0];
        b.Lines[0]=line with { Paid=10,Stalled=0,Full=false,Held=0,
            Workshop=line.Workshop with {CompletedBatches=20,Enabled=true}};
        var r=b.O.Map.Recipes.First(x=>x.Uses(line.Product));
        var test=p.Expansion(b,r,10,12000,160,40,24000,30000,20000,1000,0);
        Assert.Equal(result,test.Reason);
        Assert.Equal(!busy,test.Spare>=test.Attendance);
        Assert.True(test.Net>0);
        if(!busy)
            Assert.Equal("ContinueBusiness",p.Expansion(b,r,10,1,160,40,24000,30000,20000,1000,0).Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectsSiteAndRestoresPrivateAlternatives(bool automated)
    {
        var s=City();
        if(automated) SupplyTransportTests.Truck(s);
        var agent=new EntrepreneurController(Settings,"V13");
        var b=View(s,agent);
        var o=b.O;
        var type=o.BuildingTypes.First(t=>t.Id=="woodworking");
        var recipe=o.Map.Recipes.First(x=>x.Id==type.Levels[0].RecipeId);
        var candidates=o.Plots.Where(p=>o.Development!.BuildAnchors.Contains(p.Position) &&
            p.BuildingId==null && p.OwnerId==null && p.ReservedBy==null).OrderBy(p=>p.Id.Value).ToArray();
        var plan=agent.Memory.Portfolio!;
        var selected=Assert.Single(plan.Rank(b,type,recipe,candidates,0));
        Assert.Equal(3,plan.Location!.Choices.Length);
        Assert.Equal(selected.Id.Value,plan.Location.Choices.MinBy(p=>p.ScoreMinor)!.Plot);
        if(automated) Assert.Equal(100,plan.Location.AutomationPercent);
        var other=EntrepreneurController.Restore(agent.Capture()).Memory.Portfolio!;
        var fallback=Assert.Single(other.Rank(b,type,recipe,candidates.Where(p=>p.Id!=selected.Id).ToArray(),0));
        Assert.Equal(plan.Location.Choices[1].Plot,fallback.Id.Value);
        Assert.Equal(1,other.Option);
        Assert.Equal(0,plan.Option);
        Assert.Equal(o.Plots,s.Engine.ObserveController(agent.Actor,true).Plots);
    }
}

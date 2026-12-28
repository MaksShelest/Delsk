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

    [Theory]
    [InlineData(true,"BuyLocal","V13")]
    [InlineData(false,"BuyImport","V13")]
    [InlineData(true,"BuyLocal","V15")]
    [InlineData(false,"BuyImport","V15")]
    [InlineData(true,"BuyLocal","V15.1")]
    [InlineData(false,"BuyImport","V15.1")]
    public void CompareSameLotAtShopAndPort(bool cheap,string result,string generation)
    {
        var s=City();
        var agent=new EntrepreneurController(Settings,generation);
        var o=s.Engine.ObserveController(agent.Actor,true);
        var port=o.ProductionContent!;
        const string item="plank";
        long price=port.Rules.Imports.Single(x=>x.ItemId==item).UnitPriceMinor;
        var offer=new Listing(new(102,item,cheap?price/2:price*2,true,null,null),2,port.Terminal,1,6,6,0,0,0,0);
        o=o with {Retail=o.Retail! with {Offers=[offer]}};
        var b=new Business(o,Settings,agent.Memory);
        var l=b.Lines[0];
        var options=new Options(b,null);
        var reports=new List<PortfolioSample>();
        b.Portfolio!.Report=reports.Add;
        MarketSourcing.Compare(b,options,l,l.Input,item,4,4,0,"WorkshopMaterials",false,b.Cash,
            false,q=>q*price*3);
        var choice=options.Select(b.Tick+5).Item1;
        Evidence(result,new {offer,price,reports,choice.Goal});
        Assert.Equal(result,choice.Goal);
    }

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
        Evidence("expansion-"+result,new {test,window=p.Budget()});
        Assert.Equal(result,test.Reason);
        Assert.Equal(!busy,test.Spare>=test.Attendance);
        Assert.True(test.Net>0);
        if(!busy)
            Assert.Equal("ContinueBusiness",p.Expansion(b,r,10,1,160,40,24000,30000,20000,1000,0).Reason);
    }

    [Theory]
    [InlineData(true,"gravel",false)]
    [InlineData(false,"gravel",false)]
    [InlineData(true,"flour",false)]
    [InlineData(false,"flour",false)]
    [InlineData(true,"flour",true)]
    [InlineData(false,"flour",true)]
    public void GrowthChoosesNewSiteOnlyWhenOwnerCanOperateIt(bool busy,string item,bool preserveBread)
    {
        // Контролируемая проекция успешного предприятия с тремя окнами спроса.
        var s=new GameSession(new(Start(item=="gravel"?"woodworking":"food",1,
            economy:IndustrialProgressionTests.Profile())));
        var agent=new EntrepreneurController(Settings,"V13");
        var observation=s.Engine.ObserveController(agent.Actor,true) with {Tick=2999};
        var b=new Business(observation,Settings,agent.Memory);
        agent.Memory.Economy!.FirstTick=0;
        var l=b.Lines[0];
        var mandate=new EnterpriseMandate(1000,0,800){Planned=true};
        long sold=preserveBread?120:10;
        if(preserveBread)
            agent.Memory.Sales.Add(new(l.Product,b.Tick/250,sold,sold*b.Base(l.Product)));
        b.Lines[0]=l with {Paid=sold,Stalled=0,Full=false,Held=0,
            Plant=l.Plant with {Delegation=new(mandate,"test",0,0,"Waiting")},
            Workshop=l.Workshop with {CompletedBatches=20,Enabled=true}};
        var p=b.Portfolio!;
        p.LastTick=2999;
        for(int i=0;i<12;i++)
            p.Windows.Add(new(){Period=i,Travel=busy?225:60,Handling=25,Available=busy?0:165,Paid=15000,BalanceChange=2000});
        for(int i=0;i<3;i++)
            b.Plan!.Observations.Add(new(item,i+9,0,1,50,100+i,50,0));
        List<PortfolioSample> reports=[];
        List<GrowthSample> growth=[];
        p.Report=reports.Add;
        agent.Memory.GrowthObserver=growth.Add;
        b.Industry!.Review(b);
        Evidence("growth-"+item+"-"+busy+"-"+preserveBread,new {busy,growth,reports,b.Plan!.Sector,b.Industry.Focus});
        if(item=="flour" && !preserveBread)
        {
            // На уже оплаченном оборудовании смена рецепта обходит новую стройку.
            Assert.Null(b.Plan.Sector);
            Assert.Equal("Product",b.Industry.Focus!.Kind);
            Assert.Equal(l.Id,b.Industry.Focus.Plant);
            Assert.Equal(item,b.Industry.Focus.Item);
        }
        else if(busy) Assert.Null(b.Plan.Sector);
        else
        {
            Assert.NotNull(b.Plan.Sector);
            Assert.Equal(item,b.Industry.Focus!.Item);
            Assert.Equal(item=="gravel"?"Diversify":"Vertical",b.Industry.Focus.Kind);
        }
        Assert.Contains(reports,r=>r.Item==item && r.Reason==(busy?"OwnerCapacity":"Feasible"));
    }

    [Fact]
    public void CommissionPreservesNewPlantTargetBeforeConsideringAnotherBuild()
    {
        var s=City();
        var agent=new EntrepreneurController(Settings,"V13");
        var b=View(s,agent);
        var l=b.Lines[0];
        var sector=b.O.Buildings.Single(x=>x.Id.Value==l.Id).TypeId;
        var growth=b.Industry!;
        b.Plan!.Sector=sector;
        growth.Focus=new(0,0,sector,"Vertical",l.Recipe.Id,l.Product,1,1,30000,20000,
            100,500,40,20,500,1500,24000,3000,6000,b.Cash);
        growth.Review(b);
        Assert.Null(b.Plan.Sector);
        Assert.Equal("Product",growth.Focus!.Kind);
        Assert.Equal(l.Id,growth.Focus.Plant);
        Assert.Equal(growth.Focus,EntrepreneurController.Restore(agent.Capture()).Memory.Production!.Industry!.Focus);
        var p=b.Portfolio!;
        p.LastTick=2999;
        for(int i=0;i<12;i++)
            p.Windows.Add(new(){Period=i,Travel=30,Available=220,Paid=15000,BalanceChange=2000});
        Assert.Equal("ExistingCapacity",p.Expansion(b,l.Recipe,10,12000,160,40,24000,30000,20000,1000,0).Reason);
    }

    [Theory]
    [InlineData(true,0)]
    [InlineData(false,0)]
    [InlineData(true,50)]
    [InlineData(false,50)]
    public void CompareConstructiblePlotsAcrossSectors(bool automated,int batches)
    {
        var s=City();
        if(automated)SupplyTransportTests.Truck(s);
        var o=s.Engine.ObserveController(new(1),true);
        if(!automated)o=o with { Fleet=null };
        var legacy=new Business(o,Settings,new EntrepreneurController(Settings,"V12").Memory);
        List<object> observed=[];
        int savings=0;
        foreach(var type in o.BuildingTypes.Where(x=>x.Kind==BuildingKind.Production))
        {
            var b=new Business(o,Settings,new EntrepreneurController(Settings,"V13").Memory);
            var recipe=o.Map.Recipes.First(x=>x.Id==type.Levels[0].RecipeId);
            if(batches>0)
                b.Industry!.Focus=new(o.Tick,0,type.Id,"Vertical",recipe.Id,recipe.OutputItem,1,1,0,0,
                    0,0,batches*recipe.OutputQuantity,batches,0,0,5000,0,0,0);
            var prior=Operations.Builder(legacy).DevelopmentCandidates(o,type.Id,legacy)
                .FirstOrDefault(x=>x.Goal=="BuildProduction")?.Steps.Last().Action;
            if(prior?.Kind!=ActionKind.BuyPlot)continue;
            var option=Operations.Builder(b).DevelopmentCandidates(o,type.Id,b)
                .FirstOrDefault(x=>x.Goal=="BuildProduction")?.Steps.Last().Action;
            if(option?.Kind!=ActionKind.BuyPlot)continue;
            var review=new PortfolioMemory();
            var old=o.Plots.First(x=>x.Id==prior.Plot);
            Assert.Single(review.Rank(b,type,recipe,[old],0));
            var previous=review.Location!.Choices[0];
            var chosen=b.Portfolio!.Location!.Choices[0];
            observed.Add(new {type.Id,previous,chosen});
            Assert.Equal(b.Portfolio.Location.Choices.Min(x=>x.ScoreMinor),chosen.ScoreMinor);
            if(previous.ScoreMinor>chosen.ScoreMinor)savings++;
        }
        Evidence((automated?"sectors-truck":"sectors-manual")+batches,new {savings,observed});
        Assert.NotEmpty(observed);
        if(!automated && batches==0)Assert.True(savings>0);
    }

    [Fact]
    public void CompetitorWinsAndTheSecondPlanBecomesAnActualPurchase()
    {
        var s=City();
        var agent=new EntrepreneurController(Settings,"V13");
        var b=View(s,agent);
        var o=b.O;
        var type=o.BuildingTypes.First(x=>x.Id=="woodworking");
        var recipe=o.Map.Recipes.First(x=>x.Id==type.Levels[0].RecipeId);
        var aim=Operations.Builder(b).DevelopmentCandidates(o,type.Id,b)
            .Single(x=>x.Goal=="BuildProduction").Steps.Last().Action.Plot;
        var original=agent.Memory.Portfolio!.Location!;
        var chosen=original.Choices[0];
        Assert.Equal(aim.Value,chosen.Plot);
        Move(s,chosen.Anchor,2);
        var secondSettings=Settings with {ActorId=2};
        var other=new EntrepreneurController(secondSettings,"V13");
        var rival=new Business(s.Engine.ObserveController(other.Actor,true),secondSettings,other.Memory);
        var lots=rival.O.Plots.Where(p=>original.Choices.Any(x=>x.Plot==p.Id.Value)).ToArray();
        // Конкурент рассматривает тот же короткий список.
        var contest=Assert.Single(rival.Portfolio!.Rank(rival,type,recipe,lots,0));
        Assert.Equal(aim,contest.Id);
        Do(s,new(ActionKind.BuyPlot,Plot:contest.Id),2);
        var copy=EntrepreneurController.Restore(agent.Capture());
        var revised=View(s,copy);
        var next=Operations.Builder(revised).DevelopmentCandidates(revised.O,type.Id,revised)
            .Single(x=>x.Goal=="BuildProduction").Steps.Last().Action;
        Assert.Equal(ActionKind.BuyPlot,next.Kind);
        Assert.Equal(original.Choices[1].Plot,next.Plot.Value);
        Move(s,original.Choices[1].Anchor);
        Do(s,next);
        Assert.Equal(1,View(s,copy).O.Plots.First(x=>x.Id==next.Plot).OwnerId?.Value);
        Evidence("contest",new {original,aim,next.Plot,copy.Memory.Portfolio!.Option,
            purchases=s.Engine.EventsSince(0).Where(x=>x.Type=="ParcelPurchased")});
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectsSiteAndRestoresPrivateAlternatives(bool automated)
    {
        var s=City();
        if(automated) SupplyTransportTests.Truck(s);
        var agent=new EntrepreneurController(Settings,"V13");
        var original=View(s,agent);
        var b=automated ? original : new Business(original.O with {Fleet=null},Settings,agent.Memory);
        var o=b.O;
        var type=o.BuildingTypes.First(t=>t.Id=="woodworking");
        var recipe=o.Map.Recipes.First(x=>x.Id==type.Levels[0].RecipeId);
        var candidates=o.Plots.Where(p=>o.Development!.BuildAnchors.Contains(p.Position) &&
            p.BuildingId==null && p.OwnerId==null && p.ReservedBy==null).OrderBy(p=>p.Id.Value).ToArray();
        var plan=agent.Memory.Portfolio!;
        var selected=Assert.Single(plan.Rank(b,type,recipe,candidates,0));
        Assert.Equal(3,plan.Location!.Choices.Length);
        var legacy=View(s,new EntrepreneurController(Settings,"V12"));
        var prior=Operations.Builder(legacy).DevelopmentCandidates(legacy.O,type.Id,legacy)
            .Single(x=>x.Goal=="BuildProduction").Steps.Last().Action.Plot;
        var oldSite=candidates.First(x=>x.Id==prior);
        var comparison=new PortfolioMemory();
        Assert.Single(comparison.Rank(b,type,recipe,[oldSite],0));
        Evidence(automated?"site-truck":"site-manual",new {legacy=comparison.Location,plan.Location});
        Assert.True(plan.Location.Choices[0].ScoreMinor<=comparison.Location!.Choices[0].ScoreMinor);
        Assert.Equal(selected.Id.Value,plan.Location.Choices.MinBy(p=>p.ScoreMinor)!.Plot);
        Assert.Equal(automated?100:0,plan.Location.AutomationPercent);
        Assert.True(plan.Location.Choices.Max(x=>x.ScoreMinor)>plan.Location.Choices[0].ScoreMinor);
        var other=EntrepreneurController.Restore(agent.Capture()).Memory.Portfolio!;
        var fallback=Assert.Single(other.Rank(b,type,recipe,candidates.Where(p=>p.Id!=selected.Id).ToArray(),0));
        Assert.Equal(plan.Location.Choices[1].Plot,fallback.Id.Value);
        Assert.Equal(1,other.Option);
        Assert.Equal(0,plan.Option);
        Assert.Equal(o.Plots,s.Engine.ObserveController(agent.Actor,true).Plots);
    }
}

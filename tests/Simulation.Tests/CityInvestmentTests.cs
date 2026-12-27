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
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShopProjectCompetesOnlyWithRepeatedDemand(bool demand)
    {
        var s=new GameSession(new(Prepared("dairy",3)));
        var shop=Shop(s);
        var line=Line(s);
        Import(s,line.OutputId,"cheese",75);
        Import(s,shop.InputId,"wood",10);
        Import(s,shop.InputId,"steel",2);
        Import(s,shop.InputId,"plank",2);
        foreach(string item in new[]{"steel","plank"})
        {
            Do(s,Sale(shop,item,3000));
            Do(s,Buy(shop,1,item,3000),2);
        }
        var agent=new EntrepreneurController(Settings,"V14");
        // Изолируем эффект прошлых наблюдений. Срочных заявок или текущих
        // витринных сигналов в обеих проекциях нет.
        if(demand)agent.Memory.Forecast!.Windows.Add(new("cheese",4500,10,s.Engine.Tick));
        var o=s.Engine.ObserveController(agent.Actor,true);
        var b=new Business(o with {Retail=o.Retail! with {ConsumerSignals=[],ConsumerOrders=[]}},Settings,agent.Memory);
        List<PortfolioSample> reports=[];
        b.Portfolio!.Report=reports.Add;
        ShopDevelopment.Review(b);
        var row=reports.Single(x=>x.Item=="cheese");
        Assert.True(demand?row.Reason=="Feasible":row.Reason=="NoRepeat",row.ToString());
        if (!demand)
        {
            Assert.Empty(agent.Memory.Proposals);
            return;
        }
        var options=new Options(b,null);
        Assets.Invest(b,options,Assert.Single(agent.Memory.Proposals));
        var selected=options.Select(b.Tick+5).Item1;
        Assert.Equal("UpgradeShop",selected.Goal);
        foreach(var cmd in selected.Steps)Do(s,cmd);
        Until(s,()=>Shop(s).Level==2);
        Assert.Equal(3,s.Engine.RetailOf(new(1))!.Slots(Shop(s).Level));
        Replay(s);
    }

    [Theory]
    [InlineData(15,85,"ExistingCapacity")]
    [InlineData(95,5,"Feasible")]
    public void MillExpansionCompetesWithResupply(int running,int starved,string expected)
    {
        var s=new GameSession(new(Prepared()));
        Do(s,new(ActionKind.SetRecipe,Enterprise:Line(s).Id,RecipeId:"mill_flour"));
        var agent=new EntrepreneurController(Settings,"V14");
        var b=View(s,agent);
        var l=b.Lines[0];
        var p=b.Portfolio!;
        p.LastTick=2999;
        for(int i=0;i<12;i++)
            p.Windows.Add(new(){Period=i,Travel=60,Handling=25,Available=165,Paid=15000,BalanceChange=2000});
        b.Lines[0]=l with {Paid=50,Stalled=0,Full=false,Held=0,
            Workshop=l.Workshop with {CompletedBatches=20,Enabled=true}};
        p.History.Add(new(){Id=l.Workshop.Id,Recipe=l.Recipe.Id,Samples=100,Starved=starved,Running=running,Completed=20});
        b.Forecast!.Windows.Add(new("flour",2000,3,b.Tick));
        List<PortfolioSample> reports=[];
        p.Report=reports.Add;
        var project=p.Expansion(b,l.Recipe,1000,12000,160,40,24000,30000,20000,1000,0,1000);
        Assert.Equal(expected,project.Reason);
        Assert.Contains(reports,x=>x.Reason==(starved>50?"SupplyFirst":"Shortage"));
    }

    [Fact]
    public void NewWorkshopCannotInheritPaidTechnologyOnCompletion()
    {
        var d=ProductionD3Tests.Prepared();
        var s=new GameSession(new(d with {Buildings=[..d.Buildings!.Select(b=>b with {Level=4})]}));
        ProductionD3Tests.Unlock(s);
        var cost=d.Economy!.ProductionContent!.Modernizations.First(m=>m.Version==2);
        ProductionD3Tests.Supply(s,cost.Materials);
        Move(s,ShopPosition());
        Do(s,new(ActionKind.ModernizeWorkshop,Enterprise:new(8),Quantity:2));
        s.AdvanceTo(s.Engine.ProductionContentOf(new(1))!.Projects.Single().EndTick);
        Do(s,new(ActionKind.SetRecipe,Enterprise:new(8),RecipeId:"saw_planks_v2"));
        var outfit=d.BuildingTypes!.Single(t=>t.Id=="woodworking").WorkshopOutfit!;
        ProductionD3Tests.Supply(s,outfit.Materials);
        Move(s,ShopPosition());
        Do(s,new(ActionKind.OutfitWorkshop,Enterprise:new(8)));
        var project=Line(s).Installations.Single();
        var copy=Resume(s);
        s.AdvanceTo(project.EndTick);
        copy.AdvanceTo(project.EndTick);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal("saw_planks_v2",Line(s).RecipeId);
        Assert.Contains(Line(s).Workshops,w=>w.RecipeId=="saw_planks");
        Do(s,new(ActionKind.SetRecipe,Enterprise:new(8),WorkshopId:project.Id,RecipeId:"saw_planks_v2"),ok:false);
        Replay(s);
        Cell ShopPosition()=>ProductionD3Tests.Factory(s).Position;
    }
}

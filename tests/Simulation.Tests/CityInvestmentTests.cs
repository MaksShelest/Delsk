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
    [InlineData(true,"V14")]
    [InlineData(false,"V14")]
    [InlineData(true,"V15")]
    [InlineData(false,"V15")]
    [InlineData(true,"V15.1")]
    [InlineData(false,"V15.1")]
    public void ShopProjectCompetesOnlyWithRepeatedDemand(bool demand,string generation)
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
        var agent=new EntrepreneurController(Settings,generation);
        // Изолируем эффект прошлых наблюдений. Срочных заявок или текущих
        // витринных сигналов в обеих проекциях нет.
        if(demand)agent.Memory.Forecast!.Windows.Add(new("cheese",4500,10,s.Engine.Tick));
        var o=s.Engine.ObserveController(agent.Actor,true);
        var b=new Business(o with {Retail=o.Retail! with {ConsumerSignals=[],ConsumerOrders=[]}},Settings,agent.Memory);
        List<PortfolioSample> reports=[];
        b.Portfolio!.Report=reports.Add;
        ShopDevelopment.Review(b);
        var row=reports.Single(x=>x.Item=="cheese" && x.Action=="ShopReview");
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
        if(project.Reason=="Feasible") BuildParallelMill(s);
    }

    // Сверх проверки решения проходим физическую цепочку. Заявки покупателя,
    // покупку участка и запуск второй мельницы задаёт тест.
    private static void BuildParallelMill(GameSession s)
    {
        var d=s.Engine.Configuration();
        var first=Line(s);
        Import(s,first.InputId,"grain",12);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:first.Id,Enabled:true));
        Until(s,()=>Line(s).CompletedBatches>=1);
        int working=0;
        for(int i=0;i<20;i++)
        {
            if(Line(s).Workshops.Single().BatchId!=0)working++;
            s.Step();
        }
        Assert.True(working>=10,working.ToString());
        Until(s,()=>Line(s).CompletedBatches>=6);
        for(int k=0;k<2;k++)
        {
            Do(s,new(ActionKind.OfferWholesale,Building:new(first.Id.Value),ItemId:"flour",Quantity:2,
                UnitPriceMinor:392,Wholesale:new(2,1,1000)));
            var order=s.Engine.RetailOf(new(2))!.Wholesale.Last().Order;
            Do(s,new(ActionKind.AcceptWholesale,ContractId:order.Id),2);
            Move(s,order.Position,2);
            Do(s,new(ActionKind.CollectWholesale,ContractId:order.Id,Quantity:2),2);
        }
        Assert.Equal(4*392,s.Engine.Ledger().Where(x=>x.Reason=="WholesalePayment").Sum(x=>x.AmountMinor));
        var site=d.Layout!.IndustrialLots.First(l=>d.Plots!.Where(p=>l.Cells.Contains(p.Position)).All(p=>p.OwnerId==null));
        var home=IndustrialParcels.TryFrame(site)!.Value.Anchor;
        Move(s,home);
        Do(s,new(ActionKind.BuyPlot,Plot:s.Engine.Inspect().Plots.Single(p=>p.Position==home).Id));
        var ground=s.Engine.Inspect().Inventories.Single(i=>i.Position==home &&
            i.OwnerId==new ParticipantId(1) && i.Id!=Carrier(s));
        var level=d.BuildingTypes!.Single(t=>t.Id=="food").Levels[0];
        foreach(var part in level.Materials)Import(s,ground.Id,part.ItemId,part.Quantity);
        Move(s,home);
        long cash=s.Engine.Observe(new(1)).Account.BalanceMinor;
        Do(s,new(ActionKind.Build,BuildingTypeId:"food",Target:home));
        Assert.True(s.Engine.Observe(new(1)).Account.BalanceMinor<=cash-level.PriceMinor);
        s.AdvanceTo(s.Engine.DevelopmentOf(new(1))!.Projects.Single().CompletesTick);
        var second=s.Engine.Observe(new(1)).OwnEnterprises.Single(e=>e.Id!=first.Id);
        if(second.RecipeId!="mill_flour")
            Do(s,new(ActionKind.SetRecipe,Enterprise:second.Id,RecipeId:"mill_flour"));
        Import(s,second.InputId,"grain",2);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:second.Id,Enabled:true));
        s.AdvanceTo(s.Engine.Tick+100);
        Assert.True(Count(s,second.OutputId,"flour")>0);
        Assert.Equal(2,s.Engine.Observe(new(1)).OwnEnterprises.Count(e=>e.RecipeId=="mill_flour"));
        Replay(s);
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

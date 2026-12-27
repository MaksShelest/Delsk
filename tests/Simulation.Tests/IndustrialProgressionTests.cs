using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class IndustrialProgressionTests
{
    internal static EconomyProfile Profile(int pace=4) =>
        IndustrialEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()),pace);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void EveryLevelRetainsItsEarlierRecipesAndNeverSlows(int pace)
    {
        var p=Profile(pace);
        var world=p.World;
        var rules=world.Rules.Workshops!;
        Assert.Equal(110,world.Recipes.Length);
        Assert.Equal(IndustrialEconomy.ProfileId,EconomyProfile.Read(
            System.Text.Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(p))).Id);
        int combinations=0;
        foreach(var type in world.BuildingTypes.Where(b=>b.Kind==BuildingKind.Production))
        foreach(var l in type.Levels)
        foreach(string id in l.UnlockedRecipes)
        {
            combinations++;
            var r=world.Recipes.Single(r=>r.Id==id);
            Assert.InRange(r.RequiredStaff,r.MinimumStaff,l.StaffCapacity);
            long ticks=rules.BatchTicks(r,l.Level);
            Assert.InRange(ticks,1,r.FullStaffTicks);
            if(l.Level==5)continue;
            Assert.Contains(id,type.Levels[l.Level].UnlockedRecipes);
            Assert.True(rules.BatchTicks(r,l.Level+1)<=ticks);
        }
        Assert.Equal(254,combinations);
        Assert.NotEqual(IndustrialEconomy.ProfileId,EconomyCatalog.Choices.Single(c=>c.IsCurrent).Id);
        _=new SimulationEngine(Start(level:1,economy:p));
    }

    [Fact]
    public void ActiveCycleRestoresAndOnlyOwnPaidProductsCreditExperience()
    {
        var s=new GameSession(new(Start("food",1,economy:Profile())));
        var line=Line(s);
        var shop=Shop(s);
        Do(s,new(ActionKind.SetShelf,Building:shop.Id,ItemId:"bread",Enabled:true,UnitPriceMinor:400));
        Import(s,shop.InputId,"bread",3);
        s.AdvanceTo(s.Engine.Tick+160);
        Assert.DoesNotContain(s.Engine.InspectDevelopment()!.Grants,g=>g.Source=="Paid");
        Import(s,line.InputId,"flour",4);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true));
        Until(s,()=>Line(s).BatchId!=0);
        var copy=Resume(s);
        s.AdvanceTo(s.Engine.Tick+100); copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(4,Line(s).CompletedBatches);
        long q=Count(s,line.OutputId,"bread");
        Assert.Equal(12,q);
        Move(s,Inventory(s,line.OutputId).Position);
        Do(s,new(ActionKind.Transfer,Source:line.OutputId,Destination:Carrier(s),ItemId:"bread",Quantity:q));
        Idle(s);
        Put(s,shop.InputId,"bread",q);
        s.AdvanceTo(s.Engine.Tick+350);
        var paid=s.Engine.InspectDevelopment()!.Grants.Where(g=>g.Source=="Paid").ToArray();
        Assert.InRange(paid.Sum(g=>g.Quantity),1,q);
        Assert.Equal(paid.Length,paid.DistinctBy(g=>g.SourceId).Count());
        var events=s.Engine.EventsSince(0);
        foreach(var g in paid)
            Assert.Contains(events,x=>x.Type=="IndustryExperienceEarned" && x.ReasonCode=="Paid" &&
                x.EntityId==events[(int)g.SourceId-1].EntityId && g.Tick==x.Tick);
        Replay(s);
    }

    [Fact]
    public void ConstructionIgnoresVehicleCargoOnTheSameCell()
    {
        var s=new GameSession(new(IntegratedSupplyTests.Prepared(Profile())));
        var o=s.Engine.ObserveController(new(1),true);
        var id=o.Fleet!.Vehicles.First().Vehicle.CargoInventory;
        var truck=o.Inventories.Single(i=>i.Id==id);
        var ground=truck with {Id=new(12345678)};
        var unknown=ground with {Id=new(12345679)};
        ControllerInventory? Resolve(params ControllerInventory[] stores) =>
            AlgorithmicController.BuildSiteInventory(o with {Inventories=[..stores]},ground.Position);
        Assert.Equal(ground,Resolve(truck,ground));
        Assert.Equal(ground,Resolve(ground,truck));
        Assert.Null(Resolve(truck));
        Assert.Null(Resolve(ground,unknown));
    }

    [Theory]
    [InlineData(true,true,false,0,false)]
    [InlineData(true,true,false,3,false)]
    [InlineData(true,false,false,3,false)]
    [InlineData(false,true,false,1,false)]
    [InlineData(false,false,false,1,true)]
    [InlineData(true,true,true,0,false)]
    [InlineData(true,true,true,1,true)]
    public void CheckingComponentsTwiceDoesNotReduceLegacyOrders(bool plan,bool operations,bool industrial,long paid,bool check) =>
        Assert.Equal(check,Agents.Algorithmic.Flow.CheckOtherInputs(plan,operations,industrial,paid));

    [Fact]
    public void OpportunityIsTheGreaterOfDisplacedProfitAndOwnerTime()
    {
        Assert.Equal(5000,GrowthMemory.Opportunity(1000,200,1,0));
        Assert.Equal(12000,GrowthMemory.Opportunity(40000,200,1,0));
        Assert.Equal(8000,GrowthMemory.Opportunity(1000,200,1,180));
        Assert.Equal(40000,GrowthMemory.Opportunity(40000,900,2,180));
    }

    [Fact]
    public void SavingsNoticeIsTemporaryCompetesAndDoesNotStackWithExistingOrders()
    {
        var policy=Profile().World.Rules.Industry!.City!.Policy!;
        var item=policy.Durables[0].Item;
        var offer=new CityOrder(item,4,9100,false);
        var forecast=new MarketOutlook(0,0,9500,25,1,1,900,0,"Active");
        Assert.Equal(forecast,OpportunityPolicy.Announced(forecast,policy,1,item,[offer]));
        long at=policy.DurablePeriod-policy.DurableWait;
        Assert.Equal(forecast,OpportunityPolicy.Announced(forecast,policy,at,item,[offer with { Municipal=true }]));
        Assert.Equal(forecast,OpportunityPolicy.Announced(forecast,policy,at,item,[]));
        var pending=OpportunityPolicy.Announced(forecast,policy,at,item,[offer]);
        Assert.Equal(2,pending.Volume(at));
        Assert.Equal(9100,pending.Ceiling);
        Assert.Equal(1,pending.Target(policy.DurablePeriod-1,10,100,8,1));
        Assert.Equal(0,pending.Volume(policy.DurablePeriod));
    }

    [Theory]
    [InlineData(0,8,90,0)]
    [InlineData(6701000,7,90,0)]
    [InlineData(6701000,8,19,0)]
    [InlineData(6701000,8,20,9)]
    [InlineData(6701000,9,20,0)]
    [InlineData(9200000,8,0,12)]
    public void WornPlantReportsOnlyActualShortfallWithoutConsumingCarry(long damage,long stock,int carry,long required)
    {
        var row=new ServiceRecord(1,"plant",2) {Damage=damage,Scrap=new() {["stone"]=carry}};
        var input=new Inventory(3,1,default,100);
        input.Stock["stone"]=stock;
        var recipe=new RecipeDefinition("test",Inputs:[new("stone",8)]);
        var part=SimulationEngine.MissingForWear(row,recipe,input);
        Assert.Equal(required,part?.Quantity??0);
        Assert.Equal(stock,input.Free("stone"));
        Assert.Equal(carry,row.Scrap["stone"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ActiveTrialReplenishesOnlyItsOwnConfirmedWearInput(bool sameWorkshop)
    {
        var s=new GameSession(new(Start(level:1,economy:Profile())));
        var settings=new ControllerSettings(1,"grain",Difficulty:NpcDifficulty.Medium);
        var agent=new EntrepreneurController(settings,"V12");
        var observed=s.Engine.ObserveController(agent.Actor,true);
        var line=Assert.Single(new Business(observed,settings,agent.Memory).Lines);
        var part=Assert.Single(line.Recipe.Ingredients);
        var shortage=new WearRequirement(line.Workshop.Id+(sameWorkshop?0:1),line.Recipe.Id,
            new(part.ItemId,part.Quantity+1));
        var view=observed with { Inventories=[..observed.Inventories.Select(x=>
            x.Id==observed.Participant.InventoryId ? x with {Stock=[new(part.ItemId,1,0)]} :
            x.Id==line.Input.Id ? x with {Stock=[new(part.ItemId,part.Quantity,0)]} : x)] };
        var b=new Business(view,settings,agent.Memory);
        var current=Assert.Single(b.Lines);
        b.Lines[0]=current with {Service=current.Service! with {WearInputs=[shortage]},
            Workshop=current.Workshop with {Enabled=true,ReasonCode="NoInputs"},Blocker="NoInputs"};
        var plan=b.Industry!;
        plan.Focus=new(b.Tick,line.Id,"food","Product",line.Recipe.Id,line.Product,
            1,1,0,0,0,0,1,1,0,1,1000,0,1,0);
        var options=new Options(b,null);
        plan.Execute(b,options);
        if (!sameWorkshop) { Assert.Empty(options.Candidates);return; }
        var restock=Assert.Single(options.Candidates);
        Assert.Equal("WearMaterial",restock.Details.Constraint);
        var move=restock.Steps.Last();
        Assert.Equal(ActionKind.Transfer,move.Kind);
        Assert.Equal(1,move.Quantity);
        Assert.Equal(line.Input.Id,move.Destination);
    }

    [Fact]
    public void SurplusReviewIsOptionalAndSurvivesControllerRestore()
    {
        var s=new GameSession(new(Start(level:1,economy:Profile())));
        var settings=new ControllerSettings(1,"grain",Difficulty:NpcDifficulty.Medium);
        var agent=new EntrepreneurController(settings,"V12");
        var observed=s.Engine.ObserveController(agent.Actor,true);
        var before=new Business(observed,settings,agent.Memory);
        var line=Assert.Single(before.Lines) with {Held=1000000};
        Assert.False(GrowthMemory.Surplus(before,line));
        Assert.False(agent.Memory.Trade!.Specialize);
        Assert.False(agent.Memory.Trade!.AnnouncedRetail);
        agent.Memory.Trade.Specialize=true;
        agent.Memory.Trade.AnnouncedRetail=true;
        agent.Memory.Trade.LimitSurplus=true;
        var restored=EntrepreneurController.Restore(agent.Capture());
        var b=new Business(observed,settings,restored.Memory);
        Assert.True(restored.Memory.Trade!.Specialize);
        Assert.True(restored.Memory.Trade!.AnnouncedRetail);
        Assert.True(GrowthMemory.Surplus(b,line));
        Assert.False(GrowthMemory.Surplus(b,line with {Held=0}));
        b.Plan!.Component=line.Product;
        Assert.False(GrowthMemory.Surplus(b,line));
    }

    [Fact]
    public void PracticeStopsEvenWhenUnsoldBatchesContinue()
    {
        var s=new GameSession(new(Start(level:1,economy:Profile())));
        var plant=Line(s);
        Import(s,plant.InputId,"flour",28);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        Until(s,()=>Line(s).CompletedBatches>=28,1500);
        var grants=s.Engine.InspectDevelopment()!.Grants.Where(g=>g.Owner==1 && g.Source=="Production").ToArray();
        Assert.Equal(28,grants.Length);
        Assert.Equal(600,grants.Sum(g=>g.Xp));
        Assert.Equal(0,grants[^1].Xp);
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
    }

    [Fact]
    public void CollectSpareFromOwnedLineBeforePayingForImports()
    {
        var d=Start(level:1,economy:Profile());
        var home=d.Buildings!.Single(x=>x.Id==102).Position;
        var lot=d.Layout!.IndustrialLots.Single(x=>x.Cells.Contains(home));
        d=d with
        {
            Plots=[..d.Plots!.Select(p=>lot.Cells.Contains(p.Position)?p with {OwnerId=1}:p)],
            Buildings=[..d.Buildings!.Select(b=>b.Id==102?b with {OwnerId=1}:b)]
        };
        var s=new GameSession(new(d));
        var target=new EnterpriseId(101);
        var donor=s.Engine.Inspect().Enterprises.Single(e=>e.Id.Value==102);
        Import(s,donor.InputId,"flour",10);
        Do(s,new(ActionKind.BuyLogistics,Enterprise:target));
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:target,Mandate:new(50000,5000,3000,Capital:true){Planned=true}));
        long start=s.Engine.Tick;
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:target,Enabled:true));
        bool Done()=>s.Engine.Observe(new(1)).OwnEnterprises.Single(e=>e.Id==target).CompletedBatches>0;
        while(!Done() && s.Engine.Tick<start+900)s.Step();
        Assert.True(Done());
        Assert.True(Count(s,donor.InputId,"flour")<10);
        Assert.DoesNotContain(s.Engine.EventsSince(0),e=>e.Tick>start && e.Type=="ImportPurchased" && e.ItemId=="flour");
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData(2,200)]
    [InlineData(14,300)]
    public void CompetitionIsExplicitAndKeepsTheOriginalTemplate(int npcs,int population)
    {
        var map=OrdinaryNewGameTests.Map(PlayMaps.LongTractV3);
        var settings=new OrdinaryGameOptions(npcs,Seed:42,SpecializationMode:"economic",ResearchPopulation:population);
        var d=OrdinaryNewGame.Resolve(map,Profile(),settings,vnextBalance:MapDesignTests.Balance()).Scenario;
        Assert.Equal(11,map.Layout!.MaxParticipants);
        Assert.Equal(population,d.Population);
        Assert.Equal(npcs+1,d.Participants.Select(p=>p.Position).Distinct().Count());
        Assert.Equal(npcs+1,d.Buildings!.Count(b=>b.TypeId=="shop"));
        Assert.All(d.Participants,p=>Assert.Equal(30000,p.CashMinor));
        Assert.Throws<ArgumentException>(()=>(settings with {ResearchPopulation=null}).Validate());
        Assert.Throws<ArgumentException>(()=>OrdinaryNewGame.Resolve(map,EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile()),
            settings,vnextBalance:MapDesignTests.Balance()));
    }
}

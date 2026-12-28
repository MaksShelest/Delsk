using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.FreeTradeTests;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed partial class CityDevelopmentTests
{
    internal static EconomyProfile StableProfile() =>
        StableCityEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));

    [Fact]
    public void StableCityRestoresIndependentController()
    {
        var saved=new EntrepreneurController(Settings,"V17").Capture();
        Assert.Equal(EntrepreneurController.StableKind,saved.Kind);
        var npc=Assert.IsType<EntrepreneurController>(AlgorithmPolicies.Restore(saved));
        var memory=npc.Memory.Portfolio!;
        Assert.True(memory.Stable);
        Assert.Equal("H",memory.CityStrategy);
        Assert.Null(memory.EfficiencyStage);
        Assert.False(memory.Cooperative);
        Assert.Equal(saved.StateJson,npc.Capture().StateJson);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(saved with {Kind=EntrepreneurController.CityKind}));
        foreach(var prior in new[]{"V14","V15","V15.1","V16"})
            Assert.DoesNotContain("\"stable\":",new EntrepreneurController(Settings,prior).Capture().StateJson);
    }

    [Fact]
    public void StableCityOnlyPaysEmergencyFreightForUsefulOutput()
    {
        var small=CollectionRoute.CollectionPolicy(12,30,225,65,0,2,0,9);
        Assert.False(small.Urgent);
        Assert.Equal(12,small.WaitTicks);
        Assert.True(CollectionRoute.CollectionPolicy(12,30,225,300,0,2,0,9).Urgent);
        var profile=StableProfile();
        var models=profile.World.Rules.Fleet!.Models;
        Assert.Contains(models,m=>m.Id=="sputnik_mini" && m.CapacityVolume==36 && m.PriceMinor==19000);
        Assert.Contains(models,m=>m.Id=="sputnik20" && m.CapacityVolume==100 && m.PriceMinor==35000);
        Assert.Equal(4,profile.World.Rules.Workshops!.IndustrialPace);
        var s=new GameSession(new(Start(economy:profile)));
        var npc=new EntrepreneurController(Settings,"V17");
        var b=View(s,npc);
        Assert.Equal(0,b.HaulTime(60));
        Assert.Equal(LocalTrade.TimeCost(60),b.TradeTime(60));
    }

    [Fact]
    public void StableCityCountsNewDemandAndNeverBudgetsPassiveIncome()
    {
        var c=new EntrepreneurController(Settings,"V17");
        var book=c.Memory.Production!.Repairs=new();
        Need Bid(long n)=>new(2,"spare",n,1020,0,false,n);
        for(int tick=0;tick<2000;tick+=20) book.Observe(tick,1,1,[Bid(9)],1020);
        book.Observe(2000,1,1,[Bid(9)],1020);
        Assert.Equal((0L,0L),book.Rate(0));
        book.Observe(2100,1,6,[Bid(18)],1020);
        book.Observe(3000,1,9,[Bid(21)],1020);
        book.Observe(4000,1,9,[Bid(21)],1020);
        Assert.Equal((2L,5L),book.Rate(0));
        Assert.Equal((2L,2L),book.Rate(1));
        var state=c.Capture();
        Assert.Equal(state.StateJson,AlgorithmPolicies.Restore(state).Capture().StateJson);
        Assert.Equal("OwnerCapacity",GrowthMemory.EntryConstraint(157121,63963,1653243,326,79,3,5,0,500));
        Assert.Equal("Feasible",GrowthMemory.EntryConstraint(176121,63963,1653243,30,79,4,5,326,390));
        Assert.Equal("Hiring",GrowthMemory.EntryConstraint(176121,63963,1653243,30,79,4,3,326,390));
        Assert.Equal("WorkingReserve",GrowthMemory.EntryConstraint(176121,63963,200000,30,79,4,5,326,390));
    }

    [Fact]
    public void StableCityMaintenanceCanReplacePurchasesWithoutRecipeInput()
    {
        var s=new GameSession(new(Start("food",3,economy:StableProfile())));
        var c=new EntrepreneurController(Settings,"V17");
        var b=new Business(s.Engine.ObserveController(c.Actor,true),Settings,c.Memory);
        Assert.DoesNotContain(b.Lines,l=>l.Recipe.Uses("spare"));
        var recipe=b.O.Map.Recipes.Single(r=>r.Id=="make_spare");
        var test=b.Portfolio!.Expansion(b,recipe,3,1000,0,120,24000,150000,1000,0,3);
        Assert.Equal(GrowthMemory.SupplyPrice(b,"spare"),test.OutsideMinor);
    }

    [Fact]
    public void StableCityPaysForSingleStageSpareWithoutAComponentContract()
    {
        var s=new GameSession(new(Start("machinery",1,economy:StableProfile())));
        var e=Line(s);
        var at=Inventory(s,e.OutputId).Position;
        long before=s.Engine.Observe(new(1)).Account.BalanceMinor;
        Produce(s,1,"steel",3,"make_spare");
        Assert.Equal(9,Count(s,e.OutputId,"spare"));
        Move(s,at);
        long after=s.Engine.Observe(new(1)).Account.BalanceMinor;
        Assert.True(before>after);
        Do(s,new(ActionKind.OfferWholesale,Building:new(e.Id.Value),ItemId:"spare",
            UnitPriceMinor:1020,Quantity:9,Wholesale:new(0,1,1000)));
        var lot=s.Engine.RetailOf(new(2))!.Wholesale.Single().Order;
        Move(s,at,2);
        Do(s,new(ActionKind.CollectWholesale,ContractId:lot.Id,ItemId:"spare",Quantity:9),2);
        Assert.True(s.Engine.Observe(new(1)).Account.BalanceMinor>before);
        Assert.Equal(9,Count(s,Carrier(s,2),"spare"));
        Assert.DoesNotContain(s.Engine.EventsSince(0),x=>x.Type=="KitSale");
        s.Engine.ValidateInvariants();
        Replay(s);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StableCityFinishesPaidLoadAfterRecipeSwitch(bool combined)
    {
        var s=new GameSession(new(Start(economy:StableProfile())));
        Do(s,new(ActionKind.ParkHandcart));
        var stall=Shop(s);
        var seller=Shop(s,2);
        Produce(s,1,"flour",2,"bake_bread");
        Do(s,Sale(stall,"bread",1500));
        Import(s,seller.InputId,"flour",2,2);
        Do(s,Sale(seller,"flour",800),2);
        Do(s,Buy(seller,2,"flour",800));
        var pickup=s.Engine.RetailOf(new(1))!.Waiting.Single().Inventory;
        var truck=SupplyTransportTests.Truck(s,combined?"sputnik_mini":"sputnik20");
        var plant=Line(s);
        FreightStop output=new([new(plant.OutputId.Value,"bread",true,3)]);
        FreightStop shop=new([new(stall.InputId.Value,"bread",false)]);
        FreightStop counter=new([new(pickup,"flour",true,2,Optional:combined)]);
        FreightStop home=new([new(plant.InputId.Value,"flour",false,Optional:combined)]);
        var plan=new Itinerary("Выдача",combined?[output,shop,counter,home]:[counter,home],false,ReturnHome:true);
        var mandate=new EnterpriseMandate(5000,1000,900,Capital:false,Fleet:true,Paused:!combined);
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:mandate));
        Do(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:plan));
        Until(s,()=>Count(s,truck.CargoInventory,"flour")==2);
        Do(s,new(ActionKind.SetRecipe,Enterprise:plant.Id,RecipeId:"mill_flour"));
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)?.State=="ReviewDestination");
        var prior=View(s,new EntrepreneurController(Settings,"V14"));
        var old=new Options(prior,null);
        Circuit.Review(prior,old);
        Assert.DoesNotContain(old.Candidates,p=>p.Goal=="FinishDelivery");
        var b=View(s,new EntrepreneurController(Settings,"V17"));
        var options=new Options(b,null);
        Circuit.Review(b,options);
        var finish=Assert.Single(options.Candidates,p=>p.Goal=="FinishDelivery");
        Do(s,Assert.Single(finish.Steps));
        var restored=Resume(s);
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)==null);
        restored.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),restored.Engine.ComputeStateHash());
        Assert.Empty(Inventory(s,truck.CargoInventory).Stock);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(2,Count(s,plant.InputId,"flour"));
        Assert.Equal(combined?3:0,Count(s,stall.InputId,"bread"));
        Assert.Single(s.Engine.EventsSince(0),e=>e.Type=="RouteCompleted");
        b=View(s,new EntrepreneurController(Settings,"V17"));
        options=new Options(b,null);
        Circuit.Review(b,options);
        if(combined)
        {
            var resume=Assert.Single(options.Candidates,p=>p.Goal=="ResumeFreight");
            Do(s,Assert.Single(resume.Steps));
            Assert.True(s.Engine.Inspect().Logistics.Single().InboundEnabled);
        }
        else Assert.DoesNotContain(options.Candidates,p=>p.Goal=="ResumeFreight");
        Replay(s);
    }
}

using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class AdaptiveMarketTests
{
    private static EconomyProfile Lab()=>RealEconomyV110.Create(
        VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));

    private static ScenarioDefinition City(OrdinaryGameOptions options,EconomyProfile? profile=null)=>
        OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile??Lab(),options,
            vnextBalance:MapDesignTests.Balance()).Scenario;

    [Fact]
    public void BasicSupportUsesSingleIngredientChainsAndAllEightRemainInvestable()
    {
        var o=new OrdinaryGameOptions(7,Seed:42,SpecializationMode:"balanced");
        var d=City(o);
        var allowed=StartingSpecializations.Eligible(d).ToArray();
        Assert.Equal(6,allowed.Length);
        Assert.Equal(6,d.StartingSpecializationRoster!.Select(r=>r.IndustryId).Distinct().Count());
        foreach (var direction in allowed)
        {
            var input=Assert.Single(d.Recipes.Single(r=>r.Id==direction.RecipeId).Ingredients);
            Assert.Contains(d.ResourceNodes,r=>r.ItemId==input.ItemId);
        }
        foreach (string advanced in new[]{"machinery","electronics"})
        {
            Assert.Contains(d.BuildingTypes!,t=>t.Id==advanced);
            Assert.Throws<ArgumentException>(()=>City(o with {StartingIndustry=advanced}));
            Assert.Throws<ArgumentException>(()=>City(o with {AvailableIndustries=[advanced]}));
        }
        var full=City(o with {ExperimentalFullStart=true,AdvancedBuildingPriceMinor=250000});
        Assert.Equal(8,full.StartingSpecializationRoster!.Select(r=>r.IndustryId).Distinct().Count());
        Assert.Equal(250000,full.BuildingTypes!.Single(t=>t.Id=="machinery").Levels[0].PriceMinor);
        Assert.Equal(45000,d.BuildingTypes!.Single(t=>t.Id=="machinery").Levels[0].PriceMinor);
        Assert.Throws<ArgumentException>(()=>City(o with {AdvancedBuildingPriceMinor=-1}));
        var previous=RealEconomyV19.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        Assert.Equal(8,StartingSpecializations.Eligible(City(o,previous)).Count());
        Assert.Throws<ArgumentException>(()=>City(o with {ExperimentalFullStart=true},previous));
    }

    [Theory]
    [InlineData("electronics")]
    [InlineData("machinery")]
    public void BusinessCanBuildAdvancedPlantWithItsOwnFunds(string industry)
    {
        var d=City(new(3,Seed:42,StartingIndustry:"food",AdvancedBuildingPriceMinor:200000));
        var s=new GameSession(new(d with
        {
            Participants=[..d.Participants.Select(p=>p.Id==1?p with {CashMinor=500000,InventoryCapacity=200}:p)],
            Elections=d.Elections! with {PauseForBallots=false}
        }));
        var anchor=IndustrialParcels.TryFrame(d.Layout!.IndustrialLots[8])!.Value.Anchor;
        Move(s,anchor);
        Step(s,new(ActionKind.BuyPlot,Plot:s.Engine.Inspect().Plots.Single(p=>p.Position==anchor).Id));
        var ground=s.Engine.Inspect().Inventories.Single(i=>i.Position==anchor && i.OwnerId==new ParticipantId(1) && i.Id!=Carrier(s));
        var terminal=s.Engine.ProductionContentOf(new(1))!;
        foreach (var part in d.BuildingTypes!.Single(t=>t.Id==industry).Levels[0].Materials)
        {
            Step(s,new(ActionKind.BuyImport,ItemId:part.ItemId,Quantity:part.Quantity));
            Move(s,terminal.Terminal);
            Step(s,PlayerDesk.Transfer(s.Engine.ProductionContentOf(new(1))!.Pickup!.Value.Value,Carrier(s).Value,part.ItemId,part.Quantity));
            Idle(s);
            Put(s,ground.Id,part.ItemId,part.Quantity);
        }
        long before=s.Engine.Observe(new(1)).Account.BalanceMinor;
        Step(s,new(ActionKind.Build,BuildingTypeId:industry,Target:anchor));
        Assert.Equal(before-200000,s.Engine.Observe(new(1)).Account.BalanceMinor);
        s.AdvanceTo(s.Engine.DevelopmentOf(new(1))!.Projects.Single().CompletesTick);
        Assert.Contains(s.Engine.Observe(new(1)).OwnBuildings,b=>b.TypeId==industry);
        Assert.DoesNotContain(s.Engine.EventsSince(0),e=>e.Type=="ProvincialSupportAccepted");
        s.Engine.ValidateInvariants();
    }

    private static GameAction Request(GameSession s,long quantity=4)=>new(ActionKind.PublishNeed,ItemId:"wire",
        Quantity:quantity,MaximumPriceMinor:210,NeedUntilTick:s.Engine.Tick+20,WageMinor:6000);

    [Fact]
    public void HoldIsRealUniqueRecoverableAndReleasedOnExpiryOrCancel()
    {
        var s=new GameSession(new(FreeTradeTests.City()));
        long Cash()=>s.Engine.Observe(new(1)).Account.AvailableMinor;
        long before=Cash();
        Step(s,Request(s),4,false);
        Step(s,Request(s) with {NeedUntilTick=1},accepted:false);
        Step(s,Request(s));
        Assert.Equal(before-840,Cash());
        var other=s.Engine.RetailOf(new(2))!;
        Assert.Empty(other.Offers);
        Assert.Equal(4,Assert.Single(other.Demand).Funded);
        Assert.Equal(0,other.Demand[0].Reserve);
        Step(s,Request(s),accepted:false);
        Step(s,Request(s) with {ItemId="steel"},accepted:false);
        Assert.Equal(before-840,Cash());
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
        Step(s,new(ActionKind.PublishNeed,ItemId:"wire"));
        Assert.Equal(before,Cash());
        copy.AdvanceTo(copy.Engine.Tick+25);
        Assert.Equal(before,copy.Engine.Observe(new(1)).Account.AvailableMinor);
        Assert.Empty(copy.Engine.RetailOf(new(1))!.Demand);
        Assert.Single(copy.Engine.EventsSince(0),e=>e.Type=="DemandExpired");
        Assert.Single(s.Engine.EventsSince(0),e=>e.Type=="DemandCancelled");
        copy.Engine.ValidateInvariants();
    }

    [Fact]
    public void PartialPurchaseReleasesOnlyItsHoldAndLastItemCannotBeSoldTwice()
    {
        var s=new GameSession(new(FreeTradeTests.City()));
        var stall=FreeTradeTests.Stock(s,2,"wire",3);
        long before=s.Engine.Observe(new(1)).Account.AvailableMinor;
        Step(s,Request(s));
        Step(s,FreeTradeTests.Sale(stall,"wire",220),2);
        Step(s,FreeTradeTests.Buy(stall,1,"wire",220),accepted:false);
        Assert.Equal(before-840,s.Engine.Observe(new(1)).Account.AvailableMinor);
        Step(s,FreeTradeTests.Sale(stall,"wire",190),2);
        Step(s,FreeTradeTests.Buy(stall,2,"wire",190));
        Assert.Equal(before-380,s.Engine.Observe(new(1)).Account.AvailableMinor);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Demand);
        Assert.Equal(2,Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Remaining);
        var a=s.Send(new(1),FreeTradeTests.Buy(stall,1,"wire",190));
        var b=s.Send(new(3),FreeTradeTests.Buy(stall,1,"wire",190));
        s.Step();
        Assert.Single(new[]{a,b},id=>s.Engine.Result(id)!.Status==ResultStatus.Accepted);
        Step(s,FreeTradeTests.Buy(stall,1,"wire",190),accepted:false);
        Assert.Equal(570,s.Engine.ShopTurnoverMinor);
        s.Engine.ValidateInvariants();
    }

    [Fact]
    public void LocalRestockCountsAPersonalTransferOnlyOnce()
    {
        var d=FreeTradeTests.City(9);
        var s=new GameSession(new(d with
        {
            EconomyProfileId=RealEconomyV110.ProfileId,
            Economy=d.Economy! with {Handling=new(1,1)},
            Buildings=[..d.Buildings!.Select(b=>b.Id==8?b with {TypeId="woodworking"}:b)]
        }));
        Step(s,new(ActionKind.BuyImport,ItemId:"wood",Quantity:8));
        var port=s.Engine.ProductionContentOf(new(1))!;
        Move(s,port.Terminal);
        Step(s,PlayerDesk.Transfer(port.Pickup!.Value.Value,Carrier(s).Value,"wood",8));
        Idle(s);
        var plant=s.Engine.Observe(new(1)).OwnBuildings.Single(b=>b.TypeId=="woodworking");
        Move(s,plant.Position);
        Step(s,Request(s,12) with {ItemId="wood"});
        Assert.True(s.Engine.Observe(new(1)).Account.ReservedMinor>0);
        Step(s,new(ActionKind.SetSupplyPolicy,ItemId:"wood",Enterprise:new(8),Enabled:true,Supply:new(2,100,0)));
        Assert.Single(s.Engine.EventsSince(0),e=>e.Type=="DemandCancelled");
        long Requested()=>Assert.Single(s.Engine.RetailOf(new(2))!.Demand,n=>n.Item=="wood").Quantity;
        long before=Requested();
        Step(s,new(ActionKind.Transfer,Source:Carrier(s),Destination:plant.InputId,ItemId:"wood",Quantity:8));
        Assert.True(s.Engine.Observe(new(1)).Participant.Busy);
        Assert.Equal(before,Requested());
        Idle(s);
        Assert.Equal(before,Requested());
    }

    [Fact]
    public void V5ChoosesCheaperShopAndRejectsAnExpensiveOfferInTheSameCity()
    {
        var s=new GameSession(new(FreeTradeTests.City(9)));
        var stall=FreeTradeTests.Stock(s,2,"steel",4);
        var settings=AlgorithmicController.WithEconomy(new(1,"grain",Difficulty:NpcDifficulty.Medium),Lab().Npc);
        var memory=new BusinessMemory {Market=new("off")};
        Intent Select()
        {
            var b=new Business(s.Engine.ObserveController(new(1),true),settings,memory);
            var l=Assert.Single(b.Lines);
            var options=new Options(b,null);
            MarketSourcing.Compare(b,options,l,l.Input,"steel",2,2,0,"PlantService",true,
                b.Cash-b.Reserve,false,q=>q*3000);
            return options.Select(b.Tick+5).Item1;
        }
        Assert.Equal("BuyLocal",Select().Goal);
        Step(s,FreeTradeTests.Sale(stall,"steel",1200),2);
        var purchase=Select();
        Assert.Equal("BuyImport",purchase.Goal);
        Step(s,Assert.Single(purchase.Steps));
        Assert.Single(s.Engine.EventsSince(0),e=>e.Type=="ImportPurchased" && e.ActorId==new ParticipantId(1));
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(0,s.Engine.ShopTurnoverMinor);
    }

    [Fact]
    public void TrialBudgetUsesOnlyFreeCapitalAndNeverCommitsTheReserve()
    {
        var s=new GameSession(new(FreeTradeTests.City(9)));
        var o=s.Engine.ObserveController(new(1),true);
        var settings=AlgorithmicController.WithEconomy(new(1,"grain",Difficulty:NpcDifficulty.Medium),Lab().Npc);
        long Risk(string style,long reserved)=>ShopPolicy.Budget(new(o with
            {Account=o.Account with {ReservedMinor=reserved}},settings,new(){Market=new(style)}));
        Assert.Equal(0,Risk("off",0));
        Assert.Equal(0,Risk("active",o.Account.BalanceMinor-settings.CashReserveMinor));
        Assert.InRange(Risk("standard",0),Risk("conservative",0)+1,Risk("active",0)-1);
        Assert.True(Risk("active",0)<o.Account.BalanceMinor/5);
    }

    [Fact]
    public void AnUnselectedRequestCannotHideAnImportForAnExpansion()
    {
        var s=new GameSession(new(FreeTradeTests.City(9)));
        var o=s.Engine.ObserveController(new(1),true);
        var settings=AlgorithmicController.WithEconomy(new(1,"grain",Difficulty:NpcDifficulty.Medium),Lab().Npc);
        var b=new Business(o,settings,new(){Market=new("standard")});
        var line=Assert.Single(b.Lines);
        var candidates=new List<string>();
        var options=new Options(b,null) {MarketObserver=(_,goal,_,stage)=>
        {
            if (stage=="Candidate") candidates.Add(goal);
        }};
        MarketSourcing.Compare(b,options,line,line.Input,"steel",2,2,0,"ExpansionMaterials",false,
            b.Cash-b.Reserve,false,q=>q*50000);
        Assert.Contains("PublishNeed",candidates);
        Assert.Contains("BuyImport",candidates);
        Assert.Equal("BuyImport",options.Select(b.Tick+5).Item1.Goal);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Demand);
    }

    [Fact]
    public void FullCostFlipsSourceAndIncludesRiskCapacityAndRoads()
    {
        var port=new SourceOffer(0,4,250,42,0,0);
        var local=new SourceOffer(8,4,225,10,5,0);
        Assert.True(local.Beats(port));
        Assert.True(port.Beats(local with {Ticks=180,Fees=80}));
        Assert.True(port.Beats(local with {Penalty=150}));
        Assert.True(port.Beats(local with {Units=1,Ticks=40}));
    }

    [Fact]
    public void ReopenedShelfDoesNotResellItsOldReceiptsAndFailureExpires()
    {
        var s=new GameSession(new(FreeTradeTests.City()));
        var o=s.Engine.ObserveController(new(1),true);
        var m=new MarketMemory("standard");
        m.Active=new(1,"wire",2,200,0,0,1,100,1000,true){Opening=true};
        void See(long tick,long units,long sold)
        {
            var listing=new Listing(new(1,"wire",200,true,null,null),1,default,1,units,0,0,sold,sold*200,0);
            m.Observe(o with {Tick=tick,Retail=o.Retail! with {Offers=[listing]}});
        }
        See(2,0,7);
        Assert.Equal(0,m.Stats.Started);
        See(5,2,7);
        Assert.Equal(0,m.Stats.Completed);
        See(12,0,9);
        Assert.Equal(1,m.Stats.Success);
        Assert.Equal(400,m.Stats.TrialGross);
        m.Active=new(1,"wire",2,200,9,1800,20,100,1000,true);
        See(24,2,9);
        m.Observe(o with {Tick=900,Retail=o.Retail! with {Offers=[]}});
        Assert.Equal(1,m.Stats.NoSales);
        Assert.True(m.NextTrial>900);
        Assert.Null(m.Last("wire",5000));
        Assert.Equal(1,m.Stats.Repeat);
    }

    [Fact]
    public void MixedControllersReplayWithIsolatedExperimentsAndIdenticalBalances()
    {
        var p=Lab();
        var d=City(new(5,Seed:42,SpecializationMode:"balanced"),p);
        var session=new GameSession(new(d));
        var controllers=d.StartingSpecializationRoster!.Select(row=>
            new EntrepreneurController(AlgorithmicController.WithEconomy(new(row.ActorId,
                StartingSpecializations.ForProgram(row.IndustryId)!.InputItem,Difficulty:NpcDifficulty.Medium,
                CoherentEconomy:true,PoliticalBudgetMinor:5000),p.Npc),row.ActorId==6?"V2R6311":"V5",
                row.ActorId==6?null:row.ActorId==2?"off":"active")).ToArray();
        session.AttachControllers(controllers);
        session.AdvanceTo(750);
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(session));
        copy.RestoreControllers(AlgorithmPolicies.Restore);
        session.AdvanceTo(1200);
        copy.AdvanceTo(1200);
        Assert.Equal(session.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(session.ComputeControllerStateHash(),copy.ComputeControllerStateHash());
        Assert.Equal(session.CommandTape,copy.CommandTape);
        Assert.NotSame(controllers[0].Memory.Market,controllers[1].Memory.Market);
        Assert.Contains(controllers,c=>c.Memory.Market?.Stats.Started>0);
        Assert.Equal(0,controllers.Single(c=>c.Actor.Value==2).Memory.Market!.Stats.Started);
        Assert.Null(controllers.Single(c=>c.Actor.Value==6).Memory.Market);
        session.Engine.ValidateInvariants();
    }
}

using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class EconomicRecoveryTests
{
    private static readonly ControllerSettings Settings=new(1,"wood",CashReserveMinor:6000,
        BaseWageMinor:5,Difficulty:NpcDifficulty.Medium,CoherentEconomy:true);
    private static ScenarioDefinition City(string industry="woodworking")
    {
        var c=FreeTradeTests.City(9);
        return c with {Buildings=[..c.Buildings!.Select(x=>x.Id==8?x with {TypeId=industry}:x)]};
    }

    private static BusinessMemory Memory()=>new() {Economy=new(){Recovery=new("V2R6311"),FirstTick=0}};

    [Fact]
    public void MixedControllersMakeAndSellAfterRecipeChangeAndReplay()
    {
        var profile=EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile(),9);
        var city=OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile,
            new(3,Seed:42,StartingIndustry:"food"),vnextBalance:MapDesignTests.Balance()).Scenario;
        var cfg=AlgorithmicController.WithEconomy(Settings with {PreferredInput="grain"},profile.Npc);
        var agent=new EntrepreneurController(cfg,"V2R6311");
        var session=new GameSession(new(city));
        session.AttachControllers([agent,new EntrepreneurController(cfg with {ActorId=2},"V2"),
            new EntrepreneurController(cfg with {ActorId=3},"V2P631"),
            new AlgorithmicController(cfg with {ActorId=4},42,[1,2,3,4])]);
        var observed=session.Engine.ObserveController(new(1),true);
        Assert.DoesNotContain(observed.Inventories,x=>x.Id==session.Engine.Observe(new(2)).Participant.InventoryId);
        Assert.DoesNotContain(typeof(ControllerObservation).GetProperties(),p=>p.Name is "Seed" or "Events" or "World");
        session.AdvanceTo(380);
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(session));
        copy.RestoreControllers(AlgorithmPolicies.Restore);
        Assert.Equal(4,copy.ControllerStates.Select(c=>c.Kind).Distinct().Count());
        session.AdvanceTo(710);
        copy.AdvanceTo(710);
        Assert.Equal(session.CommandTape,copy.CommandTape);
        Assert.Equal(session.ComputeControllerStateHash(),copy.ComputeControllerStateHash());
        Assert.Equal(session.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(session.Engine.ComputeStateHash(),GameSession.Replay(city,session.CommandTape,710).Engine.ComputeStateHash());
        var events=session.Engine.EventsSince(0).Where(x=>x.ActorId?.Value==1).ToArray();
        Assert.Contains(events,x=>x.Type=="RecipeChanged" && x.ReasonCode=="mill_flour");
        Assert.Contains(events,x=>x.Type=="ProductionCompleted" && x.ItemId=="flour");
        Assert.Contains(events,x=>x.Type=="CapitalSaleSettled" && x.ItemId=="flour" && x.AmountMinor>0);
        Assert.Equal(agent.Memory.Sales.Sum(x=>x.Minor),agent.Memory.Economy!.Receipts);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(agent.Capture() with {Kind=EntrepreneurController.Kind}));
    }

    [Fact]
    public void ChangingProductCannotChargeOldProjectsOrPoisonNewOnes()
    {
        var b=Mill();
        var controller=new EntrepreneurController(Settings,"V2R6311");
        var m=controller.Memory;
        foreach (var item in new[]{"plank","plank","cheese"})
            m.Investments.Add(new(8,"BuyMachine",item,1000,3000,500,0,10,5000,Useful:1)
                {Evidence=new(){BeforeTicks=100,BeforeUnits=10}});
        var receipt=b.O with {Tick=5,Economics=b.O.Economics! with {Receipts=[new("plank",2,550,"CapitalSaleSettled")]}};
        m.Observe(receipt);
        m.Observe(receipt);
        Assert.Equal(550,m.Economy!.Receipts);
        Assert.Equal(1,m.Economy.SharedPayments);
        Assert.All(m.Investments,p=>Assert.Equal(0,p.Receipts));
        Assert.Equal("ProductChanged",m.Investments.Last().Evidence!.Attribution);
        Assert.Equal("SharedObservation",m.Investments.First().Evidence!.Attribution);
        Assert.Equal(0,m.Investments.Last().Evidence!.ObservedUnits);
        b.Memory.Investments.Add(m.Investments.Last() with {Status="BelowBaseline"});
        var before=b.Memory.Proposals.ToArray();
        Strategy.Review(b);
        Assert.Equal(before,b.Memory.Proposals.ToArray());
        var state=EntrepreneurController.Restore(controller.Capture());
        for (int i=1;i<=180;i++)
        {
            var next=receipt with {Tick=i*250};
            state.Memory.Observe(next);
            state.Memory.Economy!.Sample(new(next,Settings,state.Memory));
        }
        Assert.Equal(64,state.Memory.Economy!.Markets.Count);
        Assert.Equal(128,state.Memory.Sales.Count);
        Assert.True(state.Memory.Economy.Valid());
    }

    [Fact]
    public void ActiveInvestmentAndPlanRetainIdentity()
    {
        var b=Mill();
        var intent=Compete(b,Assert.Single(b.Memory.Proposals,x=>x.Goal=="BuyMachine"));
        var memory=b.Memory;
        var stats=memory.Economy!.Stats;
        stats.Calls=stats.Conflicts=1;
        stats.Active=new(8,8,"plank","P2",b.Tick,25,b.Cash,0,true);
        var state=new EntrepreneurState(Settings,memory){Active=intent,Pending="purchase"};
        var checkpoint=new ControllerCheckpoint(EntrepreneurController.RecoveryKind,1,new(1),
            System.Text.Json.JsonSerializer.Serialize(state,SimulationJson.Options),["purchase"]);
        var copy=EntrepreneurController.Restore(checkpoint);
        Assert.Equal(checkpoint.StateJson,copy.Capture().StateJson);
        Assert.Equal(stats.Active,copy.Memory.Economy!.Stats.Active);
        Assert.Equal("AwaitingValidation",copy.Decide(b.O,[]).Reason);
    }

    private static Business Mill(int effort=40,int period=60)
    {
        var o=new SimulationEngine(City()).ObserveController(new(1),true);
        var site=o.Resources.Single(r=>r.Position==new Cell(8,12));
        var m=Memory();
        m.Sales.Add(new("plank",3,300,135000));
        var b=new Business(o with {Tick=1000,Unemployed=40,
            CapitalOffers=[new(7,"plank",900,450,o.ProductionContent!.Terminal,null,0)],
            Resources=[site with {Owner=new(1),Stock=4800,Capacity=4800}],
            Map=o.Map with {HarvestTicksPerUnit=effort}},Settings with {WageReviewTicks=period},m);
        Strategy.Review(b);
        return b;
    }

    private static Intent Compete(Business b,Proposal p,string pressure="Ordinary")
    {
        var options=new Options(b,null);
        Assets.Invest(b,options,p);
        options.Add(b.Lines[0],"Now",pressure,"plank",1,1,400,0,10,0,
            [new(ActionKind.MoveTo,Target:b.Lines[0].Input.Position)]);
        return options.Select(b.Tick+5).Item1;
    }

    [Fact]
    public void RealProjectCompetesWithShortActionAndNotWithWageClock()
    {
        var values=new List<ProjectTiming>();
        foreach (int period in new[]{30,60,120})
        {
            var b=Mill(period:period);
            var project=Assert.Single(b.Memory.Proposals,x=>x.Goal=="BuyMachine");
            var winner=Compete(b,project);
            Assert.Equal(ActionKind.BuyVehicle,Assert.Single(winner.Steps).Kind);
            var timing=b.Recovery!.Last!;
            Assert.True(timing.Now>timing.After && timing.After>=timing.Review && timing.Now>timing.Without);
            Assert.True(timing.Owner<timing.Horizon && timing.FirstUse>=timing.Ready);
            Assert.True(timing.Payback<=timing.Horizon && timing.Minimum>=b.Reserve);
            values.Add(timing);
        }
        Assert.Single(values.Distinct());
        Assert.DoesNotContain(Mill(0).Memory.Proposals,p=>p.Goal=="BuyMachine");
    }

    [Fact]
    public void DeferWithoutExtendingDeadlineAndRestoreCommitment()
    {
        var b=Mill();
        var proposal=Assert.Single(b.Memory.Proposals,x=>x.Goal=="BuyMachine");
        Assert.Equal("Now",Compete(b,proposal,"NoOutputSpace").Goal);
        var promise=b.Recovery!.Deferred!;
        Assert.NotNull(promise);
        var controller=new EntrepreneurController(Settings,"V2R6311");
        controller.Memory.Economy=b.Memory.Economy;
        var copy=EntrepreneurController.Restore(controller.Capture());
        var next=new Business(b.O with {Tick=b.Tick+1},Settings,copy.Memory);
        Assert.Equal("Now",Compete(next,proposal,"NoBoxes").Goal);
        Assert.Equal(promise,next.Recovery!.Deferred);
        Assert.Equal("BuyMachine",Compete(next,proposal).Goal);
        Assert.Null(next.Recovery.Deferred);
        Assert.Equal("Now",Compete(next,proposal with {Benefit=0}).Goal);
        var thin=new Business(next.O with {Account=next.O.Account with {BalanceMinor=proposal.Cost+b.Reserve}},
            Settings,copy.Memory);
        Assert.Equal("Now",Compete(thin,proposal).Goal);
        Assert.Equal("Decline",thin.Recovery!.Last!.Decision);
    }

    [Fact]
    public void OrderThenDeployAssignExistingTruckAndDeliverThroughCore()
    {
        var s=new GameSession(new(City()));
        var site=new Cell(8,12);
        Step(s,new(ActionKind.BuyResource,ItemId:"wood",Target:site));
        var assessment=Mill();
        var project=Assert.Single(assessment.Memory.Proposals,p=>p.Goal=="BuyMachine");
        var plan=Compete(assessment,project);
        var fleet=s.Engine.FleetOf(new(1))!;
        var listing=fleet.Stock.Single(x=>x.ModelId==project.Model);
        FleetE1Tests.Move(s,fleet.Dealer);
        Step(s,Assert.Single(plan.Steps) with {VehicleId=listing.Id});
        s.AdvanceTo(s.Engine.Tick+5);
        var machine=Assert.Single(s.Engine.InspectFleet()!.Vehicles);
        Assert.Equal(listing.Id,machine.Id);
        FleetE1Tests.Board(s,machine);
        Move(s,site);
        Step(s,new(ActionKind.PlaceEquipment,Equipment:new(machine.Id),ItemId:"wood"));
        Step(s,new(ActionKind.SetEquipmentMode,Equipment:new(machine.Id),Mode:EquipmentMode.Automatic));
        var truck=FleetE1Tests.Buy(s,"sputnik20");
        Intent Operate()
        {
            var b=new Business(s.Engine.ObserveController(new(1),true),Settings,Memory());
            var options=new Options(b,null);
            Assets.Operate(b,options,b.Lines.Single());
            return options.Select(b.Tick+5).Item1;
        }
        var assign=Assert.Single(Operate().Steps);
        Assert.Equal(ActionKind.AssignVehicle,assign.Kind);
        Assert.Equal(truck.Id,assign.VehicleId);
        Step(s,assign);
        Move(s,new(99,6));
        var route=Assert.Single(Operate().Steps);
        Assert.True(route.Route!.Repeat);
        Step(s,route);
        for (int i=0;i<1000 && s.Engine.ActiveRoute(truck.Id)!.DeliveredVolume==0;i++) s.Step();
        Assert.True(s.Engine.ActiveRoute(truck.Id)!.DeliveredVolume>0);
        Assert.True(s.Engine.ObserveController(new(1),true).Equipment.Single().CompletedCycles>0);
    }

    private static Business Food(long flour,long bread,long buyers=100,long import=170,long stored=0,long ttl=1000)
    {
        var o=new SimulationEngine(City("food")).ObserveController(new(1),true);
        var c=o.ProductionContent!;
        var e=o.Enterprises.Single();
        var terms=c.Rules.Imports.Single(x=>x.ItemId=="flour") with {UnitPriceMinor=import};
        return new(o with {Tick=100,CityDemand=null,Resources=[],Retail=null,ProductionContent=c with
            {Imports=[new("flour",500,1000)],Rules=c.Rules with {Imports=[terms]}},
            CapitalOffers=[new(11,"flour",100,flour,c.Terminal,null,0,ExpiresAtTick:1100),
                           new(12,"bread",buyers,bread,c.Terminal,null,0,ExpiresAtTick:100+ttl)],
            Inventories=[..o.Inventories.Select(x=>x with {Position=c.Terminal,Capacity=1000,
                Stock=x.Id==e.InputId?[new("grain",100,0)]:x.Id==e.OutputId && stored>0?[new("flour",stored,0)]:[],
                OccupiedVolume=x.Id==e.InputId?200:x.Id==e.OutputId?stored:0})]},
            Settings with {PreferredInput="grain"},Memory());
    }

    private static RecipePlan Quote(Business b,string item,RecipePlan? make=null) =>
        RecipeMarket.Quote(b,b.Lines.Single(),b.O.Map.Recipes.First(r=>r.OutputItem==item),precursor:make)!;

    [Fact]
    public void ActualDeliveryTermsControlProcessingAndChoiceOfSource()
    {
        var costly=Food(150,40,import:1000);
        Assert.True(Quote(costly,"flour").Beats(Quote(costly,"bread")));
        var good=Food(150,300);
        var bread=Quote(good,"bread");
        Assert.True(bread.Beats(Quote(good,"flour")));
        Assert.Equal("Import",bread.Source);
        var changed=Food(150,300,import:500);
        Assert.Equal(4*(500-170),Quote(changed,"bread").Cash-bread.Cash);
        var own=Food(150,100,import:2000);
        var mill=Quote(own,"flour");
        Assert.True(Quote(own,"bread").Margin<0);
        var processed=Quote(own,"bread",mill);
        // Выгодная партия ещё не гарантирует преимущество по доходу за такт.
        Assert.Equal(3453,processed.Margin);
        Assert.True(mill.Beats(processed));
        var strong=Food(150,150,import:2000);
        var first=Quote(strong,"flour");
        Assert.True(Quote(strong,"bread").Margin<0);
        Assert.True(Quote(strong,"bread",first).Beats(first));
        Assert.Equal("Produce",processed.Source);
        Assert.Equal("flour",processed.First.OutputItem);
        Assert.False(RecipeMarket.Affordable(own,own.Lines.Single(),"flour",2000));
    }

    [Fact]
    public void UnsoldUnitsAndAWithdrawnSourceDoNotEarnRevenue()
    {
        var partial=Quote(Food(140,90,3),"bread");
        Assert.Equal(3,partial.Units);
        Assert.Equal(270,partial.Gross);
        Assert.Equal(0,Quote(Food(100,300,ttl:3),"bread").Gross);
        var local=Quote(Food(250,110,stored:4,import:3000),"bread");
        Assert.Equal("Stock",local.Source);
        Assert.InRange(local.Foregone,1,1000);
        Assert.True(local.Margin>0);
        var absent=Quote(Food(250,110,import:3000),"bread");
        Assert.Equal("Import",absent.Source);
        Assert.True(absent.Margin<0);
        Assert.Equal(12000,absent.Cash-local.Cash);
        Assert.Equal(0,absent.Foregone);
    }

    [Fact]
    public void RetryIsLocalToOneSourceAndTheDestination()
    {
        var b=Mill();
        var l=b.Lines.Single();
        var s=l.Output with {Stock=[new("wood",10,0)],OccupiedVolume=20};
        var other=s with {Id=new(90001)};
        Intent Choose(BusinessMemory m)
        {
            var next=new Business(b.O with {Resources=[],Inventories=[..b.O.Inventories.Select(x=>x.Id==s.Id?s:x),other]},
                Settings with {TradeEnabled=false},m);
            var opt=new Options(next,null);
            Supply.Source(next,opt,l,l.Input,"wood",5,"MissingInput",1000,true,0);
            return opt.Select(next.Tick+5).Item1;
        }
        foreach (var m in new[]{new BusinessMemory(),Memory()})
        {
            var first=Choose(m);
            Assert.Equal("OwnSupply",first.Goal);
            m.Reject(Supply.RetryKey(m,first),"NoStock",b.Tick,30);
            var second=Choose(m);
            if (m.Economy==null) Assert.Equal("Idle",second.Goal);
            else
            {
                Assert.Equal(first.Key,second.Key);
                Assert.NotEqual(Supply.RetryKey(m,first),Supply.RetryKey(m,second));
                Assert.Equal(other.Id,second.Steps.First(x=>x.Kind==ActionKind.Transfer).Source);
            }
        }
    }
}

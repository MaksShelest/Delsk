using System.Collections.Immutable;
using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class EntrepreneurTests
{
    private static readonly ControllerSettings Settings = new(1,"grain",CashReserveMinor:6000,BaseWageMinor:5,
        Difficulty:NpcDifficulty.Medium,CoherentEconomy:true);

    [Fact]
    public void MixedOrdinaryStartRestoresDuringMovementAndReplaysPaidProduction()
    {
        var profile=EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile(),9);
        var city=OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile,
            new(3,Seed:42,StartingIndustry:"food"),vnextBalance:MapDesignTests.Balance()).Scenario;
        var session=new GameSession(new(city));
        var settings=AlgorithmicController.WithEconomy(Settings,profile.Npc);
        var v2=new EntrepreneurController(settings);
        int traces=0;
        v2.ResearchObserver=_=>traces++;
        var classic=new AlgorithmicController(settings with {ActorId=2},42,[1,2,3,4]);
        session.AttachControllers([v2,classic]);
        for (int i=0;i<100 && !session.Engine.Observe(new(1)).Participant.Busy;i++) session.Step();
        Assert.True(session.Engine.Observe(new(1)).Participant.Busy);
        var saved=CheckpointStore.Encode(session);
        var copy=CheckpointStore.Decode(saved);
        copy.RestoreControllers(AlgorithmPolicies.Restore);
        Assert.Contains(copy.ControllerStates,c=>c.Kind==EntrepreneurController.Kind);
        Assert.Contains(copy.ControllerStates,c=>c.Kind==classic.Capture().Kind);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(v2.Capture() with {Kind="unknown-policy"}));
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(v2.Capture() with {Version=42}));
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(v2.Capture() with {Actor=new(3)}));
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(v2.Capture() with {PendingCommandIds=["foreign"]}));
        session.AdvanceTo(580);
        copy.AdvanceTo(580);
        Assert.True(traces>0);
        Assert.Equal(session.CommandTape,copy.CommandTape);
        Assert.Equal(session.ComputeControllerStateHash(),copy.ComputeControllerStateHash());
        Assert.Equal(session.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(session.Engine.ComputeStateHash(),GameSession.Replay(city,session.CommandTape,580).Engine.ComputeStateHash());
        Assert.Contains(session.Engine.Observe(new(1)).OwnEnterprises,e=>e.CompletedBatches>0);
        var sales=session.Engine.EventsSince(0).Where(e=>e.ActorId?.Value==1 && e.ItemId=="flour" &&
            e.Type is "CapitalSaleSettled" or "ShopRevenue" or "ProvincialOutputPurchased" && e.Tick<580 && e.AmountMinor>0).ToArray();
        Assert.NotEmpty(sales);
        Assert.Equal(sales.Sum(e=>e.Quantity),v2.Memory.Paid("flour",579).Units);
        Assert.Equal(sales.Sum(e=>e.AmountMinor),v2.Memory.Paid("flour",579).Minor);
        Assert.DoesNotContain(session.ControllerTurnMetadata,t=>t.Actor.Value==1 && t.Decision.Actions.Length>session.Engine.CommandBudget);
    }

    private static GameSession Stopped()
    {
        var s=new GameSession(new(Industry17Tests.Plant("food",2)));
        EnterpriseView Line()=>s.Engine.Observe(new(1)).OwnEnterprises.Single();
        Industry17Tests.Import(s,Line().InputId,"grain",16);
        Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:true));
        s.AdvanceTo(s.Engine.Tick+50);
        Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:false));
        Industry17Tests.Import(s,Line().InputId,"flour",4);
        Step(s,new(ActionKind.SetRecipe,Enterprise:new(8),RecipeId:"bake_bread"));
        Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:true));
        s.AdvanceTo(s.Engine.Tick+90);
        Assert.Equal("NoBoxes",Line().ReasonCode);
        return s;
    }

    [Fact]
    public void RealBakeryPaysCollectsDeliversAndConsumesPackagingThroughCore()
    {
        var session=Stopped();
        var policy=new EntrepreneurController(Settings);
        int first=session.Engine.HistoryCounts.Events;
        ImmutableArray<CommandResult> feedback=[];
        for (int step=0;step<220;step++)
        {
            var o=session.Engine.ObserveController(new(1),true);
            if (o.Enterprises.Single().ReasonCode!="NoBoxes") break;
            var decision=policy.Decide(o,feedback);
            string? id=null;
            if (decision.Actions.Length!=0)
            {
                id=session.Send(policy.Actor,Assert.Single(decision.Actions));
                policy.CommandSubmitted(id);
            }
            session.Step();
            feedback=id==null ? [] : [session.Engine.Result(id)!];
            Assert.DoesNotContain(feedback,r=>r.Status==ResultStatus.Rejected);
            if (id!=null)
            {
                policy=EntrepreneurController.Restore(policy.Capture());
                session=CheckpointStore.Decode(CheckpointStore.Encode(session));
            }
        }
        var events=session.Engine.EventsSince(first);
        Assert.Contains(events,e=>e.Type=="ImportPurchased" && e.ItemId=="box" && e.AmountMinor>0);
        Assert.Equal(2,events.Count(e=>e.Type=="StockTransferred" && e.ItemId=="box"));
        Assert.Contains(events,e=>e.Type=="BoxesUsed" && e.Quantity>0);
        Assert.Equal(50,session.Engine.Inspect().Flows.Single(f=>f.ItemId=="bread").Produced);
    }

    [Fact]
    public void PackagingAlternativesIncludePartialBagPaidStockLocalMarketAndLateSupply()
    {
        var o=Stopped().Engine.ObserveController(new(1),true);
        var bag=o.Inventories.Single(i=>i.Id==o.Participant.InventoryId);
        var bay=o.Retail!.Service.Single(s=>s.Kind=="plant");
        var plant=o.Enterprises.Single();
        var line=plant.Workshops.Single();
        var token=new ControllerInventory(new(800000),bag.Position,60,3,0,[new("box",3,0)]);
        o=o with { Inventories=[..o.Inventories.Select(i=>i.Id==bag.Id ? i with
                {OccupiedVolume=1,Stock=[new("lubricant",1,0)]}:i)],
            Retail=o.Retail with { Service=[..o.Retail.Service.Select(s=>s==bay ? s with
                { Parts=[new("steel",0,1,1,0)] } :s)] },
            Enterprises=[plant with {Workshops=[line,line with {Id=80001}]}] };
        ControllerDecision Run(ControllerObservation view)=>new EntrepreneurController(Settings).Decide(view,[]);
        Assert.Equal("box",Run(o).Business!.Item);
        var noSupply=o with { ProductionContent=o.ProductionContent! with
            {Imports=[..o.ProductionContent.Imports.Select(i=>i.ItemId=="box"?i with {Remaining=0}:i)]} };
        Assert.DoesNotContain(Run(noSupply).Actions,a=>a.ItemId=="box");
        var local=new Listing(new(42,"box",4,true,null,null),2,bag.Position,1,5,5,0,0,0,0);
        var localOnly=noSupply with {Retail=o.Retail with {Offers=[local]}};
        Assert.Equal(ActionKind.BuyGoods,Run(localOnly).Actions.Single().Kind);
        var own=o with {Inventories=[..o.Inventories,token]};
        Assert.Equal("OwnSupply",Run(own).Goal);
        var paid=own with {Retail=o.Retail with {Waiting=[new(7,1,42,2,token.Id.Value,token.Position,"box",3,3,5,o.Tick)]}};
        Assert.Equal("CollectPaid",Run(paid).Goal);
        Assert.DoesNotContain(Run(o with {Account=o.Account with {BalanceMinor=0,ReservedMinor=0}}).Actions,
            a=>a.Kind is ActionKind.BuyGoods or ActionKind.BuyImport);
        var policy=new EntrepreneurController(Settings);
        var unavailable=noSupply with {Retail=noSupply.Retail! with {Service=[bay with {Parts=[]}]}};
        for(long tick=0;tick<600;tick+=5)
            Assert.DoesNotContain(policy.Decide(unavailable with {Tick=o.Tick+tick},[]).Actions,a=>a.ItemId=="box");
        var restored=EntrepreneurController.Restore(policy.Capture());
        var next=restored.Decide(o with {Tick=o.Tick+600},[]);
        Assert.Equal("NoBoxes",next.Business!.Constraint);
        Assert.Equal("Recover",next.Business.Strategy);
    }

    [Fact]
    public void CalendarUsesOnlyReachableRegenerationCompleteCyclesAndFreeStock()
    {
        var s=new ResourceSiteView(new(2,3),"milk",false,10,2,10,3,10,100,0,0,null,null,null);
        Assert.Equal(0,Resources.Yield(s,0,99,100,2,2));
        Assert.Equal(8,Resources.Yield(s,0,90,100,2,2));
        Assert.Equal(10,Resources.Yield(s,0,89,100,2,2));
        Assert.Equal(0,Resources.Yield(s with {Stock=0,Reserved=0},0,0,11,2,2));
        Assert.Equal(2,Resources.Yield(s with {Stock=0,Reserved=0},0,0,12,2,2));
        Assert.Equal(6,Resources.Yield(s with {Stock=0,Reserved=0},9,0,14,2,2));
    }

    [Theory]
    [InlineData(1296,5133,144,4,120,16,19)]
    [InlineData(1506,22264,40,2,16,6,470)]
    [InlineData(1782,20655,80,4,24,16,220)]
    public void AuditRegenerationCannotExceedActiveWindow(int now,int active,int stock,int regen,int period,int batch,int maximum)
    {
        var site=new ResourceSiteView(new(2,3),"wood",false,stock,0,stock,regen,period,100,0,0,null,null,null);
        long units=Resources.Yield(site,now,0,active,1,1);
        Assert.InRange(units/batch,maximum-1,maximum);
        Assert.Equal(0,Resources.Yield(site,now,active-1,active,1,2));
    }

    [Fact]
    public void RouteChangeGetsTimeToDeliverEvenIfVolumeIsStillZero()
    {
        var o=Stopped().Engine.ObserveController(new(1),true);
        var m=new BusinessMemory();
        var route=new RouteRun(3,1,7,new("Сырьё",[new([new(1,"grain",true)]),new([new(2,"grain",false)])]));
        void See(long id,long tick,long volume=0) => m.Observe(o with
            { Tick=tick,Retail=o.Retail! with {Routes=[route with {Id=id,DeliveredVolume=volume}]} });
        See(3,1000);
        See(3,1400);
        Assert.True(m.RouteStalled(7,1400,360));
        See(4,1405);
        Assert.False(m.RouteStalled(7,1410,360));
        Assert.Equal(410,m.Stalled("delivery:7",1410));
        See(4,1720,20);
        Assert.False(m.RouteStalled(7,1770,360));
    }

    [Fact]
    public void AuditFlourDoesNotCreditBreadOrUnsoldStock()
    {
        var o=Stopped().Engine.ObserveController(new(1),true);
        var m=new BusinessMemory();
        var e=o.Enterprises.Single();
        m.Observe(o with {Tick=1782,Enterprises=[e with {CompletedBatches=11}],
            Economics=o.Economics! with {Receipts=[new("flour",87,12092,"CapitalSaleSettled"),new("bread",24,2000,"ShopRevenue")]}});
        Assert.Equal((87L,12092L),m.Paid("flour",1782));
        Assert.Equal(24,m.Paid("bread",1782).Units);
    }

    [Fact]
    public void ForecastAfterAcquisitionMatchesRealPurchaseAndDoesNotMutateTheMap()
    {
        var session=new GameSession(new(FreeTradeTests.City(9)));
        var o=session.Engine.ObserveController(new(1),true);
        var model=o.Fleet!.Models.First(x=>x.EquipmentTypeId=="extract_dairy");
        var source=o.Fleet.Dealer;
        var site=o.Resources.First(r=>!r.Public && r.ItemId=="milk" && r.Owner==null &&
            Resources.Access(o,r,source,model,0)!=null);
        Assert.True(Execution.Manual(o,site));
        Assert.Null(MovementTiming.TryFreightTicks(o,source,site.Position,model));
        var plan=Resources.Access(o,site,source,model,0)!;
        Assert.Equal(site.PurchasePriceMinor,plan.Purchase);
        Assert.Null(site.Owner);
        Assert.Null(Resources.Access(o,site with {Owner=new(2)},source,model,0));
        Move(session,site.Position);
        Step(session,new(ActionKind.BuyResource,Target:site.Position,ItemId:site.ItemId));
        var after=session.Engine.ObserveController(new(1),true);
        Assert.Equal(new ParticipantId(1),after.Resources.Single(r=>r.Position==site.Position).Owner);
        Assert.Equal(plan.Drive,MovementTiming.TryFreightTicks(after,source,site.Position,model));
    }

    [Fact]
    public void MemorySeparatesLinesProductsAndFailuresWithoutGrowingWithHistory()
    {
        var o=Stopped().Engine.ObserveController(new(1),true);
        var e=o.Enterprises.Single();
        var w=e.Workshops.Single();
        var second=e with {Id=new(90),Workshops=[w with {Id=90,ReasonCode="Working"}]};
        var m=new BusinessMemory();
        var machine=new EquipmentView(new(40),new(1),"extract_field",1,new(2,2),e.InputId,new(40),EquipmentMode.Automatic,"Working",0,0,1,1,0);
        var initial=o with {Enterprises=[e,second],Equipment=[machine]};
        m.Observe(initial);
        var next=initial with {Tick=o.Tick+1000,Equipment=[machine with {CompletedCycles=600}],
            Enterprises=[e,second with {Workshops=[w with {Id=90,CompletedBatches=400}]}],
            Economics=o.Economics! with {Receipts=[new("flour",2,123,"ShopRevenue")]}};
        m.Observe(next);m.Observe(next);
        Assert.Equal((2L,123L),m.Paid("flour",next.Tick));
        Assert.Equal(0,m.Paid("bread",next.Tick).Units);
        Assert.Equal(1000,m.Stalled("line:"+w.Id,next.Tick));
        Assert.Equal(0,m.Stalled("line:90",next.Tick));
        Assert.Equal(0,m.Stalled("mine:40",next.Tick));
        var b=new Business(next,Settings,m);
        Assert.Equal(2,b.Lines.Length);
        Strategy.Review(b);
        Assert.DoesNotContain(m.Proposals,p=>p.Goal is "ExpandEnterprise" or "OutfitWorkshop");
        for (int i=0;i<400;i++)
        {
            m.Reject("site:"+i,"NoSafeVehiclePath",i,30);
            m.Update("line:"+(1000+i),i,i,i);
            m.Observe(next with {Tick=next.Tick+250L*(i+1)});
        }
        Assert.Equal(32,m.Failures.Count);
        Assert.Equal(BusinessMemory.Limit,m.Processes.Count);
        Assert.Equal(BusinessMemory.Limit,m.Sales.Count);
        Assert.True(m.Avoid("site:399",500));
        Assert.False(m.Avoid("site:399",3000));
    }

    [Fact]
    public void BlockedPackedEquipmentAfterAcceptedMoveReleasesOwnerInsteadOfReplayingPath()
    {
        var o=new SimulationEngine(FreeTradeTests.City(9)).ObserveController(new(1),true);
        var model=o.Fleet!.Models.First(m=>m.EquipmentTypeId=="extract_dairy");
        var site=o.Resources.First(r=>r.ItemId=="milk");
        var truck=new OwnedVehicle(80000,new(1),model.Id,new(70000),Driver:1);
        var packed=new EquipmentView(new(80000),new(1),"extract_dairy",1,o.Participant.Position,new(70000),
            new(80000),EquipmentMode.Off,"Packed",0,0,0,0,0){Deployed=false};
        var driven=o with {Tick=500,Fleet=o.Fleet with {Vehicles=[new(truck,model,o.Participant.Position,"Personal",default)]},
            Equipment=[packed],Resources=[..o.Resources.Select(r=>r==site ? r with {Owner=new(1)}:r)]};
        string path=Options.PathKey(site.Position);
        var state=new EntrepreneurState(Settings,new())
        {
            Active=new("Deploy","deploy:"+path,[new(ActionKind.MoveTo,Target:site.Position),
                new(ActionKind.PlaceEquipment,Equipment:packed.Id,ItemId:"milk")],
                new(8,8,"milk","PackedMachine",6,0,0,50,5,0,1,"Recover","",0,120,[]),null),
            Pending="move"
        };
        var checkpoint=new ControllerCheckpoint(EntrepreneurController.Kind,1,new(1),
            JsonSerializer.Serialize(state,SimulationJson.Options),["move"]);
        var controller=EntrepreneurController.Restore(checkpoint);
        Assert.Empty(controller.Decide(driven with {Participant=driven.Participant with {Busy=true}},
            [new("move",ResultStatus.Accepted,"Accepted",500)]).Actions);
        controller=EntrepreneurController.Restore(controller.Capture());
        var decision=controller.Decide(driven with {Tick=620},[]);
        Assert.Equal(ActionKind.LeaveVehicle,Assert.Single(decision.Actions).Kind);
        Assert.True(controller.Memory.Avoid(path,621));
        Assert.False(controller.Memory.Avoid(path,3000));
        Assert.Equal(1,controller.Memory.Cancelled);
    }

    [Fact]
    public void AnUnallocatedOrderDoesNotBecomeARealizedInvestment()
    {
        var o=new SimulationEngine(FreeTradeTests.City(9)).ObserveController(new(1),true);
        var m=new BusinessMemory();
        m.Investments.Add(new(8,"BuyTruck","milk",35000,50000,24000,0,12,100000,Status:"Ordered",Model:"sputnik20"));
        m.Observe(o with {Tick=100});
        Assert.Equal("NotAllocated",m.Investments.Single().Status);
        Assert.Equal(0,m.Investments.Single().ActualCost);
        Assert.True(m.Avoid("BuyTruck:8:milk:0:0",101));
    }

    [Fact]
    public void FullOutputStopsRawOrdersAndVacancyWarmupDoesNotInflateWages()
    {
        var o=Stopped().Engine.ObserveController(new(1),true);
        var e=o.Enterprises.Single();
        var w=e.Workshops.Single() with {ReasonCode="NoOutputSpace",BatchId=0,WorkDone=0,Staff=0};
        o=o with {Enterprises=[e with {Workshops=[w]}]};
        var b=new Business(o,Settings,new());
        var candidates=new Options(b,null);
        Supply.Materials(b,candidates,b.Lines.Single());
        Assert.Empty(candidates.Select(o.Tick+5).Item1.Steps);
        o=o with {Enterprises=[e with {Workshops=[w with {ReasonCode="NoStaff",BatchId=123}]}]};
        var normal=new EntrepreneurController(Settings).Decide(o,[]);
        Assert.DoesNotContain(normal.Actions,a=>a.Kind==ActionKind.SetWage);
        var g=o.EmploymentGroups.Single(x=>x.Id==w.GroupId);
        var unpaid=o with {EmploymentGroups=[g with {WageMinor=0,PendingWageMinor=null}]};
        var decision=new EntrepreneurController(Settings).Decide(unpaid,[]);
        Assert.Equal("AdjustWage",decision.Goal);
        Assert.Contains(decision.Actions.Single().Kind,new[]{ActionKind.MoveTo,ActionKind.SetWage});
    }

    [Theory, InlineData(NpcDifficulty.Easy,2), InlineData(NpcDifficulty.Medium,4), InlineData(NpcDifficulty.Hard,6)]
    public void DifficultyChangesSearchOnlyAndCustomReserveIsHonored(NpcDifficulty mode,int depth)
    {
        var o=new SimulationEngine(FreeTradeTests.City(9)).ObserveController(new(1),true);
        var settings=Settings with {Difficulty=mode,CashReserveMinor=1000000,DecisionIntervalTicks=17};
        var b=new Business(o,settings,new());
        Assert.Equal(depth,b.Depth);
        Assert.Equal(1000000,b.Reserve);
        Assert.Equal(o.Account.AvailableMinor,b.Cash);
        Assert.All(o.Enterprises,e=>Assert.Equal(o.Participant.Id,e.OwnerId));
        Assert.Throws<ArgumentException>(()=>new EntrepreneurController(settings).Decide(o with
            {Participant=o.Participant with {Id=new(2)}},[]));
    }
}

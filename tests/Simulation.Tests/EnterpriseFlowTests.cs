using System.Collections.Immutable;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class EnterpriseFlowTests
{
    private static readonly ControllerSettings Settings=new(1,"wood",CashReserveMinor:6000,
        BaseWageMinor:5,Difficulty:NpcDifficulty.Medium,CoherentEconomy:true);

    private static ScenarioDefinition City()
    {
        var d=FreeTradeTests.City(9);
        return d with { Buildings=[..d.Buildings!.Select(b=>b.Id==8?b with {TypeId="woodworking"}:b)] };
    }

    [Theory]
    [InlineData(0,4)]
    [InlineData(15,4)]
    [InlineData(16,6)]
    [InlineData(32,22)]
    [InlineData(48,24)]
    public void OneStockServesTwoWorkshopsInDeadlineOrder(long stock,long deadline)
    {
        Assert.Equal(deadline,Flow.Deadline([(4,18,16),(6,18,16)],stock));
    }

    [Fact]
    public void MissingComponentReservesRoomAndPreventsHoarding()
    {
        var o=new SimulationEngine(City()).ObserveController(new(1),true);
        var r=o.Map.Recipes.Single(x=>x.Id=="saw_planks");
        var recipe=r with {Inputs=[new("wood",16),new("stone",12)]};
        var plant=o.Enterprises.Single();
        var input=o.Inventories.Single(x=>x.Id==plant.InputId);
        o=o with { Map=o.Map with { Recipes=[..o.Map.Recipes.Select(x=>x==r?recipe:x)] },
            Inventories=[..o.Inventories.Select(x=>x==input?x with {Capacity=44}:x)] };
        var b=new Business(o,Settings,new());
        var line=b.Lines.Single() with {Price=200,Buyers=400,Held=0};
        var kit=Flow.Needs(b,[line]).ToArray();
        Assert.Equal(16,kit.Single(n=>n.Item=="wood").Missing);
        Assert.Equal(12,kit.Single(n=>n.Item=="stone").Missing);
        Assert.True(kit.Sum(n=>n.Value)<=line.Margin);
        var noStone=o with {Resources=[..o.Resources.Where(x=>x.ItemId!="stone")]};
        Assert.DoesNotContain(Flow.Needs(new(noStone,Settings with {TradeEnabled=false},new()),[line]),n=>n.Item=="wood");
    }

    [Fact]
    public void PartialLoadAndFutureDeadlineTriggerBeforeEmpty()
    {
        var o=new SimulationEngine(City()).ObserveController(new(1),true);
        var b=new Business(o,Settings,new());
        var l=b.Lines.Single();
        var line=l with { Price=240, Buyers=200,Held=0,
            Workshop=l.Workshop with {BatchId=8,WorkRequired=1800,WorkDone=1700,ProductivityPercent=100},
            Input=l.Input with { Stock=[new("wood",18,2)],OccupiedVolume=36 } };
        var n=Assert.Single(Flow.Needs(b,[line]));
        Assert.Equal(16,n.Stock);
        Assert.Equal(19,n.Deadline);
        Assert.True(n.Lead>n.Deadline && n.Missing>0);
        var options=new Options(b,null);
        Supply.Source(b,options,line,line.Input,n.Item,n.Missing,"Buffer",n.Value,false,n.Stock);
        var chosen=options.Select(5).Item1;
        var load=chosen.Steps.Last();
        Assert.True(load.Quantity<=b.Bag.Capacity/b.Volume("wood"));
        Assert.Equal(Math.Max(1,n.Value*load.Quantity/n.Missing),chosen.Details.Benefit);
    }

    [Fact]
    public void LateOrStuckRouteDoesNotCoverAStockout()
    {
        var r=new RouteRun(3,1,7,new("Сырьё",[new([new(1,"grain",true)]),new([new(2,"grain",false)])]));
        Assert.True(Freight.Timely(r,12,25,10,false));
        Assert.False(Freight.Timely(r,30,25,10,false));
        Assert.False(Freight.Timely(r,12,25,10,true));
        Assert.False(Freight.Timely(r with {State="NoDriver"},12,25,10,false));
        Assert.False(Freight.Timely(r with {Paused=true},12,25,10,false));
    }

    [Fact]
    public void SameStockDifferentWorkChangesUrgency()
    {
        var now=Freight.Dispatch(0,6,2,18,10,100,4,50);
        var later=Freight.Dispatch(0,6,16,18,10,100,4,50);
        Assert.True(now.Urgent);
        Assert.False(later.Urgent);
        Assert.Equal(6,later.WaitTicks);
        Assert.False(Freight.Dispatch(6,6,2,18,10,100,4,50).Urgent);
    }

    [Theory]
    [InlineData(2,0,0,0)]
    [InlineData(3,0,0,0)]
    [InlineData(1,2,0,0)]
    [InlineData(4,0,1,0)]
    [InlineData(4,0,0,1)]
    [InlineData(0,5,0,2)]
    public void FleetServiceCannotMoveTheSameShortageBetweenSites(long inBay,long inInput,long reserved,long expected)
    {
        const string part="lubricant";
        var o=new SimulationEngine(City()).ObserveController(new(1),true);
        var plant=o.Enterprises.Single();
        var input=o.Inventories.Single(x=>x.Id==plant.InputId);
        ControllerInventory bay=new(new(95001),input.Position,50,inBay,0,[new(part,inBay,reserved)]);
        var receiver=bay with {Id=new(95002),Stock=[],OccupiedVolume=0};
        o=o with { Inventories=[..o.Inventories.Select(x=>x==input ?
                input with {Stock=[new(part,inInput,0)],OccupiedVolume=inInput} : x),bay,receiver] };
        var b=new Business(o,Settings with {TradeEnabled=false},new(){Integration=8});
        var line=b.Lines.Single();
        b.Lines[0]=line with { Service=new(line.Id,"plant",bay.Id.Value,10000,100,0,[],0,0) };
        var target=line with {Input=receiver,Service=null,Plant=plant with {Id=new(95003)}};
        var options=new Options(b,null);
        Supply.Source(b,options,target,receiver,part,2,"FleetService",1000,true,1);
        var trips=options.Candidates.Where(p=>p.Goal=="OwnSupply").ToArray();
        if (expected==0) Assert.Empty(trips);
        else Assert.Equal(expected,Assert.Single(trips).Steps.Last().Quantity);
    }

    [Theory]
    [InlineData(1,0,0,0,true,false,8,0)]
    [InlineData(2,0,1,0,true,false,8,0)]
    [InlineData(3,0,0,2,true,false,8,0)]
    [InlineData(3,0,0,1,true,false,8,1)]
    [InlineData(1,1,0,0,true,false,8,1)]
    [InlineData(1,0,0,0,true,true,8,1)]
    [InlineData(1,0,0,0,false,false,8,1)]
    [InlineData(1,0,0,0,true,false,7,1)]
    public void ProjectCannotUndoDelegatedMaintenance(long inputCount,long bayCount,long reserved,long due,
        bool inbound,bool paused,int integration,long expected)
    {
        const string part="plank";
        var o=new SimulationEngine(City()).ObserveController(new(1),true);
        var plant=o.Enterprises.Single();
        var input=o.Inventories.Single(x=>x.Id==plant.InputId);
        ControllerInventory bay=new(new(95001),input.Position,50,bayCount,0,[new(part,bayCount,0)]);
        var receiver=bay with {Id=new(95002),Stock=[],OccupiedVolume=0};
        var policy=new EnterpriseMandate(1000,0,800,Paused:paused) {Planned=true};
        LogisticsView carrier=new(new(95005),new(1),plant.Id,plant.OutputId,new(95006),new(95007),
            true,0,"Waiting",0,null,1,default,default,inbound,[],0);
        o=o with {OwnLogistics=[carrier],Inventories=[..o.Inventories.Select(x=>x==input ?
                input with {Stock=[new(part,inputCount,reserved)],OccupiedVolume=inputCount} : x),bay,receiver]};
        var b=new Business(o,Settings with {TradeEnabled=false},new(){Integration=integration});
        var line=b.Lines.Single();
        b.Lines[0]=line with {Plant=plant with {Delegation=new(policy,"test",0,0,"Waiting")},
            Service=new(line.Id,"plant",bay.Id.Value,10000,100,0,
                [new(part,inputCount-reserved+bayCount,0,due,10)],0,0)};
        var target=line with {Input=receiver,Service=null,Plant=plant with {Id=new(95003)}};
        var options=new Options(b,null);
        Supply.Source(b,options,target,receiver,part,3,"ExpansionMaterials",1000,false,0);
        var trips=options.Candidates.Where(p=>p.Goal=="OwnSupply").ToArray();
        if (expected==0) Assert.Empty(trips);
        else Assert.Equal(expected,Assert.Single(trips).Steps.Last().Quantity);
    }

    [Theory]
    [InlineData("V12","coke",0,20,10)]
    [InlineData("V12","coke",2,20,8)]
    [InlineData("V12","coke",0,6,3)]
    [InlineData("V12","coke",0,1,0)]
    [InlineData("V12","coke",10,20,0)]
    [InlineData("V12","bread",0,20,0)]
    [InlineData("V11","coke",0,20,0)]
    public void StowFinishedGoodsAfterChangingRecipe(string version,string item,long held,long room,long expected)
    {
        var world=SupplyTests.Start("chemical",2,economy:IndustrialProgressionTests.Profile());
        var o=new SimulationEngine(world).ObserveController(new(1),true);
        var owner=new EntrepreneurController(Settings,version);
        var plant=o.Enterprises.Single();
        long volume=o.Map.Items.Single(i=>i.Id==item).UnitVolume*10;
        o=o with {Inventories=[..o.Inventories.Select(s=>s.Id==o.Participant.InventoryId
            ? s with {Capacity=volume,OccupiedVolume=volume,Stock=[new(item,10,held)]}
            : s.Id==plant.OutputId ? s with {ReservedCapacity=s.Capacity-room} : s)]};
        var b=new Business(o,Settings,owner.Memory);
        var line=Assert.Single(b.Lines);
        b.Lines[0]=line with {Recipe=o.Map.Recipes.Single(r=>r.Id=="make_bitumen")};
        var options=new Options(b,null);
        Operations.Stow(b,options);
        if(expected==0) { Assert.Empty(options.Candidates);return; }
        var stow=Assert.Single(options.Candidates);
        Assert.Equal("StowCargo",stow.Goal);
        var action=stow.Steps.Last();
        Assert.Equal(ActionKind.Transfer,action.Kind);
        Assert.Equal(o.Participant.InventoryId,action.Source);
        Assert.Equal(plant.OutputId,action.Destination);
        Assert.Equal(expected,action.Quantity);

        // Доступная операция уже предложена, возвращать партию вместо неё не нужно.
        var busy=new Options(b,null);
        busy.Add(line,"SellCapital","CapitalDemand",item,1,1,100,0,1,0,
            [new(ActionKind.SellAvailableToCapital,ItemId:item,Quantity:1)]);
        Operations.Stow(b,busy);
        Assert.Equal("SellCapital",Assert.Single(busy.Candidates).Goal);
    }

    [Fact]
    public void PhysicalDistanceDoesNotDependOnVehicleSpeedOrCart()
    {
        var o=new SimulationEngine(City()).ObserveController(new(1),true);
        var b=new Business(o,Settings,new());
        var truck=o.Fleet!.Models.Single(v=>v.Id=="sputnik20");
        var from=new Cell(90,6);
        var to=new Cell(91,6);
        var slow=Freight.Quote(b,from,to,truck with {Speed=1})!;
        var fast=Freight.Quote(b,from,to,truck)!;
        Assert.Equal(1,fast.Cells);
        Assert.True(fast.Ticks<slow.Ticks);
        Assert.Equal(fast.WearMinor,slow.WearMinor);
        Assert.Equal(800,Freight.Wear(500,new(TruckDistance:500),800));
        Assert.Equal(MovementTiming.TryFreightTicks(o,from,to,truck),fast.Ticks);
    }

    [Fact]
    public void TemporaryBlockExpiresAndDoesNotMaskUnrelatedTargets()
    {
        var memory=new BusinessMemory();
        for (int i=0;i<20;i++) memory.Reject("path:1,2","NoPath",i*120,30);
        Assert.True(memory.Avoid("path:1,2",2281));
        Assert.False(memory.Avoid("path:2,2",2281));
        Assert.False(memory.Avoid("path:1,2",2341));
    }

    [Fact]
    public void InstalledEquipmentFeedsConfiguredTruckWithoutManualHistoryAndSurvivesRestore()
    {
        var s=new GameSession(new(City()));
        var site=new Cell(8,12);
        Step(s,new(ActionKind.BuyResource,Target:site,ItemId:"wood"));
        var extractor=EquipmentClassesI6C22Tests.Buy(s,"wood");
        FleetE1Tests.Board(s,extractor);
        Move(s,site);
        Step(s,new(ActionKind.PlaceEquipment,Equipment:new(extractor.Id),ItemId:"wood"));
        Step(s,new(ActionKind.SetEquipmentMode,Equipment:new(extractor.Id),Mode:EquipmentMode.Automatic));
        var truck=FleetE1Tests.Buy(s,"sputnik20");
        Step(s,new(ActionKind.AssignVehicle,Enterprise:new(8),VehicleId:truck.Id));
        Move(s,new(99,6));
        ControllerObservation View()=>s.Engine.ObserveController(new(1),true);
        var o=View();
        var b=new Business(o,Settings,new());
        var opts=new Options(b,null);
        Freight.Route(b,opts,b.Lines.Single(),o.OwnLogistics.Single(),null,1000);
        var action=Assert.Single(opts.Select(5).Item1.Steps);
        Assert.True(action.Route!.Repeat);
        Step(s,action);
        bool Loaded()=>s.Engine.EventsSince(0).Any(e=>e.Type=="RouteLoaded");
        for (int i=0;i<500 && !Loaded();i++) s.Step();
        Assert.True(Loaded(),s.Engine.ActiveRoute(truck.Id)?.State);
        var loaded=View();
        var business=new Business(loaded,Settings,new());
        var cargo=business.Store(loaded.OwnLogistics.Single().CargoInventory);
        long wood=Business.Free(cargo,"wood");
        Assert.True(wood>0);
        Assert.Equal(wood,Freight.Expected(business,business.Lines.Single(),"wood",1000,50));
        var route=loaded.Retail!.Routes.Single();
        var delayed=loaded with {Retail=loaded.Retail with {Routes=[route with {Retry=loaded.Tick+2000}]}};
        Assert.Equal(0,Freight.Expected(new(delayed,Settings,new()),business.Lines.Single(),"wood",1000,50));
        Assert.Equal(0,Freight.Expected(business,business.Lines.Single(),"stone",1000,50));
        var c=FreeTradeTests.Resume(s);
        for (int i=0;i<600 && s.Engine.ActiveRoute(truck.Id)!.DeliveredVolume==0;i++) s.Step();
        Assert.True(s.Engine.ActiveRoute(truck.Id)!.DeliveredVolume>0,s.Engine.ActiveRoute(truck.Id)?.State);
        c.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),c.Engine.ComputeStateHash());
        Assert.True(View().Equipment.Single().CompletedCycles>0);
        var active=View();
        var blocked=active with { Participant=active.Participant with { Position=b.Lines[0].Input.Position },
            Retail=active.Retail! with {Routes=[active.Retail!.Routes.Single() with {Stop=1,Started=1,Paused=false}]} };
        var shared=new Business(blocked with {Map=blocked.Map with {NonBlockingTraffic=true}},Settings,new());
        var stay=new Options(shared,null);
        Operations.YieldAccess(shared,stay);
        Assert.Empty(stay.Candidates);
        var waiting=new Business(blocked with {Map=blocked.Map with {NonBlockingTraffic=false}},Settings,new());
        var clear=new Options(waiting,null);
        Operations.YieldAccess(waiting,clear);
        var move=Assert.Single(clear.Select(waiting.Tick+5).Item1.Steps);
        Assert.Equal(ActionKind.MoveTo,move.Kind);
        Assert.NotEqual(blocked.Participant.Position,move.Target);
    }
}

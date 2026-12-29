using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

// Подготовлена география. Покупки, вождение, часы, коллизии и проверка баланса штатные.
public sealed class TrafficRecoveryTests
{
    [Fact]
    public void ReleasedDriverWithClearedAssistancePathDoesNotIndexMissingDestination()
    {
        var (s,car)=I2Fixture.Car(offroad:true);
        I2Fixture.Move(s,new(12,2));
        I2Fixture.Step(s,new(ActionKind.LeaveVehicle));
        // Точное промежуточное состояние после MovementBlocked и высадки в M2, t12553.
        var field=typeof(SimulationEngine).GetField("_traffic",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
        var traffic=(Dictionary<long,TrafficVehicle>)field.GetValue(s.Engine)!;
        traffic[car.Id]=traffic[car.Id] with {Path=[],Index=0,Resume=null,Assistance=true};
        s.Step();
        var updated=I2Fixture.Traffic(s,car.Id);
        Assert.False(updated.Assistance);
        Assert.Empty(updated.Path);
        Assert.Equal(0,s.Engine.InspectFleet()!.Vehicles.Single(v=>v.Id==car.Id).Driver);
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
    }

    [Fact]
    public void WideBodyBacksOutOfPrivateDeadEndAlongTheReservedEdgeAndRestoresMidway()
    {
        var world = I2Fixture.Definition(offroad:true);
        var site = world.ResourceNodes[0] with { Rules = new(Public:false) };
        Cell[] walls = [new(43,4),new(45,4),new(44,5)];
        world = world with
        {
            ResourceNodes = [..world.ResourceNodes,..walls.Select(c=>site with{Position=c})],
            Layout = world.Layout! with
            {
                ResourceDistricts = [..world.Layout.ResourceDistricts.Select(d=>d.Cells.Contains(site.Position)
                    ? d with { Cells = [..d.Cells,..walls] }
                    : d)]
            }
        };
        var s = new GameSession(new(world));
        Cell exit = new(44,3), end = new(44,4);
        var car = I1Fixture.Car(s,"trakt_d1",start:exit);
        I1Fixture.Move(s,end);
        long units = BillingE3Tests.TotalUnits(s);
        I2Fixture.Step(s,new(ActionKind.MoveTo,Target:exit));
        for (int i=0;i<10 && I2Fixture.Traffic(s,car.Id).Progress==0;i++) s.Step();
        var motion = I2Fixture.Traffic(s,car.Id);
        Assert.InRange(motion.Progress,1,799);
        Assert.Equal(exit,motion.Path[motion.Index+1]);
        Assert.Equal(1,s.Engine.InspectFleet()!.Vehicles.Single().FacingZ);
        var restored = CheckpointStore.Decode(CheckpointStore.Encode(s));
        for (int i=0;i<20 && s.Engine.Observe(new(1)).Participant.Busy;i++)
        {
            s.Step();
            restored.Step();
        }
        Assert.Equal(s.Engine.ComputeStateHash(),restored.Engine.ComputeStateHash());
        Assert.False(s.Engine.Observe(new(1)).Participant.Busy);
        Assert.Equal(exit,s.Engine.Observe(new(1)).Participant.Position);
        Assert.Equal(1,s.Engine.InspectFleet()!.Vehicles.Single().FacingZ);
        Assert.Equal(units,BillingE3Tests.TotalUnits(s)); // Плата за дороги на грунте вне сети не начисляется.
    }

    [Fact]
    public void OwnerOnlyStepsAsideForOwnActiveFreightAfterARealWait()
    {
        var line = ExtractionLogisticsTests.FullHopper(true);
        var owner = line.Engine.Observe(new(1));
        var truck = Assert.Single(owner.OwnLogistics);
        StorageC1Tests.Step(line,new(ActionKind.SetTransportRoute, Logistics:truck.Id,
            Source:Assert.Single(owner.OwnEquipment).StorageId,
            Destination:Assert.Single(owner.OwnEnterprises).InputId, ItemId:"wood", Enabled:true));
        line.AdvanceTo(line.Engine.Tick+4);
        var active = Assert.Single(line.Engine.Observe(new(1)).OwnLogistics);
        Assert.NotNull(active.Trip);

        // Переносим только разрешённую телеметрию рейса на карту с физическими полосами.
        var world = SustainableEconomyTests.World();
        var s = new GameSession(new(world with { Economy=world.Economy! with { NonBlockingTraffic=false } }));
        I2Fixture.Move(s,new(19,0));
        s.AdvanceTo(s.Engine.Tick+120);
        var o = s.Engine.ObserveController(new(1),true);
        var roads = Assert.IsType<RoadObservation>(o.Roads);
        var traffic = new TrafficVehicle(active.VehicleId,[new(20,0),o.Participant.Position,new(18,0)],
            WaitingSince:o.Tick-roads.Rules.WarningTicks);
        ControllerDecision Next(TrafficVehicle t,LogisticsView l) =>
            NpcEconomyG1Tests.Controller(1).Decide(o with
            {
                Roads=roads with { OwnTraffic=[t] }, OwnLogistics=[l]
            },[]);
        Assert.NotEqual("ClearFreightStop",Next(traffic with {WaitingSince=o.Tick},active).Goal);
        Assert.NotEqual("ClearFreightStop",Next(traffic,truck).Goal);
        var departure = traffic with { Index=1, Reason="TurnSpaceOccupied" };
        Assert.NotEqual("ClearFreightStop",Next(departure,active).Goal);
        var rules = o.Economics!;
        var industrial = o with
        {
            Economics=rules with { EnterpriseSupply=rules.EnterpriseSupply! with { IndustrialPlanning=true } },
            Roads=roads with { OwnTraffic=[departure] }, OwnLogistics=[active]
        };
        Assert.NotEqual("ClearFreightStop",NpcEconomyG1Tests.Controller(1).Decide(industrial with
            { Map=industrial.Map with { NonBlockingTraffic=true } },[]).Goal);
        var away = NpcEconomyG1Tests.Controller(1).Decide(industrial, []);
        Assert.Equal("ClearFreightStop",away.Goal);
        Assert.NotEqual(departure.Path[2],Assert.Single(away.Actions).Target);
        // Объезд через другой подъезд невозможен, если свободный владелец
        // ждёт свой груз в самой конечной клетке. Даём разъезду завершиться.
        var inbound = traffic with { Path=[new(17,0),new(18,0),o.Participant.Position],
            Reason="TrafficWaiting", WaitingSince=o.Tick-roads.Rules.WarningTicks-roads.Rules.ReleaseTicks };
        var city = industrial with
        {
            Economics=rules with { EnterpriseSupply=rules.EnterpriseSupply! with { CityPlanning=true } },
            Roads=roads with { OwnTraffic=[inbound] }
        };
        ControllerDecision Incoming(ControllerObservation view) => NpcEconomyG1Tests.Controller(1).Decide(view,[]);
        Assert.NotEqual("ClearFreightStop",Next(inbound,active).Goal);
        Assert.NotEqual("ClearFreightStop",Incoming(city with { OwnLogistics=[truck] }).Goal);
        Assert.NotEqual("ClearFreightStop",Incoming(city with
        {
            Roads=roads with { OwnTraffic=[inbound with { WaitingSince=inbound.WaitingSince+1 }] }
        }).Goal);
        var release=Incoming(city);
        Assert.Equal("ClearFreightStop",release.Goal);
        Assert.DoesNotContain(Assert.Single(release.Actions).Target,inbound.Path);

        var decision = Next(traffic,active);
        Assert.Equal("ClearFreightStop",decision.Goal);
        var move = Assert.Single(decision.Actions);
        Assert.Equal(ActionKind.MoveTo,move.Kind);
        Assert.Equal(new Cell(19,1),move.Target);
        StorageC1Tests.Step(s,move);
        Finish(s);
        Assert.Equal(move.Target,Person(s,1).Position);
    }

    private static ParticipantView Person(GameSession session,long id) =>
        session.Engine.Observe(new(id)).Participant;

    private static void Start(GameSession s,params (long Id,Cell Destination)[] trips)
    {
        var commands = trips.Select(p => s.Send(new(p.Id),new(ActionKind.MoveTo,Target:p.Destination))).ToArray();
        s.Step();
        foreach (var id in commands)
            Assert.True(s.Engine.Result(id)?.Status == ResultStatus.Accepted,s.Engine.Result(id)?.ReasonCode);
    }

    private static MovementReport Finish(GameSession s,int budget=180,bool save=false)
    {
        var monitor = new MovementMonitor();
        monitor.Sample(s.Engine);
        GameSession? copy = null;
        MovementMonitor? resumed = null;
        while (s.Engine.Inspect().Participants.Any(p=>p.Busy) && budget-->0)
        {
            if (save && copy is null && monitor.Capture().Objects.Any(x=>x.WaitTicks>0))
            {
                copy = CheckpointStore.Decode(CheckpointStore.Encode(s));
                resumed = new(monitor.Capture());
            }
            s.Step();
            monitor.Sample(s.Engine);
            if (copy is null) continue;
            copy.Step();
            resumed!.Sample(copy.Engine);
            Assert.Equal(monitor.Capture().Objects,resumed.Capture().Objects);
        }
        if (save)
        {
            Assert.NotNull(copy);
            Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
            Assert.Equal(s.Engine.Ledger(),copy.Engine.Ledger());
        }
        Assert.True(budget>0,string.Join("\n",monitor.Capture().Objects.AsEnumerable()));
        return monitor.Capture();
    }

    [Fact]
    public void TwoPedestriansCrossOnMapEdge()
    {
        var s = new GameSession(new(I2Fixture.Definition()));
        Cell a = new(18,0), b = new(26,0);
        I2Fixture.Move(s,a);
        I2Fixture.Move(s,b,2);
        Start(s,(1,b),(2,a));
        Finish(s);
        Assert.Equal(a,Person(s,2).Position);
        Assert.Equal(b,Person(s,1).Position);
    }

    [Theory]
    [InlineData(42,23,3,1,false)]
    [InlineData(137,20,0,-1,false)]
    [InlineData(987,23,3,1,true)]
    public void DriverMeetsWalkerOnOwnersEdges(ulong seed,int x,int z,int direction,bool cart)
    {
        var world = SustainableEconomyTests.World();
        var s = new GameSession(new(world with
        {
            Seed=seed,
            Participants=[..world.Participants.Select(p=>p.Id==1 ? p with { CashMinor=500000 } : p)]
        }));
        if (cart)
        {
            I2Fixture.Move(s,s.Engine.FleetOf(new(2))!.Dealer,2);
            I2Fixture.Step(s,new(ActionKind.BuyHandcart),2);
        }
        Cell meeting = new(x+direction,z), foot = z==3 ? new(11,2) : new(28,3);
        Cell road = z==3 ? new(30,3) : new(11,0);
        var car = I1Fixture.Car(s,"sputnik20",1,new(x-direction,z));
        I2Fixture.Move(s,meeting,2);
        Start(s,(2,foot),(1,road));
        var report = Finish(s);
        Assert.Equal(foot,Person(s,2).Position);
        if (cart) Assert.Equal(foot,s.Engine.HandcartOf(new(2))!.Position);
        Assert.Equal(road,Person(s,1).Position);
        Assert.Contains(report.Objects,x=>x.Id==car.Id && x.Kind=="Vehicle");
        Assert.All(report.Objects,x=>Assert.InRange(x.MaxWait,0,20));
    }

    [Fact]
    public void OwnerHaulStopsCountingAtBlockedDestinationWithoutRecordingAnArrival()
    {
        var (s,_)=I2Fixture.Car();
        Cell stop=new(15,1);
        I2Fixture.Move(s,stop,2);
        var haul=new OwnerHaul();
        long sequence=s.Engine.EventsSince(0).Last().Sequence;
        s.StateSampled+=world=>
        {
            var delta=s.Engine.EventsSince(sequence);
            haul.Observe(s.Engine,world,delta,[]);
            if (delta.Length>0) sequence=delta[^1].Sequence;
        };
        Start(s,(1,stop));
        Assert.Equal(1,haul.Moves);
        Finish(s);
        Assert.Equal(1,haul.InterruptedLegs);
        Assert.False(haul.Current[1].Moving);
        Assert.Equal(0,haul.Trips);
        long elapsed=haul.Moves;
        s.AdvanceTo(s.Engine.Tick+20);
        Assert.Equal(elapsed,haul.Moves);
        Assert.NotEqual(stop,Person(s,1).Position);
    }

    [Fact]
    public void OccupiedDestinationDoesNotAcquireAnArrivalOrKeepBusyForever()
    {
        var (s,car) = I2Fixture.Car();
        Cell stop = new(15,1);
        I2Fixture.Move(s,stop,2);
        Start(s,(1,stop));
        long tick = s.Engine.Tick;
        var report = Finish(s,save:true);
        var item = report.Objects.Single(x=>x.Id==car.Id);
        Assert.True(item.LongWait>0 && item.Replans>0);
        Assert.Equal("Stopped",item.Resolution);
        Assert.NotEqual(stop,Person(s,1).Position);
        Assert.DoesNotContain(s.Engine.EventsSince(0),e=>e.Type=="MovementArrived" && e.Tick>=tick);
        Assert.Contains(s.Engine.EventsSince(0),e=>e.Type=="MovementBlocked");
        Assert.Equal(stop,Person(s,2).Position);
        Assert.True(item.WaitSinceProgress > 0);
        var monitor = new MovementMonitor(report);
        Start(s,(1,stop));
        monitor.Sample(s.Engine);
        s.Step();
        monitor.Sample(s.Engine);
        var retry = monitor.Capture().Objects.Single(x=>x.Id==car.Id);
        Assert.Equal(item.LastProgress,retry.LastProgress);
        Assert.True(retry.WaitSinceProgress>item.WaitSinceProgress);
        Assert.True(retry.WaitTicks<retry.Threshold && retry.Warning);
        Finish(s);
        I2Fixture.Move(s,new(19,1),2);
        I2Fixture.Move(s,stop);
        monitor.Sample(s.Engine);
        Assert.Equal(0,monitor.Capture().Objects.Single(x=>x.Id==car.Id).WaitSinceProgress);
        Assert.Equal(stop,Person(s,1).Position);
    }

    [Fact]
    public void ParkedCarHasRealWalkAroundAndItsCargoStaysPut()
    {
        var (s,car) = I2Fixture.Car(offroad:true);
        I2Fixture.Move(s,new(12,2));
        I2Fixture.Step(s,new(ActionKind.LeaveVehicle));
        I2Fixture.Move(s,new(10,2),2);
        Cell goal = new(15,2);
        var route = s.Engine.PreviewMovement(new(2),goal);
        Assert.True(route.Allowed);
        Assert.DoesNotContain(new Cell(12,2),route.Path);
        Start(s,(2,goal));
        Finish(s);
        Assert.Equal(goal,Person(s,2).Position);
        var vehicle = s.Engine.FleetOf(new(1))!.Vehicles.Single();
        Assert.Equal(car.CargoInventory,vehicle.Vehicle.CargoInventory);
        Assert.Equal(new Cell(12,2),vehicle.Position);
    }

    [Theory]
    [InlineData(42)]
    [InlineData(89)]
    public void FourCarsBreakCircularWaitAtIntersection(ulong seed) =>
        ExerciseIntersection(I2Fixture.Definition(offroad:true),seed);

    internal static void ExerciseIntersection(ScenarioDefinition d,ulong seed)
    {
        Cell[] square = [new(35,2),new(36,2),new(36,3),new(35,3)];
        // Полоса поперечной улицы даёт законный выход вокруг уже занятых конечных точек.
        Cell[] crossing = [..Enumerable.Range(34,5).Select(x=>new Cell(x,4)),
            ..Enumerable.Range(34,5).Select(x=>new Cell(x,3))];
        var s = new GameSession(new(d with
        {
            Plots=[..d.Plots!,new(92,new(32,3),10000,IsShopSite:true),new(93,new(33,3),10000,IsShopSite:true)],
            Layout=d.Layout! with { RoadCorridorCells=[..d.Layout.RoadCorridorCells,..crossing], MarketStalls=[..d.Layout.MarketStalls,new("third",new(32,3)),new("last",new(33,3))] },
            Seed=seed, Participants=[..Enumerable.Range(1,4).Select(n=>new ParticipantDefinition(n,10000000,new(n,8),2000))]
        }));
        string[] models = ["sputnik20","muravey70","eger70","muravey70"];
        for(int i=0;i<4;i++) I1Fixture.Car(s,models[i],i+1,square[i]);
        for (int i=0;i<4;i++) Assert.Equal(square[i],Person(s,i+1).Position);
        var goals = square.Skip(1).Append(square[0]).ToArray();
        Start(s,goals.Select((p,i)=>((long)i+1,p)).ToArray());
        var report = Finish(s,save:true);
        Assert.Contains(report.Objects,x=>x.Cycles>0);
        for (int i=0;i<4;i++) Assert.Equal(goals[i],Person(s,i+1).Position);
        Assert.Equal(4,s.Engine.InspectFleet()!.Vehicles.Select(v=>v.CargoInventory).Distinct().Count());
    }
}

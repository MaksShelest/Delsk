using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class NonBlockingTrafficTests
{
    private static GameSession Session()
    {
        var world = I2Fixture.Definition();
        return new(new(world with { Economy=world.Economy! with { NonBlockingTraffic=true } }));
    }

    private static ActorState Driver(GameSession s)
    {
        var actors=typeof(SimulationEngine).GetField("_actors",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
        return ((Dictionary<long,ActorState>)actors.GetValue(s.Engine)!)[1];
    }

    [Fact]
    public void LostDestinationBeforeFirstTravelCannotKeepDriverBusy()
    {
        var s=Session();
        var car=I2LaneTrafficTests.Buy(s,1,"sputnik20",new(12,1));
        I2Fixture.Step(s,new(ActionKind.MoveTo,Target:new(44,1)));
        // Имитация недоступной цели после приёма команды, до построения траектории.
        Driver(s).Job!.Path[^1]=new(-1,1);
        s.Step();
        Assert.Null(Driver(s).Job);
        Assert.Equal(new Cell(12,1),Driver(s).Position);
        Assert.Empty(I2Fixture.Traffic(s,car.Id).Path);
        Assert.Contains(s.Engine.EventsSince(0),e=>e.Type=="MovementBlocked" && e.ReasonCode=="NoSafeVehiclePath");
        I2Fixture.Move(s,new(16,1));
        Assert.Equal(new Cell(16,1),Driver(s).Position);
    }

    [Fact]
    public void NewGoalDuringPaidEdgeFinishesOnlyThatEdgeWithoutDroppingStock()
    {
        var s=Session();
        var truck=FleetE1Tests.Buy(s,"vector200");
        StorageC1Tests.Harvest(s,"gravel",1);
        StorageC1Tests.Put(s,truck.CargoInventory,"gravel",1);
        FleetE1Tests.Board(s,truck);
        I2Fixture.Move(s,new(12,1));
        I2Fixture.Step(s,new(ActionKind.MoveTo,Target:new(117,1)));
        for(int i=0;i<20 && I2Fixture.Traffic(s,truck.Id).Progress==0;i++) s.Step();
        var t=I2Fixture.Traffic(s,truck.Id);
        Assert.True(t.Progress>0);
        // Старый исполнитель продолжал возвращать false без продвижения.
        Driver(s).Job!.Path[^1]=new(9,1);
        s.Step();
        Assert.Equal(t.Path[t.Index+1],Driver(s).Position);
        Assert.Contains(s.Engine.EventsSince(0),e=>e.Type=="MovementRecovered");
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
        for(int i=0;i<80 && Driver(s).Job!=null;i++){s.Step();copy.Step();}
        Assert.Equal(new Cell(9,1),Driver(s).Position);
        Assert.Equal(1,FleetE1Tests.Stock(s,truck.CargoInventory,"gravel"));
        Assert.Equal(copy.Engine.ComputeStateHash(),s.Engine.ComputeStateHash());
    }

    [Fact]
    public void CrossingSameDestinationAndParkedTruckKeepTimeAndBills()
    {
        var s=Session();
        var a=I2LaneTrafficTests.Buy(s,1,"sputnik20",new(8,1));
        var b=I2LaneTrafficTests.Buy(s,2,"eger70",new(22,1));
        // Контроль учитывает и плату за дугу разворота каждой машины.
        var serial=CheckpointStore.Decode(CheckpointStore.Encode(s));
        I2Fixture.Move(serial,new(22,1),1);
        I2Fixture.Move(serial,new(8,1),2);
        s.Send(new(1),new(ActionKind.MoveTo,Target:new(22,1)));
        s.Send(new(2),new(ActionKind.MoveTo,Target:new(8,1)));
        s.Step(); s.Step();
        Assert.True(s.Engine.Observe(new(1)).Participant.Busy);
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
        for (int i=0;i<30;i++)
        {
            s.Step(); copy.Step();
            Assert.All(s.Engine.InspectRoads()!.Traffic,t=>
            {
                Assert.Null(t.Resume);
                Assert.False(t.Assistance);
                Assert.Equal(0,t.WaitingSince);
            });
        }
        Assert.Equal(copy.Engine.ComputeStateHash(),s.Engine.ComputeStateHash());
        Assert.Equal(new Cell(22,1),s.Engine.Observe(new(1)).Participant.Position);
        Assert.Equal(new Cell(8,1),s.Engine.Observe(new(2)).Participant.Position);
        foreach (long actor in new long[]{1,2})
            Assert.Equal(BillingE3Tests.TotalUnits(serial,actor),BillingE3Tests.TotalUnits(s,actor));
        Cell stop=new(15,1);
        s.Send(new(1),new(ActionKind.MoveTo,Target:stop));
        s.Send(new(2),new(ActionKind.MoveTo,Target:stop));
        s.AdvanceTo(s.Engine.Tick+28);
        Assert.Equal(stop,s.Engine.Observe(new(1)).Participant.Position);
        Assert.Equal(stop,s.Engine.Observe(new(2)).Participant.Position);
        s.SetTravelHeading(new(1),1,0);
        I2Fixture.Quanta(s,35);
        Assert.True(s.Engine.Observe(new(1)).Participant.Position.X>15);
        Assert.Equal(stop,s.Engine.Observe(new(2)).Participant.Position);
        Assert.NotEqual("TurnSpaceOccupied",I2Fixture.Traffic(s,a.Id).Reason);
        Assert.NotEqual("ClearingPassage",I2Fixture.Traffic(s,b.Id).Reason);
    }

    [Fact]
    public void FleetCanParkAtOneStopWithoutMovingOtherVehicles()
    {
        var s=Session();
        Cell stop=new(12,1);
        foreach (var model in new[]{"sputnik20","eger70","muravey70","vector200","trakt_d1"})
        {
            var v=I2LaneTrafficTests.Buy(s,1,model,stop);
            I2Fixture.Step(s,new(ActionKind.LeaveVehicle,VehicleId:v.Id));
        }
        s.AdvanceTo(s.Engine.Tick+150);
        var fleet=s.Engine.FleetOf(new(1))!;
        Assert.Equal(5,fleet.Vehicles.Length);
        Assert.All(fleet.Vehicles,v=>Assert.Equal(stop,v.Position));
        FleetE1Tests.RestoreAndReplay(s);
    }

    [Fact]
    public void WalkerCanCrossAndStandOnParkedCarButCannotLeaveMap()
    {
        var s=Session();
        I2LaneTrafficTests.Buy(s,1,"sputnik20",new(12,1));
        I2Fixture.Move(s,new(12,1),2);
        I2Fixture.Move(s,new(25,1),1);
        I2Fixture.Move(s,new(25,1),2);
        Assert.False(s.Engine.PreviewMovement(new(1),new(-1,1)).Allowed);
        Assert.False(s.Engine.PreviewMovement(new(2),new(-1,1)).Allowed);
        RoadE2Tests.Exact(s,"overlap");
    }
}

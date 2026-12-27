using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class SharedFreightTests
{
    // Добавляем второй цех для независимого назначения второго водителя.
    private static ScenarioDefinition Definition()
    {
        var world = RoadFreightE2Tests.Definition();
        var layout = world.Layout!;
        Cell[] cells = [new(1,4), new(2,4), new(1,5), new(2,5), new(1,6), new(2,6)];
        Cell[] approach = [new(1,2), new(1,3)];
        var road = layout.RoadCenterCells.Union(approach).ToArray();
        return world with
        {
            Economy = world.Economy! with { Movement = MovementRules.I1, VehicleControl = VehicleControlRules.I2 },
            Buildings = [..world.Buildings!, new(11,1,new(1,4),"woodworking")],
            Plots = [..world.Plots!, ..cells.Select((c,n) => new PlotDefinition(200+n,c,10000,OwnerId:1))],
            Layout = layout with
            {
                IndustrialLots = [..layout.IndustrialLots, new("lot-4",cells,new(1,3))],
                RoadCenterCells = road, RoadCorridorCells = [..layout.RoadCorridorCells.Union(approach)],
                InitialCityDirtCells = road
            }
        };
    }

    private static void Assign(GameSession s, string model, long enterprise)
    {
        var truck = FleetE1Tests.Buy(s,model);
        FleetE1Tests.Board(s,truck);
        Move(s,s.Engine.Observe(new(1)).OwnBuildings.Single(b => b.Id.Value == enterprise).Position);
        Step(s,new(ActionKind.LeaveVehicle,VehicleId:truck.Id));
        Step(s,new(ActionKind.AssignVehicle,VehicleId:truck.Id,Enterprise:new(enterprise)));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void TwoVehiclesSharePickupAndDestinationThenReturnEmptyEvenIfTheRouteWasDisabled(bool free)
    {
        var world = Definition();
        var s = new GameSession(new(world with { Economy=world.Economy! with { NonBlockingTraffic=free } }));
        LogisticsView[] Lines() => [..s.Engine.Observe(new(1)).OwnLogistics];
        InventoryId Storage(long id) => s.Engine.Observe(new(1)).OwnBuildings.Single(b => b.Id.Value == id).InputId;
        var source = Storage(9);
        var target = Storage(10);
        var from = Inventory(s,source).Position;
        var to = Inventory(s,target).Position;

        Harvest(s,"wood",45);
        Put(s,source,"wood",45);
        Assign(s,"sputnik20",8);
        Assign(s,"muravey70",11);
        Move(s,new(14,8));
        GameAction Route(LogisticsView l, bool enabled) => new(ActionKind.SetTransportRoute,Logistics:l.Id,
            Source:source,Destination:target,ItemId:"wood",Enabled:enabled);
        var dispatch = Lines().Select(l => s.Send(new(1),Route(l,true))).ToArray();
        s.Step();
        Assert.Equal(2,dispatch.Length);
        Assert.All(dispatch,id => Assert.Equal(ResultStatus.Accepted,s.Engine.Result(id)!.Status));
        for (int i=0; i<10 && Lines().Any(l => l.Trip is null); ++i) s.Step();

        var frame = s.Engine.Inspect();
        InventoryView Bin(InventoryId id) => frame.Inventories.Single(i => i.Id == id);
        long Wood(InventoryId id) => Bin(id).Stock.Where(p => p.ItemId == "wood").Sum(p => p.Quantity);
        Assert.All(frame.Logistics,l =>
        {
            var t = Assert.IsType<LogisticsTripView>(l.Trip);
            Assert.Equal("FetchingEmpty",t.State);
            Assert.Equal(from,t.Path[^1]);
            Assert.Equal(to,t.Freight!.ToDestination[^1]);
        });
        Assert.Equal(45,frame.Logistics.Sum(l => l.Trip!.Quantity));
        Assert.Equal(45,Assert.Single(Bin(source).Stock).Reserved);
        Assert.Equal(90,Bin(target).ReservedCapacity);
        var checkpoint = CheckpointStore.Decode(CheckpointStore.Encode(s));

        bool together = false;
        var returning = new HashSet<long>();
        var cancelled = new Dictionary<long,string>();
        long deadline = s.Engine.Tick + 800;
        while (frame.Logistics.Any(l => l.Trip is not null) && s.Engine.Tick < deadline)
        {
            var before = frame.Logistics;
            together |= before.All(l => l.Trip?.State == "Outbound");
            Assert.Equal(45,Wood(source) + Wood(target) + before.Sum(l => Wood(l.CargoInventory)));
            foreach (var line in before)
            {
                if (line.Trip is not { } t) continue;
                Assert.Equal(t.Position,Bin(line.CargoInventory).Position);
                Assert.Equal(t.Freight!.Cargo,Wood(line.CargoInventory));
                if (t.State == "Loading") Assert.Equal(from,t.Position);
                if (t.State == "Unloading") Assert.Equal(to,t.Position);
                if (t.State == "Outbound" && !cancelled.ContainsKey(line.VehicleId))
                    cancelled.Add(line.VehicleId,s.Send(new(1),Route(line,false)));
                if (t.State == "ReturningEmpty")
                {
                    Assert.Equal(0,Wood(line.CargoInventory));
                    returning.Add(line.VehicleId);
                }
            }
            s.Step();
            frame = s.Engine.Inspect();
            foreach (var line in before)
            {
                if (line.Trip is not { Freight: { } freight } trip) continue;
                long delta = Wood(line.CargoInventory) - freight.Cargo;
                if (delta == 0) continue;
                Assert.Equal(delta > 0 ? "Loading" : "Unloading",trip.State);
                Assert.Equal(trip.Position,Bin(line.CargoInventory).Position);
            }
        }

        Assert.True(together);
        Assert.Equal(2,cancelled.Count);
        Assert.All(cancelled.Values,id => Assert.Equal(ResultStatus.Accepted,s.Engine.Result(id)!.Status));
        Assert.Equal(2,returning.Count);
        Assert.All(frame.Logistics,l =>
        {
            Assert.Null(l.Trip);
            Assert.Equal(1,l.CompletedTrips);
            Assert.Equal(Bin(l.SourceInventory).Position,Bin(l.CargoInventory).Position);
            Assert.Empty(Bin(l.CargoInventory).Stock);
            Assert.False(Assert.Single(l.Queue).Enabled);
        });
        Assert.Equal(0,Wood(source));
        Assert.Equal(45,Wood(target));
        Assert.Equal(0,Bin(source).ReservedCapacity);
        Assert.Equal(0,Bin(target).ReservedCapacity);
        Assert.Equal(0,Assert.Single(Bin(target).Stock).Reserved);
        foreach (var c in s.CommandTape.Where(c => c.Command.IssuedAtTick >= checkpoint.Engine.Tick))
        {
            checkpoint.AdvanceTo(c.Command.IssuedAtTick);
            checkpoint.Send(c.Command.ActorId,c.Command.Action);
        }
        checkpoint.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),checkpoint.Engine.ComputeStateHash());
        FleetE1Tests.RestoreAndReplay(s);
    }
}

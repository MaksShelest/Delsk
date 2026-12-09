using Agents.Algorithmic;
using Agents.Llm;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class ContinuousProductionTests
{
    private static AlgorithmicController Controller(bool experimental = true) => new(
        new(1, "wood", CoherentEconomy: true, TradeEnabled: false, PoliticsEnabled: false,
            ProductionPolicy: experimental ? AlgorithmicController.ContinuousProductionPolicy : null), 42, [1, 2]);

    [Fact]
    public void StartsSupplyBeforeTheControlThresholdWhenTheRouteIsLong()
    {
        var world = new SimulationEngine(Fixtures.Cycle());
        var o = world.ObserveController(new(1));
        var input = o.Enterprises[0].InputId;
        o = o with
        {
            Participant = o.Participant with { Position = new(20, 0) },
            Inventories = [..o.Inventories.Select(i => i.Id == input
                ? i with { Stock = [new("wood", 10, 0)], OccupiedVolume = 10 } : i)]
        };
        var experimental = Controller().AdvisoryOptions(o);
        var control = Controller(false).AdvisoryOptions(o);
        var supply = Assert.Single(experimental.Where(p => p.Goal == "SupplyProduction"));
        Assert.Equal(ActionKind.MoveTo, supply.Actions[0].Kind);
        Assert.Equal(input, supply.Actions[^1].Destination);
        Assert.InRange(supply.Actions[^1].Quantity, 2, 30);
        Assert.DoesNotContain(control, p => p.Goal == "SupplyProduction");
    }

    [Fact]
    public void RelievesOutputBeforeItFillsOnlyWithAReachablePayingBuyer()
    {
        var world = new SimulationEngine(Fixtures.Cycle(outputCapacity: 4));
        var o = world.ObserveController(new(1));
        var output = o.Enterprises[0].OutputId;
        o = o with
        {
            Inventories = [..o.Inventories.Select(i => i.Id == output
                ? i with { Stock = [new("plank", 3, 0)], OccupiedVolume = 3 } : i)]
        };
        var option = Assert.Single(Controller().AdvisoryOptions(o).Where(p => p.Goal == "SellOutput"));
        Assert.Equal(output, option.Actions.First(a => a.Kind == ActionKind.Transfer).Source);
        Assert.Equal(ActionKind.SellAvailableToCapital, option.Actions[^1].Kind);
        Assert.DoesNotContain(Controller().AdvisoryOptions(o with { CapitalOffers = [] }),
            p => p.Goal is "SellOutput" or "StageOutputAtExchange");
        Assert.DoesNotContain(Controller().AdvisoryOptions(o with
        {
            CapitalOffers = [..o.CapitalOffers.Select(a => a with { UnitPriceMinor = 1 })]
        }), p => p.Goal == "SellOutput");
    }

    [Fact]
    public void UsesAvailableVehicleWhenThePersonalCarrierCannotSupplyABatch()
    {
        var o = new SimulationEngine(Fixtures.Cycle()).ObserveController(new(1));
        var model = new VehicleModel("truck", "Truck", 20, 40, 1000, 10);
        var vehicle = new OwnedVehicle(500, new(1), model.Id, new(501));
        var source = new ControllerInventory(new(503), new(6, 0), 40, 20, 0, [new("wood", 20, 0)]);
        o = o with
        {
            Inventories = [..o.Inventories.Select(i => i.Id == o.Participant.InventoryId ? i with { Capacity = 1 } : i),
                source, new(vehicle.CargoInventory, o.Participant.Position, 40, 0, 0, [])],
            Fleet = new(new(0, 0), [model], [], [new(vehicle, model, o.Participant.Position, "Parked", new(0))], [], [], [], [])
        };
        var supply = Assert.Single(Controller().AdvisoryOptions(o).Where(p => p.Goal == "SupplyProduction"));
        Assert.Equal(ActionKind.BoardVehicle, supply.Actions[0].Kind);
        Assert.Contains(supply.Actions, a => a.Kind == ActionKind.Transfer && a.Source == source.Id && a.Destination == vehicle.CargoInventory);
        Assert.Contains(supply.Actions, a => a.Kind == ActionKind.Transfer && a.Source == vehicle.CargoInventory && a.Destination == o.Enterprises[0].InputId);
        Assert.Equal(ActionKind.LeaveVehicle, supply.Actions[^1].Kind);
    }

    [Fact]
    public void ProtectsTheCashReserveDuringASupplyShortage()
    {
        var o = new SimulationEngine(Fixtures.Cycle(cash: 100)).ObserveController(new(1));
        Assert.DoesNotContain(Controller().AdvisoryOptions(o), p => p.Goal is "SupplyProduction" or "BuyInputs");
    }

    [Fact]
    public void PolicySurvivesCheckpointReplayAndHybridComposition()
    {
        var scenario = Fixtures.Cycle();
        var session = Fixtures.Session(scenario);
        session.AttachControllers([Controller()]);
        session.AdvanceTo(80);
        var saved = CheckpointStore.Decode(CheckpointStore.Encode(session));
        saved.RestoreControllers(AlgorithmicController.Restore);
        var second = Fixtures.Session(scenario);
        second.AttachControllers([Controller()]);
        session.AdvanceTo(140);
        saved.AdvanceTo(140);
        second.AdvanceTo(140);
        Assert.Equal(session.Engine.ComputeStateHash(), saved.Engine.ComputeStateHash());
        Assert.Equal(session.ComputeControllerStateHash(), saved.ComputeControllerStateHash());
        Assert.Equal(session.CommandTape, second.CommandTape);
        Assert.Contains(session.CommandTape, c => c.Command.Action.Kind == ActionKind.Transfer);
        Assert.True(session.CommandTape.Length > 0);
        Assert.Equal(session.CommandTape.Length, session.CommandTape.Select(c => c.Command.CommandId).Distinct().Count());
        Assert.Equal(session.Engine.ComputeStateHash(),
            GameSession.Replay(session.Engine.Configuration(), session.CommandTape, 140).Engine.ComputeStateHash());

        using var runtime = new ModelRuntime(new TestModelAdapter((_, _) =>
            throw new InvalidOperationException("The dormant hybrid must not contact a model")), [1], enabled: false);
        var hybrid = Fixtures.Session(scenario);
        hybrid.AttachControllers([new HybridController(Controller(), runtime)]);
        hybrid.AdvanceTo(140);
        Assert.Equal(session.CommandTape, hybrid.CommandTape);
        Assert.Equal(session.Engine.ComputeStateHash(), hybrid.Engine.ComputeStateHash());
    }
}

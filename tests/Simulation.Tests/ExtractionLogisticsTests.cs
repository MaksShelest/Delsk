using System.IO.Compression;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

// Подготовленный стенд с дорогами и двумя покупками за собственные деньги.
// Все перемещения, наём, заполнение бункера и резервирование выполняет Core.
public sealed class ExtractionLogisticsTests
{
    private static EquipmentView Harvester(GameSession s) => Assert.Single(s.Engine.Observe(new(1)).OwnEquipment);
    private static EnterpriseView Enterprise(GameSession s) => Assert.Single(s.Engine.Observe(new(1)).OwnEnterprises);
    private static LogisticsView Truck(GameSession s) => Assert.Single(s.Engine.Observe(new(1)).OwnLogistics);

    internal static GameSession FullHopper(bool withTruck, bool withWarehouse = false)
    {
        var s = EquipmentClassesI6C22Tests.Session();
        if (withWarehouse)
        {
            var d = s.Engine.Configuration();
            var depots = FleetE1Tests.FreightDefinition();
            var layout = d.Layout!;
            var road = layout.RoadCenterCells.Union(depots.Layout!.RoadCenterCells).ToArray();
            s = new GameSession(new(d with
            {
                Buildings = [..depots.Buildings!.Where(b => b.Id != 10)], Plots = depots.Plots,
                Layout = layout with
                {
                    IndustrialLots = depots.Layout.IndustrialLots, RoadCenterCells = road,
                    RoadCorridorCells = road, InitialCityDirtCells = road
                }
            }));
        }
        var machine = EquipmentClassesI6C22Tests.Buy(s, "wood");
        var site = s.Engine.Configuration().ResourceNodes.Single(n => n.ItemId == "wood" && !n.Rules!.Public).Position;
        FleetE1Tests.Board(s, machine);
        Move(s, site);
        Step(s, new(ActionKind.PlaceEquipment, Equipment: new(machine.Id), ItemId: "wood"));
        Step(s, new(ActionKind.SetEquipmentMode, Equipment: new(machine.Id), Mode: EquipmentMode.Automatic));
        if (withTruck)
        {
            var truck = EquipmentClassesI6C22Tests.BuyModel(s, "sputnik20");
            FleetE1Tests.Board(s, truck);
            Move(s, Inventory(s, Enterprise(s).InputId).Position);
            Step(s, new(ActionKind.LeaveVehicle, VehicleId: truck.Id));
            Step(s, new(ActionKind.AssignVehicle, VehicleId: truck.Id, Enterprise: Enterprise(s).Id));
        }
        Move(s, new(5, 8));
        s.AdvanceTo(s.Engine.Tick + 120);
        Assert.Equal("NoOutputSpace", Harvester(s).ReasonCode);
        Assert.Equal(34, FleetE1Tests.Stock(s, machine.CargoInventory, "wood"));
        return s;
    }

    [Fact]
    public void MobileHopperAndPickupCannotMoveAtTheSameTime()
    {
        var s = FullHopper(true);
        var machine = Harvester(s);
        Move(s, machine.Position);
        Step(s, new(ActionKind.SetEquipmentMode, Equipment: machine.Id, Mode: EquipmentMode.Off));
        Step(s, new(ActionKind.PackEquipment, Equipment: machine.Id));
        var board = new GameAction(ActionKind.BoardVehicle, VehicleId: machine.Id.Value);
        Step(s, board);
        Step(s, new(ActionKind.SetTransportRoute, Logistics: Truck(s).Id, Source: machine.StorageId,
            Destination: Enterprise(s).InputId, ItemId: "wood", Enabled: true));
        s.AdvanceTo(s.Engine.Tick + 8);
        Assert.Null(Truck(s).Trip);
        Assert.Equal(0, Inventory(s, Enterprise(s).InputId).ReservedCapacity);

        // Двигаемся уже после постановки заявки. Забор возможен лишь с новой стоянки.
        Move(s, new(5, 8));
        Assert.Null(Truck(s).Trip);
        Step(s, new(ActionKind.LeaveVehicle, VehicleId: machine.Id.Value));
        for (int i = 0; i < 10 && Truck(s).Trip is null; i++) s.Step();
        var trip = Assert.IsType<LogisticsTripView>(Truck(s).Trip);
        Assert.Equal(new Cell(5, 8), trip.Freight!.ToSource[^1]);
        var command = s.Send(new(1), board);
        s.Step();
        Assert.Equal("VehicleBusy", s.Engine.Result(command)!.ReasonCode);
        Assert.Equal(trip.Id, Truck(s).Trip!.Id);
        MobileEquipmentI4Tests.Exact(s);
    }

    [Fact]
    public void ClassicTruckLoadsNextToTheMachineAndReleasesRoomForAnotherCycle()
    {
        var s = FullHopper(true);
        var machine = Harvester(s);
        var input = Enterprise(s).InputId;
        Step(s, new(ActionKind.SetTransportRoute, Logistics: Truck(s).Id, Source: machine.StorageId,
            Destination: input, ItemId: "wood", Enabled: true));
        s.AdvanceTo(s.Engine.Tick + 4);
        var trip = Assert.IsType<LogisticsTripView>(Truck(s).Trip);
        Assert.Equal(1, Math.Abs(trip.Path[^1].X - machine.Position.X) + Math.Abs(trip.Path[^1].Z - machine.Position.Z));
        Step(s, new(ActionKind.SetLogisticsEnabled, Logistics: Truck(s).Id, Direction: LogisticsDirection.Inbound, Enabled: false));
        var loaded = CheckpointStore.Decode(CheckpointStore.Encode(s));
        var deadline = s.Engine.Tick + 240;
        while (Truck(s).Trip is not null && s.Engine.Tick < deadline)
        {
            Assert.NotEqual(machine.Position, Inventory(s, Truck(s).CargoInventory).Position);
            Assert.Equal(34, FleetE1Tests.Stock(s, machine.StorageId, "wood") +
                FleetE1Tests.Stock(s, Truck(s).CargoInventory, "wood") + FleetE1Tests.Stock(s, input, "wood"));
            s.Step();
        }
        Assert.Null(Truck(s).Trip);
        Assert.Equal(1, Truck(s).CompletedTrips);
        Assert.Equal(trip.Quantity, FleetE1Tests.Stock(s, input, "wood"));
        Assert.Empty(Inventory(s, Truck(s).CargoInventory).Stock);
        Assert.Equal(0, Inventory(s, input).ReservedCapacity);
        Assert.Contains(s.Engine.Ledger(), p => p.Reason == "LogisticsWages");
        s.AdvanceTo(s.Engine.Tick + 20);
        Assert.True(Harvester(s).CompletedCycles > machine.CompletedCycles);
        loaded.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(), loaded.Engine.ComputeStateHash());
        MobileEquipmentI4Tests.Exact(s);
    }

    [Fact]
    public void OldPickupAtTheMachineCenterResumesWithTheSameTripAndHolds()
    {
        // Мир 0b6ff1b на t224 из предыдущего теста после подготовки рейса, до отключения линии.
        using var data = typeof(ExtractionLogisticsTests).Assembly.GetManifestResourceStream("Fixture.e5-2-freight.json.gz")!;
        using var reader = new StreamReader(new GZipStream(data, CompressionMode.Decompress));
        var engine = SimulationEngine.FromCheckpointJson(reader.ReadToEnd());
        LogisticsView Line() => Assert.Single(engine.Observe(new(1)).OwnLogistics);
        var old = Assert.IsType<LogisticsTripView>(Line().Trip);
        Assert.Equal("NoSafeVehiclePath", Line().ReasonCode);
        Assert.Equal(Assert.Single(engine.Inspect().Equipment).Position, old.Path[^1]);
        engine.Step();
        var resumed = Assert.IsType<LogisticsTripView>(Line().Trip);
        Assert.Equal(old.Id, resumed.Id);
        Assert.Equal(old.Quantity, resumed.Quantity);
        Assert.Equal(old.StockHold, resumed.StockHold);
        Assert.Equal(old.DestinationHold, resumed.DestinationHold);
        Assert.Equal(old.WageHold, resumed.WageHold);
        Assert.NotEqual(old.Path[^1], resumed.Path[^1]);
        var copy = SimulationEngine.FromCheckpointJson(engine.CreateCheckpointJson());
        var deadline = engine.Tick + 240;
        while (Line().CompletedTrips == 0 && engine.Tick < deadline)
        {
            engine.Step();
            copy.Step();
        }
        Assert.Equal(1, Line().CompletedTrips);
        Assert.Equal(old.Quantity, engine.EventsSince(0).Where(e =>
            e.EntityId == old.Id && e.Type == "LogisticsInputReceived").Sum(e => e.Quantity));
        Assert.Equal(engine.ComputeStateHash(), copy.ComputeStateHash());
    }

    [Fact]
    public void AssignedVehicleCanStartWhileOwnerContinuesAnotherJourney()
    {
        var s = FullHopper(true,withWarehouse:true);
        var machine = Harvester(s);
        var production = Enterprise(s);
        var warehouse = Warehouse(s);
        Step(s,new(ActionKind.QueueLogisticsJob,Logistics:Truck(s).Id,Destination:warehouse,Enabled:true));
        Step(s,new(ActionKind.SetLogisticsEnabled,Logistics:Truck(s).Id,Direction:LogisticsDirection.Output,Enabled:true));
        Step(s, new(ActionKind.SetProductionEnabled, Enterprise: production.Id, Enabled: true));
        Step(s, new(ActionKind.MoveTo, Target: new(59, 15)));
        var controller = NpcEconomyG1Tests.Controller(1);
        var o = s.Engine.ObserveController(controller.Actor, true);
        Assert.True(o.Participant.Busy);
        var action = Assert.Single(controller.Decide(o, []).Actions);
        Assert.Equal(ActionKind.SetTransportRoute, action.Kind);
        Assert.Equal(machine.StorageId, action.Source);
        Assert.Equal(production.InputId, action.Destination);
        Step(s, action);
        s.AdvanceTo(s.Engine.Tick + 4);
        Assert.True(s.Engine.Observe(controller.Actor).Participant.Busy);
        Assert.NotNull(Truck(s).Trip);
        s.AdvanceTo(s.Engine.Tick + 300);
        Assert.True(Truck(s).CompletedTrips > 1);
        Assert.Contains(Truck(s).Queue,j => j.Enabled && j.Source == machine.StorageId && j.LastServed > 0);
        Assert.Contains(Truck(s).Queue,j => j.Enabled && j.OwnDestination == warehouse && j.LastServed > 0);
        Assert.True(FleetE1Tests.Stock(s,warehouse,"plank") > 0);
        Assert.True(Harvester(s).CompletedCycles > machine.CompletedCycles);
        Assert.True(Enterprise(s).CompletedBatches > production.CompletedBatches);
        MobileEquipmentI4Tests.Exact(s);
    }

    [Fact]
    public void OwnerCanTakeUnreservedWoodWhileTheTruckServesAnotherRoute()
    {
        var s = FullHopper(true,withWarehouse:true);
        var machine = Harvester(s);
        var warehouse = Warehouse(s);
        Step(s,new(ActionKind.SetTransportRoute,Logistics:Truck(s).Id,Source:machine.StorageId,
            Destination:warehouse,ItemId:"wood",Enabled:true));
        Step(s,new(ActionKind.SetProductionEnabled,Enterprise:Enterprise(s).Id,Enabled:true));
        for (int i=0; i<10 && Truck(s).Trip is null; ++i) s.Step();
        var trip = Assert.IsType<LogisticsTripView>(Truck(s).Trip);
        Assert.Equal(warehouse,trip.Freight!.Destination);
        var stock = Assert.Single(Inventory(s,machine.StorageId).Stock);
        Assert.Equal(trip.Quantity,stock.Reserved);
        long first = s.Engine.Tick;
        var controller = NpcEconomyG1Tests.Controller(1);
        var bag = Carrier(s);
        GameAction[] Actions() => s.CommandTape.Where(c => c.Command.IssuedAtTick >= first)
            .Select(c => c.Command.Action).ToArray();
        bool TookWood(GameAction a) => a.Kind == ActionKind.Transfer && a.Source == machine.StorageId && a.Destination == bag;
        NpcEconomyG1Tests.Drive(s,controller,() => Actions().Any(TookWood),100);
        Assert.DoesNotContain(Actions(),a => a.Kind == ActionKind.SetTransportRoute);
        var transfer = Assert.Single(Actions(),TookWood);
        Assert.InRange(transfer.Quantity,1,stock.Quantity-stock.Reserved);
        s.AdvanceTo(s.Engine.Tick+120);
        Assert.True(Truck(s).CompletedTrips > 0);
        Assert.True(FleetE1Tests.Stock(s,bag,"wood") > 0);
        Assert.True(FleetE1Tests.Stock(s,warehouse,"wood") >= trip.Quantity);
        MobileEquipmentI4Tests.Exact(s);
    }

    [Fact]
    public void HalfFullBagCannotRestockTheWorkshopFromItsOwnInput()
    {
        // Как у NPC 4 в (11,4) на t7402. При 9 зерна есть место ещё для
        // 5 древесины. На входе 6, так что старый план снимал 5 и возвращал их же.
        var d = EquipmentClassesI6C22Tests.Session().Engine.Configuration();
        var s = new GameSession(new(d with
        {
            Participants = [..d.Participants.Select(a => a.Id == 1 ? a with { InventoryCapacity = 20 } : a)]
        }));
        void Gather(string item, long quantity)
        {
            Move(s,d.ResourceNodes.Single(n => n.ItemId == item && n.Rules!.Public).Position);
            Step(s,new(ActionKind.Harvest,ItemId:item,Quantity:quantity));
            Idle(s);
        }
        var input = Enterprise(s).InputId;
        Gather("wood",6);
        Put(s,input,"wood",6);
        Gather("grain",9);
        Move(s,Inventory(s,input).Position);
        Assert.Equal(6,FleetE1Tests.Stock(s,input,"wood"));
        Assert.Equal(9,FleetE1Tests.Stock(s,Carrier(s),"grain"));
        var npc = NpcEconomyG1Tests.Controller(1);
        var plan = Assert.Single(npc.AdvisoryOptions(s.Engine.ObserveController(npc.Actor,true)),
            p => p.Goal == "SupplyProduction");
        Assert.DoesNotContain(plan.Actions,a => a.Kind == ActionKind.Transfer && a.Source == input);
        Assert.Contains(plan.Actions,a => a.Kind == ActionKind.Harvest && a.ItemId == "wood" && a.Quantity == 5);
        Assert.Contains(plan.Actions,a => a.Kind == ActionKind.Transfer && a.Destination == input && a.Quantity == 5);
    }

    [Fact]
    public void SalePlanUsesTheHopperBeforeNearbyProductionInputs()
    {
        var s = FullHopper(false);
        var machine = Harvester(s);
        var input = Enterprise(s).InputId;
        Move(s,machine.Position);
        Step(s,new(ActionKind.Transfer,Source:machine.StorageId,Destination:Carrier(s),ItemId:"wood",Quantity:20));
        Idle(s);
        Put(s,input,"wood",20);
        s.AdvanceTo(s.Engine.Tick+50);
        Assert.Equal(20,FleetE1Tests.Stock(s,input,"wood"));
        Assert.Equal("NoOutputSpace",Harvester(s).ReasonCode);

        // Контролируем только публичное предложение для расчёта плана. Мир не меняется.
        var npc = NpcEconomyG1Tests.Controller(1);
        var observation = s.Engine.ObserveController(npc.Actor,true);
        var preview = observation with
        {
            CapitalOffers = [new(1,"wood",2,1000,new(16,5),null,0)]
        };
        var sale = Assert.Single(npc.AdvisoryOptions(preview),p => p.Goal == "HarvestForSale");
        var pickup = Assert.Single(sale.Actions,a => a.Kind == ActionKind.Transfer);
        Assert.Equal(machine.StorageId,pickup.Source);
        Assert.Equal(2,pickup.Quantity);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(AlgorithmicController.ContinuousProductionPolicy)]
    public void OwnerWithoutTruckBringsFreeStockFromTheFullHopper(string? policy)
    {
        var s = FullHopper(false);
        var machine = Harvester(s);
        var production = Enterprise(s);
        Step(s, new(ActionKind.SetProductionEnabled, Enterprise: production.Id, Enabled: true));
        var settings = new ControllerSettings(1, "wood", Difficulty:NpcDifficulty.Medium, CoherentEconomy:true,
            ProductionPolicy:policy, ExpansionWeight:0, TradeEnabled:false, LogisticsEnabled:false);
        var controller = new AlgorithmicController(settings, 42, [1, 2]);
        var first = s.Engine.Tick;
        NpcEconomyG1Tests.Drive(s, controller, () => Enterprise(s).CompletedBatches > 0, 300);
        var actions = s.CommandTape.Where(c => c.Command.IssuedAtTick >= first).Select(c => c.Command.Action).ToArray();
        Assert.DoesNotContain(actions, a => a.Kind == ActionKind.Harvest);
        Assert.Contains(actions, a => a.Kind == ActionKind.Transfer && a.Source == machine.StorageId && a.Destination == Carrier(s));
        Assert.Contains(actions, a => a.Kind == ActionKind.Transfer && a.Source == Carrier(s) && a.Destination == production.InputId);
        Assert.True(Harvester(s).CompletedCycles > machine.CompletedCycles);
        MobileEquipmentI4Tests.Exact(s);
    }
}

using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class ProductionFlowTests
{
    [Theory]
    [InlineData(100, 12, 500)]
    [InlineData(125, 15, 400)]
    [InlineData(150, 18, 333)]
    public void AllVersionsScaleOnceAndPreserveBatchEnergy(int percent, long ticks, long rate)
    {
        var control = VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var previous = RealEconomyV14.Create(control).World;
        var profile = RealEconomyV15.Create(control, percent);
        var world = VNextLabEconomyProfile.ResolveCustom(profile).World;
        Assert.Null(previous.Rules.Workshops!.CyclePercent);
        Assert.Equal(12, previous.Recipes.Single(r => r.Id == "saw_planks").FullStaffTicks);
        Assert.Equal(ticks, world.Recipes.Single(r => r.Id == "saw_planks").FullStaffTicks);
        Assert.Equal(rate, world.Rules.Workshops!.Rate100(5));
        Assert.Equal(5, world.Logistics.WageMinor);
        foreach (var old in previous.Recipes)
        {
            var next = world.Recipes.Single(r => r.Id == old.Id);
            Assert.Equal((old.FullStaffTicks * percent + 50) / 100, next.FullStaffTicks);
            Assert.Equal(old.OutputQuantity, next.OutputQuantity);
            Assert.Equal(old.Ingredients.ToArray(), next.Ingredients.ToArray());
            Assert.Equal(old.EnergyPerBatchMinor, next.EnergyPerBatchMinor);
        }
    }

    [Fact]
    public void PayrollFollowsPeopleTicksAcrossIdleTimeAndRateChanges()
    {
        var rules = new WorkshopRules { CyclePercent = 150 };
        long paid = 0;
        int remainder = 0;
        foreach (var crew in new[] { 9, 0, 5, 6 }.Concat(Enumerable.Repeat(8, 10)))
        {
            var tick = rules.Accrue(5, crew, remainder);
            if (crew != 0) Assert.True(tick.Paid > 0);
            paid += tick.Paid;
            remainder = tick.Remainder;
        }
        Assert.Equal(333, paid);
        Assert.Equal(0, remainder);
        Assert.Equal((3L, 33), rules.Accrue(5, 1, 0));
        Assert.Equal((5L, 0), rules.Accrue(7, 1, 33));
    }

    [Fact]
    public void OneTruckAlternatesTwoImportsAndCanBeReplacedWhenIdle()
    {
        var profile = EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile());
        var d = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3), profile,
            new(3, Seed:42, StartingIndustry:"food"), vnextBalance:MapDesignTests.Balance()).Scenario;
        var lot = d.Layout!.IndustrialLots[8];
        var home = IndustrialParcels.TryFrame(lot)!.Value.Anchor;
        var s = new GameSession(new(d with
        {
            Elections = d.Elections! with { PauseForBallots = false },
            Participants = [..d.Participants.Select((p,n) => p with { CashMinor = 500000, Position = new(100+n,6) })],
            Plots = [..d.Plots!.Select(p => lot.Cells.Contains(p.Position) ? p with { OwnerId = 1 } : p)],
            Buildings = [..d.Buildings!, new(8, 1, home, "machinery", Enabled:true)]
        }));
        void Assign(OwnedVehicle vehicle)
        {
            FleetE1Tests.Board(s, vehicle);
            Move(s, home);
            Step(s, new(ActionKind.LeaveVehicle));
            Step(s, new(ActionKind.AssignVehicle, Enterprise:new(8), VehicleId:vehicle.Id));
        }
        var first = FleetE1Tests.Buy(s, "sputnik20");
        Assign(first);
        Move(s, d.CapitalDemand!.Terminal);
        Step(s, new(ActionKind.BuyImport, ItemId:"steel", Quantity:4));
        Step(s, new(ActionKind.BuyImport, ItemId:"wire", Quantity:2));
        var source = s.Engine.ProductionContentOf(new(1))!.Pickup!.Value;
        var plant = Assert.Single(s.Engine.Observe(new(1)).OwnEnterprises);
        var system = Assert.Single(s.Engine.Observe(new(1)).OwnLogistics).Id;
        Move(s, new(100,6));
        var flows = new Dictionary<long, ProductionFlow>();
        s.Engine.ObserveProduction(flows);
        foreach (var item in new[] { "steel", "wire" })
            Step(s, new(ActionKind.SetTransportRoute, ItemId:item, Enabled:true,
                Logistics:system, Source:source, Destination:plant.InputId));
        Assert.Equal(2, s.Engine.Observe(new(1)).OwnLogistics.Single().Queue.Count(j=>j.Enabled));
        for (int i=0; i<300 && flows[8].Batches==0; i++) s.Step();
        Assert.Equal(1, flows[8].Batches);
        foreach (var (item, quantity) in new[] { ("steel",4), ("wire",2) })
        {
            var flow = flows[8].Inputs[item];
            Assert.Equal(1, flow.Trips);
            Assert.Equal(quantity, flow.Delivered);
            Assert.Equal(quantity, flow.Consumed);
            Assert.Equal(0, Fixtures.Count(s, source, item));
        }
        Step(s, new(ActionKind.SetLogisticsEnabled, Logistics:system, Direction:LogisticsDirection.Inbound, Enabled:false));
        Step(s, new(ActionKind.SetLogisticsEnabled, Logistics:system, Direction:LogisticsDirection.Output, Enabled:false));
        // Освобождаем въезд физически, иначе второй автомобиль остановится рядом.
        FleetE1Tests.Board(s, first);
        Move(s, new(110,22));
        Step(s, new(ActionKind.LeaveVehicle));
        var next = FleetE1Tests.Buy(s, "muravey70");
        Assign(next);
        Assert.Equal(next.Id, Assert.Single(s.Engine.Observe(new(1)).OwnLogistics).VehicleId);
        s.Engine.ValidateInvariants();
    }

    // Подготовленное предприятие. Машины, право на ресурс, экипажи и поездки настоящие.
    [Theory]
    [InlineData("woodworking", "wood", 8, 12)]
    [InlineData("dairy", "milk", 36, 24)]
    [InlineData("food", "grain", 19, 22)]
    [InlineData("materials", "stone", 17, 15)]
    public void AutomaticRoundTrips(string industry, string item, int x, int z)
    {
        var profile = EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile());
        var d = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3), profile,
            new(3, Seed:42, StartingIndustry:industry), vnextBalance:MapDesignTests.Balance()).Scenario;
        var lot = d.Layout!.IndustrialLots[8];
        var home = IndustrialParcels.TryFrame(lot)!.Value.Anchor;
        var world = d with
        {
            Economy = d.Economy! with { Fleet = d.Economy!.Fleet! with { SupplyTicks = 240 } },
            Elections = d.Elections! with { PauseForBallots = false },
            Participants = [..d.Participants.Select((p,n) => p with { CashMinor = 500000, Position = n == 0 ? new(x,z) : new(100+n,6) })],
            Plots = [..d.Plots!.Select(p => lot.Cells.Contains(p.Position) ? p with { OwnerId = 1 } : p)],
            Buildings = [..d.Buildings!, new(8, 1, home, industry, Enabled:true)]
        };
        var s = new GameSession(new(world));
        var site = new Cell(x,z);
        Step(s, new(ActionKind.BuyResource, Target:site, ItemId:item));
        OwnedVehicle machine;
        if (item is "milk" or "stone")
        {
            var clearing = FleetE1Tests.Buy(s, "extractor_field_1", 2);
            Move(s, s.Engine.FleetOf(new(2))!.Vehicles.Single(v => v.Vehicle.Id == clearing.Id).Position, 2);
            Step(s, new(ActionKind.BoardVehicle, VehicleId:clearing.Id), 2);
            Move(s, new(110, 22), 2);
            Step(s, new(ActionKind.LeaveVehicle), 2);
            Move(s, s.Engine.FleetOf(new(1))!.Dealer);
            string model = item == "milk" ? "extractor_dairy_1" : "extractor_mine_1";
            Step(s, new(ActionKind.BuyVehicle, EquipmentTypeId:model));
            s.AdvanceTo(s.Engine.InspectFleet()!.NextSupplyTick);
            machine = s.Engine.InspectFleet()!.Vehicles.Single(v => v.ModelId == model);
        }
        else machine = EquipmentClassesI6C22Tests.Buy(s, item);
        FleetE1Tests.Board(s, machine);
        string move = s.Send(new(1),new(ActionKind.MoveTo,Target:site));
        s.Step();
        Assert.Equal("Accepted",s.Engine.Result(move)!.ReasonCode);
        Idle(s);
        Step(s, new(ActionKind.PlaceEquipment, Equipment:new(machine.Id), ItemId:item));
        Step(s, new(ActionKind.SetEquipmentMode, Equipment:new(machine.Id), Mode:EquipmentMode.Automatic));
        var truck = FleetE1Tests.Buy(s, "sputnik20");
        FleetE1Tests.Board(s, truck);
        Move(s, home);
        Step(s, new(ActionKind.LeaveVehicle));
        var assign = new GameAction(ActionKind.AssignVehicle, Enterprise:new(8), VehicleId:truck.Id);
        Step(s, assign);
        Step(s, assign, accepted:false);
        if (item == "grain")
        {
            Step(s, new(ActionKind.SetProductionEnabled, Enterprise:new(8), Enabled:false));
            Step(s, new(ActionKind.SetRecipe, Enterprise:new(8), RecipeId:"mill_flour"));
            Step(s, new(ActionKind.SetProductionEnabled, Enterprise:new(8), Enabled:true));
        }
        var own = s.Engine.Observe(new(1));
        var mill = Assert.Single(own.OwnEnterprises);
        var bin = Assert.Single(own.OwnEquipment);
        Assert.True(bin.CompletedCycles > 0);
        Move(s, own.OwnBuildings.First(b => b.Kind == BuildingKind.Shop).Position);
        var route = new GameAction(ActionKind.SetTransportRoute, ItemId:item, Enabled:true,
            Logistics:Assert.Single(own.OwnLogistics).Id, Source:bin.StorageId, Destination:mill.InputId);
        Step(s, route with { StockTarget = new(20,20) }, accepted:false);
        if (item == "wood") route = route with { StockTarget = new(100,40) };
        var flows = new Dictionary<long, ProductionFlow>();
        s.Engine.ObserveProduction(flows);
        long start = s.Engine.Tick;
        Step(s, route);
        var completions = new List<long>();
        while (s.Engine.Tick < start + 390 && completions.Count < 3)
        {
            s.Step();
            if (flows[8].Inputs[item].Trips > completions.Count) completions.Add(s.Engine.Tick - start);
        }
        var plant = flows[8];
        var input = plant.Inputs[item];
        var status = s.Engine.Observe(new(1)).OwnLogistics.Single();
        Assert.True(input.Trips >= 2, $"{item}: {input.Trips}, {status.ReasonCode} {status.Trip?.State} {status.Trip?.Position}");
        Assert.True(plant.Output > 0);
        Assert.True(input.Extracted > 0);
        Assert.Equal(input.Received, input.Consumed + Fixtures.Count(s, mill.InputId, item));
        Assert.True(input.DeliveredVolume <= input.TruckCapacity);
        Assert.True(plant.LaborMinor > 0);
        Assert.Equal(plant.Batches, plant.CostedBatches);
        Assert.Equal(plant.LaborMinor, plant.CompletedLaborMinor + plant.OpenLabor.Values.Sum());
        Assert.Equal(plant.LineTicks, plant.Advanced + plant.Stops.Values.Sum());
        if (item == "wood")
        {
            Assert.Equal("Transport", plant.Constraint);
            Assert.True(input.FullTicks > 0);
            Assert.True(input.WorkingTicks > 0 && input.TruckCapacity > input.DeliveredVolume);
        }
        Assert.Equal(s.Engine.ComputeStateHash(), CheckpointStore.Decode(CheckpointStore.Encode(s)).Engine.ComputeStateHash());
        if (Environment.GetEnvironmentVariable("DELSK_FLOW_OUTPUT") is { } folder)
        {
            File.WriteAllText(Path.Combine(folder,item+".json"), JsonSerializer.Serialize(new { site, home, completions, plant }, SimulationJson.Options));
            if (item == "wood") File.WriteAllText(Path.Combine(folder,"plant.save"), CheckpointStore.Encode(s));
        }
        if (item != "wood") return;

        // После трёх рейсов меняем назначение той же машины. При выключении
        // начатый рейс завершается, а следующий груз не резервируется.
        Step(s, route with { Enabled=false, StockTarget=null });
        var shop = own.OwnBuildings.First(b => b.Kind == BuildingKind.Shop);
        Move(s, site);
        var outbound = route with { ItemId="plank", Source=mill.OutputId, Destination=shop.InputId, StockTarget=null };
        long since = s.Engine.Tick;
        Step(s, outbound);
        for (int i=0; i<100 && s.Engine.Observe(new(1)).OwnLogistics.Single().Trip is null; i++) s.Step();
        var trip = Assert.IsType<LogisticsTripView>(s.Engine.Observe(new(1)).OwnLogistics.Single().Trip);
        Step(s, outbound with { Enabled=false });
        s.AdvanceTo(s.Engine.Tick+150);
        Assert.Equal(trip.Quantity, Fixtures.Count(s, shop.InputId, "plank"));
        var events = s.Engine.EventsSince(0).Where(x=>x.Tick>since).ToArray();
        var prepared = Assert.Single(events,x=>x.Type=="LogisticsTripPrepared");
        var completed = Assert.Single(events,x=>x.Type=="LogisticsTripCompleted");
        Assert.Equal(prepared.EntityId, completed.EntityId);
        if (Environment.GetEnvironmentVariable("DELSK_FLOW_OUTPUT") is { } path)
            File.WriteAllText(Path.Combine(path,"shop.json"),JsonSerializer.Serialize(new
                { home, shop.Position, trip.Quantity, ticks=completed.Tick-prepared.Tick },SimulationJson.Options));
        s.Engine.ValidateInvariants();
    }
}

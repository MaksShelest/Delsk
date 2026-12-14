using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

// Контролируемые запасы, капитал, геометрия и ускоренный доступ к уровням.
// Проверяем команды Core и сметы, не вероятность развития в обычной игре.
public class RealEconomyOperationsTests
{
    private static EconomyProfile Profile() =>
        RealEconomyV1.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));

    // В старых стендах оставляем их планировку, технологии и тестовые рецепты.
    private static ScenarioDefinition WithCosts(ScenarioDefinition fixture, WorldEconomy world)
    {
        BuildingLevelDefinition Cost(string id, BuildingLevelDefinition level)
        {
            var target = world.BuildingTypes.Single(b=>b.Id==id).Levels.Single(l=>l.Level==level.Level);
            return level with { PriceMinor=target.PriceMinor, Materials=target.Materials,
                InputCapacity=target.InputCapacity, OutputCapacity=target.OutputCapacity };
        }
        return fixture with
        {
            Items = fixture.Items.Select(i=>world.Items.SingleOrDefault(x=>x.Id==i.Id)??i).ToArray(),
            Economy = fixture.Economy! with { Storage=world.Rules.Storage },
            BuildingTypes = fixture.BuildingTypes!.Select(t=>t with
            {
                Levels=t.Levels.Select(l=>Cost(t.Id,l)).ToArray()
            }).ToArray()
        };
    }

    [Fact]
    public void GroundWarehouseAndUpgradesUseRealPricesAndVolumes()
    {
        var world = Profile().World;
        var s = new GameSession(new(WithCosts(StorageC1Tests.Definition(),world)));
        var pile = new InventoryId(s.Engine.StorageOf(new(1)).Ground.Single().InventoryId);
        Assert.Equal(100,StorageC1Tests.Inventory(s,pile).Capacity);
        foreach (var level in world.BuildingTypes.Single(b=>b.Id=="warehouse").Levels)
        {
            ExpansionD2Tests.Materials(s,level.Materials,pile);
            long cash = s.Engine.Observe(new(1)).Account.BalanceMinor;
            var order = level.Level==1 ? new GameAction(ActionKind.Build,Target:new(0,0),BuildingTypeId:"warehouse")
                : new GameAction(ActionKind.UpgradeBuilding,Building:s.Engine.Observe(new(1)).OwnBuildings
                    .Single(b=>b.Kind==BuildingKind.Warehouse).Id);
            StorageC1Tests.Step(s,order);
            s.AdvanceTo(s.Engine.StorageOf(new(1)).Construction.Single().CompletesTick);
            Assert.Equal(cash-level.PriceMinor,s.Engine.Observe(new(1)).Account.BalanceMinor);
            Assert.Equal(pile,StorageC1Tests.Warehouse(s));
            Assert.Equal(level.InputCapacity,StorageC1Tests.Inventory(s,pile).Capacity);
            Assert.Equal(0,StorageC1Tests.Inventory(s,pile).OccupiedVolume);
        }
    }

    [Fact]
    public void PaidExpansionsUseActualMaterialsAndReserveSpaceThroughLevelFive()
    {
        var world = Profile().World;
        var scenario = WithCosts(ExpansionD2Tests.Definition(),world);
        var levels = world.BuildingTypes.Single(b=>b.Id=="woodworking").Levels;
        var s = ExpansionD2Tests.Initial(definition:scenario);
        ExpansionD2Tests.Unlock(s);
        foreach (var level in levels.Skip(1))
        {
            var b = ExpansionD2Tests.Factory(s);
            ExpansionD2Tests.ReadyExpansion(s);
            var quote = s.Engine.QuoteExpansion(new(1),b.Id)!;
            Assert.Empty(quote.Blockers);
            Assert.Equal(level.PriceMinor,quote.PriceMinor);
            var money = s.Engine.Observe(new(1)).Account.BalanceMinor;
            ExpansionD2Tests.Step(s,new(ActionKind.UpgradeBuilding,Building:b.Id,Quantity:level.Level));
            Assert.Equal(money-level.PriceMinor,s.Engine.Observe(new(1)).Account.BalanceMinor);
            s.AdvanceTo(s.Engine.StorageOf(new(1)).Construction.Single().CompletesTick);
            Assert.Equal(level.Level,ExpansionD2Tests.Factory(s).Level);
            Assert.Equal(level.InputCapacity,StorageC1Tests.Inventory(s,b.InputId).Capacity);
            Assert.Equal(level.OutputCapacity,StorageC1Tests.Inventory(s,b.OutputId!.Value).Capacity);
        }
        s.Engine.ValidateInvariants();
    }

    [Fact]
    public void CombineHarvesterPaysForUpgradeAndUsesNewBatchSizes()
    {
        var w = Profile().World;
        var d = WithCosts(MobileEquipmentI4Tests.Prepared(),w);
        var rules = EquipmentClassesI6C22Tests.Profile().World.Rules;
        var scenario = d with { Economy=rules with { Storage=w.Rules.Storage, Fleet=w.Rules.Fleet, Movement=w.Rules.Movement,
            Roads=w.Rules.Roads }, EquipmentTypes=w.EquipmentTypes, Items=w.Items };
        var s = new GameSession(new(scenario));
        var site = scenario.ResourceNodes.First(n=>n.ItemId=="grain" && !n.Rules!.Public);
        var v = EquipmentClassesI6C22Tests.Buy(s,"grain");
        FleetE1Tests.Board(s,v);
        FleetE1Tests.Move(s,site.Position);
        FleetE1Tests.Step(s,new(ActionKind.PlaceEquipment,Equipment:new(v.Id),ItemId:"grain"));
        foreach (var (amount,space) in new[]{(2,180),(6,500)})
        {
            Assert.Equal(space,StorageC1Tests.Inventory(s,v.CargoInventory).Capacity);
            var before=FleetE1Tests.Stock(s,v.CargoInventory,"grain");
            FleetE1Tests.Step(s,new(ActionKind.StartHarvesting,Equipment:new(v.Id),ItemId:"grain",Quantity:amount));
            s.AdvanceTo(s.Engine.Tick+12);
            FleetE1Tests.Step(s,new(ActionKind.SetEquipmentMode,Equipment:new(v.Id),Mode:EquipmentMode.Off));
            Assert.Equal(before+6*amount,FleetE1Tests.Stock(s,v.CargoInventory,"grain"));
            if (space==180) FleetE1Tests.Step(s,new(ActionKind.UpgradeEquipment,Equipment:new(v.Id)));
        }
        s.Engine.ValidateInvariants();
    }

    [Theory]
    [InlineData("sputnik20",60)]
    [InlineData("muravey70",180)]
    [InlineData("eger70",240)]
    [InlineData("vector200",500)]
    public void LoadedRoadRunsMatchTravelAndHandlingForecasts(string model, int volume)
    {
        var world = Profile().World;
        var d = WithCosts(I1Fixture.Definition(),world);
        var rules = world.Rules;
        var fleet = rules.Fleet! with { EquipmentDealerVersion=0,
            Models=[..rules.Fleet!.Models.Where(m=>m.EquipmentTypeId is null)] };
        var s = new GameSession(new(d with
        {
            HarvestTicksPerUnit=world.HarvestTicksPerUnit,
            Economy = d.Economy! with { Movement=rules.Movement, Fleet=fleet, Roads=rules.Roads }
        }));
        var v = FleetE1Tests.Buy(s,model);
        Assert.Equal(volume,StorageC1Tests.Inventory(s,v.CargoInventory).Capacity);
        FleetE1Tests.Move(s,d.ResourceNodes.Single(r=>r.ItemId=="stone").Position);
        FleetE1Tests.Step(s,new(ActionKind.Harvest,ItemId:"stone",Quantity:volume/5));
        long harvest = s.Engine.Tick;
        StorageC1Tests.Idle(s);
        Assert.Equal(2*volume/5,s.Engine.Tick-harvest);
        FleetE1Tests.Board(s,v);
        FleetE1Tests.Step(s,new(ActionKind.Transfer,Source:StorageC1Tests.Carrier(s),Destination:v.CargoInventory,
            ItemId:"stone",Quantity:volume/5));
        long start = s.Engine.Tick;
        StorageC1Tests.Idle(s);
        Assert.Equal((volume+24)/25,s.Engine.Tick-start);
        FleetE1Tests.Move(s,new(6,1));
        foreach (int distance in new[]{8,28,65})
        {
            var view = s.Engine.ObserveController(new(1),true);
            var from = view.Participant.Position;
            var target = new Cell(from.X+distance,from.Z);
            var before = BillingE3Tests.TotalUnits(s);
            var elapsed = H2MovementTests.MoveTime(s,target);
            Assert.Equal(MovementTiming.PersonalTicks(view,from,target),elapsed);
            Assert.Equal((distance*40+89)/90,elapsed);
            Assert.Equal(distance*(model=="vector200"?2:1)*SimulationEngine.RoadAccrualScale,
                BillingE3Tests.TotalUnits(s)-before);
        }
        Assert.Equal(volume/5,FleetE1Tests.Stock(s,v.CargoInventory,"stone"));
    }
}

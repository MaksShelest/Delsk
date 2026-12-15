using System.Text;
using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class SustainableEconomyTests
{
    private static EconomyProfile Control() => VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
    private static EconomyProfile Profile() => EconomyProfile.Read(
        Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(RealEconomyV11.Create(Control()))));

    internal static ScenarioDefinition World(string industry = "woodworking")
    {
        var profile = Profile();
        var map = MapDesignReader.Read(Encoding.UTF8.GetBytes(OrdinaryNewGameTests.Text("compact_valley_i6c8c.json")),profile);
        return OrdinaryNewGame.Resolve(map,profile,new(3,Seed:42,StartingIndustry:industry),vnextBalance:MapDesignTests.Balance()).Scenario;
    }
    private static long Cash(GameSession s) => s.Engine.Observe(new(1)).Account.BalanceMinor;
    private static GameSession Restore(GameSession s)
    {
        var saved = CheckpointStore.Decode(CheckpointStore.Encode(s));
        Assert.Equal(s.Engine.ComputeStateHash(),saved.Engine.ComputeStateHash());
        return saved;
    }

    [Fact]
    public void CartIsPersonalAndLoadedCheckpointContinuesTheSameJourney()
    {
        var world = World();
        var s = new GameSession(new(world));
        var dealer = s.Engine.FleetOf(new(1))!.Dealer;
        Move(s,dealer);
        Step(s,new(ActionKind.BuyHandcart));
        Step(s,new(ActionKind.BuyHandcart),accepted:false);
        Assert.Equal(27000,Cash(s));
        Assert.Equal(3000,s.Engine.CapitalOf(new(1)).EquipmentMinor);
        Assert.Null(s.Engine.HandcartOf(new(2)));
        Assert.Equal(20,Inventory(s,Carrier(s,2)).Capacity);
        Assert.Equal(50,Inventory(s,Carrier(s)).Capacity);
        Step(s,new(ActionKind.ParkHandcart));
        Assert.Equal(20,Inventory(s,Carrier(s)).Capacity);
        var site = s.Engine.ResourceSites().First(r => r.ItemId == "wood" && r.Public && r.Position != dealer);
        Move(s,site.Position);
        Step(s,new(ActionKind.AttachHandcart),accepted:false);
        Assert.Equal(dealer,s.Engine.HandcartOf(new(1))!.Position);
        Move(s,dealer);
        Step(s,new(ActionKind.AttachHandcart));
        Move(s,site.Position);
        Step(s,new(ActionKind.Harvest,ItemId:"wood",Quantity:17),accepted:false);
        Step(s,new(ActionKind.Harvest,ItemId:"wood",Quantity:16));
        Idle(s);
        Step(s,new(ActionKind.ParkHandcart),accepted:false);
        Assert.Equal(48,Inventory(s,Carrier(s)).OccupiedVolume);
        Step(s,new(ActionKind.MoveTo,Target:dealer));
        var copy = Restore(s);
        Idle(s);
        Idle(copy);
        Assert.Equal(16,Assert.Single(Inventory(copy,Carrier(copy)).Stock).Quantity);
        Assert.Equal(dealer,copy.Engine.HandcartOf(new(1))!.Position);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(world,s.CommandTape,s.Engine.Tick).Engine.ComputeStateHash());
        Assert.DoesNotContain(s.Engine.EventsSince(0),e => e.Type == "BillingDistance");
        Assert.Empty(s.Engine.FleetOf(new(1))!.Vehicles);
    }

    [Fact]
    public void RoadAndOffroadTimingAreIdenticalOnFootAndWithCart()
    {
        var world = World();
        var a = new GameSession(new(world));
        var b = new GameSession(new(world));
        var dealer = a.Engine.FleetOf(new(1))!.Dealer;
        Move(a,dealer);
        Move(b,dealer);
        Step(a,new(ActionKind.BuyHandcart));
        b.Step();
        foreach (var target in new[]{world.Layout!.RoadCenterCells.First(),world.ResourceNodes.First().Position,dealer})
        {
            Move(a,target);
            Move(b,target);
            Assert.Equal(a.Engine.Tick,b.Engine.Tick);
            Assert.Equal(3000,Cash(b)-Cash(a));
        }
    }

    [Theory]
    [InlineData("woodworking","wood",48)]
    [InlineData("dairy","milk",18)]
    [InlineData("materials","stone",36)]
    [InlineData("food","grain",48)]
    public void OnePaidShipmentAtCommissionAndThreeUnattendedBatches(string industry,string item,int delivered)
    {
        var world = World(industry);
        var s = new GameSession(new(world));
        s.AttachControllers(world.Participants.Select(p => (IController)new SelfBallotController(new(p.Id))).ToArray());
        var recipe = world.Recipes.Single(r => r.Id == StartingSpecializations.Direction(industry)!.RecipeId);
        var level = world.BuildingTypes!.Single(b => b.Id == industry).Levels.Single(l => l.Level == 1);
        var offered = PlayerDesk.Read(s.Engine,new(1));
        Assert.Contains("партий — 3", FriendlyGuidance.Read(offered,world,"ru").DetailRu);
        Assert.Contains("3 batches", FriendlyGuidance.Read(offered,world,"en").DetailEn);
        Step(s,new(ActionKind.AcceptProvincialSupport));
        Step(s,new(ActionKind.AcceptProvincialSupport),accepted:false);
        Move(s,s.Engine.FleetOf(new(1))!.Dealer);
        Step(s,new(ActionKind.BuyHandcart));
        var anchor = IndustrialParcels.TryFrame(world.Layout!.IndustrialLots.First())!.Value.Anchor;
        long plot = world.Plots!.Single(p => p.Position == anchor).Id;
        Move(s,anchor);
        Step(s,new(ActionKind.BuyPlot,Plot:new(plot)));
        var collecting = PlayerDesk.Read(s.Engine,new(1));
        Assert.Contains("готовый цех", FriendlyGuidance.Read(collecting,world,"ru").DetailRu);
        Assert.Contains("finished plant", FriendlyGuidance.Read(collecting,world,"en").DetailEn);
        Move(s,world.CapitalDemand!.Terminal);
        Step(s,new(ActionKind.CollectProvincialSupply));
        Step(s,new(ActionKind.CollectProvincialSupply),accepted:false);
        var supply = s.Engine.Inspect().Inventories.Single(i => i.OwnerId.Value == 1 && i.Stock.Any(n => n.ItemId == "steel"));
        var ground = new InventoryId(s.Engine.StorageOf(new(1)).Ground.Single(g => g.PlotId == plot).InventoryId);
        foreach (var m in level.Materials)
        {
            long chunk = 50/world.Items.Single(x => x.Id == m.ItemId).UnitVolume;
            for (long n = m.Quantity; n > 0; n -= chunk)
            {
                Move(s,supply.Position);
                Step(s,new(ActionKind.Transfer,Source:supply.Id,Destination:Carrier(s),ItemId:m.ItemId,Quantity:Math.Min(chunk,n)));
                Idle(s);
                Put(s,ground,m.ItemId,Math.Min(chunk,n));
            }
        }
        Step(s,new(ActionKind.Build,Target:anchor,BuildingTypeId:industry));
        Assert.Empty(Inventory(s,ground).Stock);
        var project = Assert.Single(s.Engine.DevelopmentOf(new(1))!.Projects);
        var copy = Restore(s);
        copy.RestoreControllers(SelfBallotController.Restore);
        copy.AdvanceTo(project.CompletesTick);
        s.AdvanceTo(project.CompletesTick);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        var e = Assert.Single(s.Engine.Observe(new(1)).OwnEnterprises);
        var stock = Assert.Single(Inventory(s,e.InputId).Stock);
        Assert.Equal(item,stock.ItemId);
        Assert.Equal(delivered,stock.Quantity);
        Assert.Equal(27000 + 3*(recipe.RequiredStaff*level.WageMinor*recipe.FullStaffTicks+recipe.EnergyPerBatchMinor),Cash(s));
        Assert.Equal(s.Engine.ProvincialProgramOf(new(1))!.SupplyValueMinor,
            s.Engine.Ledger().Where(l => l.Reason == "ProvincialMaterialSupply").Sum(l => l.AmountMinor));
        Step(s,new(ActionKind.AcceptProvincialSupport),accepted:false);
        if (e.RecipeId != recipe.Id) Step(s,new(ActionKind.SetRecipe,Enterprise:e.Id,RecipeId:recipe.Id));
        Step(s,new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:true));
        s.AdvanceTo(s.Engine.Tick+160);
        Assert.Equal(3,Assert.Single(s.Engine.Observe(new(1)).OwnEnterprises).CompletedBatches);
        Assert.Empty(Inventory(s,e.InputId).Stock);
        Assert.Equal(3*recipe.OutputQuantity,Assert.Single(Inventory(s,e.OutputId).Stock).Quantity);
        Restore(s);
        // Щебень объёмом 55 вывозится частями. Проверяем одну фактически оплаченную отгрузку.
        string product = recipe.OutputItem;
        long load = Math.Min(recipe.OutputQuantity,Inventory(s,Carrier(s)).Capacity/world.Items.Single(x => x.Id == product).UnitVolume);
        Step(s,new(ActionKind.Transfer,Source:e.OutputId,Destination:Carrier(s),ItemId:product,Quantity:load));
        Idle(s);
        Move(s,world.CapitalDemand.Terminal);
        long cash = Cash(s);
        var offer = s.Engine.Inspect().CapitalOffers.FirstOrDefault(x => x.ItemId == product && x.RemainingQuantity > 0);
        if (offer is not null)
        {
            Step(s,new(ActionKind.SellAvailableToCapital,ItemId:product,OfferId:offer.Id,
                Quantity:Math.Min(offer.RemainingQuantity,load)));
            s.AdvanceTo(s.Engine.Inspect().CapitalOffers.Single(x => x.Id == offer.Id).CutoffTick!.Value);
        }
        else
        {
            var sale = new GameAction(ActionKind.SellProvincialOutput,ItemId:product,Quantity:load);
            Step(s,sale);
            Step(s,sale,accepted:false);
        }
        Assert.True(Cash(s) > cash);
        Assert.Equal(3*recipe.OutputQuantity-load,Assert.Single(Inventory(s,e.OutputId).Stock).Quantity);
        Restore(s);
    }

    [Fact]
    public void StockTargetRespectsFundedDemandAvailableCashAndOutputRoom()
    {
        Assert.Equal(5,AlgorithmicController.SupplyTarget(10,80,20,1,7,9,10,true));
        Assert.Equal(1,AlgorithmicController.SupplyTarget(10,80,20,1,7,9,10,false));
        Assert.Equal(2,AlgorithmicController.SupplyTarget(10,80,20,1,2,9,10,true));
        Assert.Equal(2,AlgorithmicController.SupplyTarget(10,80,20,1,9,2,10,true));
        Assert.Equal(0,AlgorithmicController.SupplyTarget(10,80,20,1,9,9,0,true));
    }

    [Fact]
    public void DealerRotationHonoursAHeldCatalogPurchaseWithoutDuplicatingTheVehicle()
    {
        var world = World();
        var rules = world.Economy!;
        // Ускорено только поступление машин. Оба обычных места заняты.
        var s = new GameSession(new(world with
        {
            Economy = rules with { Fleet = rules.Fleet! with { SupplyTicks = 5, MinimumStockTicks = 50 } },
            Participants = [..world.Participants.Select(p => p.Id == 1 ? p with { CashMinor = 500000 } : p)]
        }));
        Move(s,s.Engine.FleetOf(new(1))!.Dealer);
        var fleet = s.Engine.FleetOf(new(1))!;
        var order = fleet.Models.First(m => !m.MaterialsOnly && m.EquipmentTypeId is null &&
            !fleet.Stock.Any(v => v.ModelId == m.Id));
        Step(s,new(ActionKind.BuyVehicle,EquipmentTypeId:order.Id));
        Assert.Equal(order.PriceMinor,s.Engine.Observe(new(1)).Account.ReservedMinor);
        var clone = Restore(s);
        while (s.Engine.Tick < 300 && s.Engine.FleetOf(new(1))!.Vehicles.Length == 0) s.Step();
        clone.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),clone.Engine.ComputeStateHash());
        fleet = s.Engine.FleetOf(new(1))!;
        Assert.Equal(order.Id,Assert.Single(fleet.Vehicles).Model.Id);
        Assert.DoesNotContain(fleet.Stock,v => v.ModelId == order.Id);
        Assert.True(fleet.CatalogWaits.IsDefaultOrEmpty);
        Assert.Equal(0,s.Engine.Observe(new(1)).Account.ReservedMinor);
        Assert.Equal(500000-order.PriceMinor,Cash(s));
    }

    [Fact]
    public void FreightCountsOnlyTheRemainingQuantityForThisReceivingStore()
    {
        var o = new SimulationEngine(World()).ObserveController(new(1),true);
        var trip = new LogisticsTripView(1,0,"wood",16,"Unloading",1,3,7,10,default,[],0,0,15,300,75,"","","")
        {
            Freight = new(new(2),new(3),[],[],[],[],[],Loaded:12,Received:5,Cancelled:4)
        };
        var truck = new LogisticsView(new(10),new(1),new(11),new(2),new(4),new(12),true,0,"Unloading",0,trip,1,
            default,new(2),true,[],1);
        o = o with { OwnLogistics = [truck] };
        Assert.Equal(7,AlgorithmicController.FreightDue(o,new(3),"wood"));
        Assert.Equal(0,AlgorithmicController.FreightDue(o,new(4),"wood"));
        Assert.Equal(0,AlgorithmicController.FreightDue(o,new(3),"stone"));
        o = o with { OwnLogistics = [truck with { Trip = null }] };
        Assert.Equal(0,AlgorithmicController.FreightDue(o,new(3),"wood"));
    }

    [Fact]
    public void ARealBusinessGoalSurvivesSavingAndResumesThePurchase()
    {
        var profile = Profile();
        var map = MapDesignReader.Read(Encoding.UTF8.GetBytes(OrdinaryNewGameTests.Text("compact_valley_i6c8c.json")),profile);
        var game = OrdinaryNewGame.Resolve(map,profile,new(3,Seed:42,StartingIndustry:"woodworking",
            NpcProductionPolicy:OrdinaryGameOptions.StrategicMedium),vnextBalance:MapDesignTests.Balance());
        var config = OrdinaryNewGameTests.Config().ForOrdinary(game.Scenario,1,game.Controllers);
        config = config with { Npcs = config.Npcs.Select(n => AlgorithmicController.WithEconomy(
            n with { ProductionPolicy = game.NpcProductionPolicy },profile.Npc)).ToArray() };
        var session = new GameSession(new(game.Scenario)) { AggregateOnly = _ => { } };
        session.AttachControllers(config.Npcs.Select(n => (IController)new AlgorithmicController(n,
            AlgorithmicController.RuntimeSeed(game.Scenario.Seed,n.ActorId),game.Scenario.Participants.Select(p => p.Id)))
            .Append(new SelfBallotController(new(1))).ToArray());
        var plans = new List<AlgorithmicController.ResearchDecision>();
        session.VisitControllers(c =>
        {
            if (c is AlgorithmicController a) a.ResearchObserver = d => { if (d.Stage == "Investment") plans.Add(d); };
        });
        while (session.Engine.Tick < 1700 && plans.Count == 0) session.Step();
        var goal = Assert.IsType<AlgorithmicController.ResearchDecision>(plans.FirstOrDefault(x => x.Goal == "Equipment"));
        var saved = session.ControllerStates.Single(c => c.Actor.Value == goal.Actor);
        var copy = AlgorithmicController.Restore(saved);
        var plan = JsonSerializer.Deserialize<AlgorithmState>(copy.Capture().StateJson,SimulationJson.Options)!.Business!;
        Assert.Equal(goal.Goal,plan.Goal);
        Assert.True(plan.Trips >= 3 && plan.Saving > 0);
        while (session.Engine.Tick < 2300 && !session.Engine.Inspect().Equipment.Any(e => e.CompletedCycles > 0))
            session.Step();
        Assert.Contains(session.Engine.Inspect().Equipment,e => e.CompletedCycles > 0 && e.Mode == EquipmentMode.Automatic);
        Assert.Contains(session.CommandTape,c => c.Command.Action.Kind == ActionKind.BuyVehicle);
        session.Engine.ValidateInvariants();
    }

    [Fact]
    public void OldSavesAndCommonQuarryKeepTheOriginalYield()
    {
        var old = RealEconomyV1.Create(Control());
        var next = Profile();
        Assert.Null(old.World.Rules.EnterpriseSupply);
        var quarry = next.World.EquipmentTypes.Single(t => t.Accepts("stone")).Levels[0];
        Assert.Equal(6,quarry.ForResource("stone").CycleQuantity);
        Assert.Equal(8,quarry.ForResource("sand").CycleQuantity);
        Assert.Equal(2,old.World.EquipmentTypes.Single(t => t.Accepts("stone")).Levels[0].ForResource("stone").CycleQuantity);
        Assert.Equal(4,next.World.Recipes.Single(r => r.Id == "smelt_copper").OutputQuantity);
        Assert.Equal(50,next.World.Items.Single(x => x.Id == "copper_ore").BasePriceMinor);
        Assert.DoesNotContain("enterpriseSupply",Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(old)));
    }
}

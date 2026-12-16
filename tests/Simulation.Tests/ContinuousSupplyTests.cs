using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class ContinuousSupplyTests
{
    // Подготовленный старт с оплачиваемой доставкой. Параметры 1.2 меняем только в проверяемой секции.
    private static readonly Lazy<ScenarioDefinition> Prepared = new(WithShops);

    internal static ScenarioDefinition WithShops()
    {
        var profile = RealEconomyV12.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var d = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV2), profile,
            new(3, Seed: 42, StartingIndustry: "woodworking"), vnextBalance: MapDesignTests.Balance()).Scenario;
        var lot = d.Layout!.IndustrialLots.First();
        var anchor = IndustrialParcels.TryFrame(lot)!.Value.Anchor;
        var stalls = d.Plots!.Where(p => p.IsShopSite).Take(2).ToArray();
        BuildingDefinition[] structures = [new(8, 1, anchor, "woodworking", Enabled: true),
            new(9, 2, stalls[0].Position, "shop"), new(10, 1, stalls[1].Position, "shop")];
        return d with
        {
            Plots = [.. d.Plots!.Select(p => p == stalls[0] ? p with { OwnerId = 2 } :
                p == stalls[1] || lot.Cells.Contains(p.Position) ? p with { OwnerId = 1 } : p)],
            Buildings = structures
        };
    }

    internal static ScenarioDefinition City(ContinuousSupplyRules? rules = null, bool shop = true)
    {
        var d = Prepared.Value;
        return d with
        {
            Buildings = shop ? d.Buildings : d.Buildings![..2],
            Economy = d.Economy! with { EnterpriseSupply = d.Economy!.EnterpriseSupply! with { Continuous = rules } }
        };
    }

    private static GameAction Order(int batches = 2, long price = 100, long reserve = 0) =>
        new(ActionKind.SetSupplyPolicy, ItemId: "wood", Enterprise: new(8), Enabled: true,
            Supply: new(batches, price, reserve));

    private static BuyOfferView Open(GameSession s) =>
        Assert.Single(s.Engine.Inspect().BuyOffers, o => o.Status == "Open");
    private static EnterpriseView Mill(GameSession s) => Assert.Single(s.Engine.Inspect().Enterprises);

    [Fact]
    public void ReplenishmentIsOptionalBoundedAndDoesNotCreateStock()
    {
        var s = new GameSession(new(City(new(ReviewTicks: 1))));
        Step(s, Order());
        var offer = Open(s);
        Assert.Equal(32, offer.Quantity);
        Assert.Equal(offer.Id, Assert.Single(Mill(s).SupplyPlans).OfferId);
        Assert.Equal(3200, s.Engine.Observe(new(1)).Account.ReservedMinor);
        Assert.Empty(Inventory(s, Mill(s).InputId).Stock);
        Step(s, Order());
        Assert.Equal(offer, Open(s));
        Step(s, Order(batches: 12, price: 500, reserve: 25000));
        Assert.Equal(10, Open(s).Quantity);
        Assert.Equal(25000, s.Engine.Observe(new(1)).Account.AvailableMinor);
        Step(s, Order(reserve: 30000));
        Assert.DoesNotContain(s.Engine.Inspect().BuyOffers, o => o.Status == "Open");
        Assert.Equal(0, s.Engine.Observe(new(1)).Account.ReservedMinor);
        Assert.Empty(Inventory(s, Mill(s).InputId).Stock);
        MobileEquipmentI4Tests.Exact(s);
    }

    [Fact]
    public void OwnerShopAndProfileRequiredAndTermsArePrivate()
    {
        var old = new GameSession(new(City()));
        Step(old, Order(), accepted: false);
        Assert.True(Mill(old).SupplyPlans.IsDefault);
        var noShop = new GameSession(new(City(new(), shop: false)));
        Step(noShop, Order(), accepted: false);
        var s = new GameSession(new(City(new())));
        Step(s, Order(), actor: 2, accepted: false);
        Step(s, Order(13), accepted: false);
        Step(s, Order(price: -1), accepted: false);
        Step(s, Order(reserve: -1), accepted: false);
        Step(s, Order() with { ItemId = "steel" }, accepted: false);
        Step(s, Order());
        Assert.Single(Mill(s).SupplyPlans);
        Assert.Empty(s.Engine.Observe(new(2)).OwnEnterprises);
        Assert.Empty(s.Engine.ObserveController(new(2)).Enterprises);
        Assert.DoesNotContain(s.Engine.PublicEventsSince(0), e => e.Type is "SupplyPolicySet" or "SupplyReordered");
        Assert.Empty(s.Engine.Inspect().BuyOffers);
        s.AdvanceTo(20);
        Assert.Equal(32, Open(s).Quantity);
        Assert.DoesNotContain(s.Engine.PublicEventsSince(0), e => e.Type is "SupplyPolicySet" or "SupplyReordered");
    }

    [Fact]
    public void ManualOrdersCountOnceAndManualCancellationStopsRenewal()
    {
        var s = new GameSession(new(City(new(ReviewTicks: 1))));
        Step(s, new(ActionKind.CreateBuyOffer, ItemId: "wood", Quantity: 13,
            Destination: Mill(s).InputId, UnitPriceMinor: 100));
        var manual = Open(s);
        Step(s, Order());
        var next = Assert.Single(s.Engine.Inspect().BuyOffers, o => o.Id != manual.Id);
        Assert.Equal(19, next.Quantity);
        Step(s, new(ActionKind.CancelBuyOffer, BuyOfferId: next.Id));
        s.AdvanceTo(42);
        Assert.Equal(manual, Open(s));
        Assert.Empty(Mill(s).SupplyPlans);
        Assert.Equal(1300, s.Engine.Observe(new(1)).Account.ReservedMinor);
    }

    [Fact]
    public void PausingCancelsOnlyUnassignedQuantitiesAndReactivationReopensOnce()
    {
        var s = new GameSession(new(City(new(ReviewTicks: 1))));
        Step(s, Order());
        Step(s, new(ActionKind.AcceptDeliveryQuantity, BuyOfferId: Open(s).Id, Quantity: 9), actor: 2);
        s.AdvanceTo(Open(s).CutoffTick!.Value);
        var delivery = Assert.Single(s.Engine.Inspect().DeliveryContracts);
        Assert.Equal(23, Open(s).RemainingQuantity);
        Step(s, new(ActionKind.SetProductionEnabled, Enterprise: new(8), Enabled: false));
        Assert.Equal(0, s.Engine.Observe(new(1)).Account.ReservedMinor);
        Assert.Single(Mill(s).SupplyPlans);
        Assert.Equal(delivery, Assert.Single(s.Engine.Inspect().DeliveryContracts));
        Step(s, new(ActionKind.SetProductionEnabled, Enterprise: new(8), Enabled: true));
        Assert.Equal(23, Open(s).RemainingQuantity);
        Step(s, Order() with { Enabled = false, Supply = null });
        Assert.Equal(0, s.Engine.Observe(new(1)).Account.ReservedMinor);
        Assert.Empty(Mill(s).SupplyPlans);
        Assert.Equal(delivery, Assert.Single(s.Engine.Inspect().DeliveryContracts));
        MobileEquipmentI4Tests.Exact(s);
    }

    [Fact]
    public void FailedDeliveryRefundsAndOnlyTheMissingBalanceIsReordered()
    {
        var d = City(new(ReviewTicks: 1)) with { Delivery = new(ContractTtlTicks: 25, OfferTtlTicks: 15) };
        var s = new GameSession(new(d));
        Step(s, Order());
        Step(s, new(ActionKind.AcceptDeliveryQuantity, BuyOfferId: Open(s).Id, Quantity: 32), actor: 2);
        s.AdvanceTo(Open(s).CutoffTick!.Value);
        var delivery = Assert.Single(s.Engine.Inspect().DeliveryContracts);
        Assert.Equal(26800, s.Engine.Observe(new(1)).Account.AvailableMinor);
        s.AdvanceTo(delivery.DeadlineTick);
        var expired = Assert.Single(s.Engine.Inspect().DeliveryContracts);
        Assert.Equal(3200, expired.RefundedMinor);
        Assert.Equal(0, expired.PaidMinor);
        Assert.Empty(Inventory(s, Mill(s).InputId).Stock);
        s.Step();
        Assert.Equal(32, Open(s).Quantity);
        s.AdvanceTo(s.Engine.Tick + 16);
        Assert.Equal(32, Open(s).Quantity);
        Assert.Equal(3200, s.Engine.Observe(new(1)).Account.ReservedMinor);
        MobileEquipmentI4Tests.Exact(s);
    }

    [Fact]
    public void PartialDeliveryRequiresRealWoodMovementAndSettlement()
    {
        var d = City(new(ReviewTicks: 1));
        var s = new GameSession(new(d));
        var tree = d.ResourceNodes.First(n => n.ItemId == "wood" && n.Rules!.Public);
        Move(s, tree.Position, 2);
        Step(s, new(ActionKind.Harvest, ItemId: "wood", Quantity: 4), actor: 2);
        Idle(s, 2);
        Move(s, Inventory(s, Mill(s).InputId).Position, 2);
        Step(s, Order());
        Step(s, new(ActionKind.AcceptDeliveryQuantity, BuyOfferId: Open(s).Id, Quantity: 9), actor: 2);
        s.AdvanceTo(Open(s).CutoffTick!.Value);
        var contract = Assert.Single(s.Engine.Inspect().DeliveryContracts);
        Assert.Equal(0, Fixtures.Count(s, Mill(s).InputId, "wood"));
        Step(s, new(ActionKind.DeliverContract, ContractId: contract.Id, Quantity: 4), actor: 2);
        Idle(s, 2);
        Assert.Equal(4, Fixtures.Count(s, Mill(s).InputId, "wood"));
        Assert.Equal(0, Fixtures.Count(s, Carrier(s, 2), "wood"));
        var actual = Assert.Single(s.Engine.Inspect().DeliveryContracts);
        Assert.Equal(400, actual.PaidMinor);
        Assert.Equal(5, actual.RemainingQuantity);
        Assert.Equal(23, Open(s).RemainingQuantity);
        Assert.Equal(400, Assert.Single(s.Engine.Ledger(), p => p.Reason == "DeliveryPayment").AmountMinor);
        MobileEquipmentI4Tests.Exact(s);
    }

    [Theory]
    [InlineData(2)] [InlineData(4)] [InlineData(6)] [InlineData(8)] [InlineData(12)]
    public void PlannedOrdersScaleWithBatchesAndKeepCapacity(int batches)
    {
        var s = new GameSession(new(City(new(ReviewTicks: 1))));
        Step(s, Order(batches));
        var input = Inventory(s, Mill(s).InputId);
        Assert.Equal(Math.Min(16 * batches, input.Capacity / 2), Open(s).RemainingQuantity);
        Assert.True(Open(s).Quantity * 2 <= input.Capacity);
    }

    [Theory]
    [InlineData(1, 48)] [InlineData(12, 64)] [InlineData(36, 120)]
    public void DynamicOrdersCoverExpectedDeliveryAndWaitingForReview(int interval, int units)
    {
        var s = new GameSession(new(City(new(ReviewTicks: interval))));
        Step(s, Order(0));
        s.AdvanceTo(interval);
        Assert.Equal(units, Open(s).RemainingQuantity);
    }

    [Fact]
    public void PromisedRaiseReleasesUnallocatedOrderBudgetForPayroll()
    {
        var s = new GameSession(new(City(new(ReviewTicks: 1))));
        Move(s, Inventory(s, Mill(s).InputId).Position);
        Step(s, Order(12, 500));
        Assert.Equal(58, Open(s).RemainingQuantity);
        Step(s, new(ActionKind.SetWage, Group: new(8), WageMinor: 100));
        // Девять работников на 12 тиков и обслуживание. Остатка хватит на 38 брёвен.
        Assert.Equal(38, Open(s).RemainingQuantity);
        Assert.Equal(11000, s.Engine.Observe(new(1)).Account.AvailableMinor);
        Step(s, new(ActionKind.SetWage, Group: new(8), WageMinor: 300));
        Assert.DoesNotContain(s.Engine.Inspect().BuyOffers, o => o.Status == "Open");
        Assert.Equal(30000, s.Engine.Observe(new(1)).Account.AvailableMinor);
        Assert.Single(Mill(s).SupplyPlans);
        MobileEquipmentI4Tests.Exact(s);
    }

    [Fact]
    public void PaidImportsTravelFromPickupToTheShopOnTheAssignedTruck()
    {
        var d = City(new());
        d = d with { Participants = [.. d.Participants.Select(p => p.Id == 1 ? p with { CashMinor = 100000 } : p)] };
        var s = new GameSession(new(d));
        var truck = FleetE1Tests.Buy(s, "sputnik20");
        FleetE1Tests.Board(s, truck);
        Move(s, Inventory(s, Mill(s).InputId).Position);
        Step(s, new(ActionKind.LeaveVehicle));
        Step(s, new(ActionKind.AssignVehicle, Enterprise: Mill(s).Id, VehicleId: truck.Id));
        Move(s, d.CapitalDemand!.Terminal);
        Step(s, new(ActionKind.BuyImport, ItemId: "plank", Quantity: 2));
        var source = s.Engine.ProductionContentOf(new(1))!.Pickup!.Value;
        var target = s.Engine.Observe(new(1)).OwnBuildings.Single(b => b.Kind == BuildingKind.Shop).InputId;
        var route = new GameAction(ActionKind.SetTransportRoute, ItemId: "plank", Enabled: true,
            Logistics: Assert.Single(s.Engine.Inspect().Logistics).Id, Source: source, Destination: target);
        Assert.Equal(2, Fixtures.Count(s, source, "plank"));
        // Освобождаем въезд к терминалу. Личная выдача не перемещается вместе с владельцем.
        Move(s, d.ResourceNodes.First(n => n.ItemId == "wood" && n.Rules!.Public).Position);
        Step(s, route, actor: 2, accepted: false);
        Step(s, route);
        long end = Math.Min(590, s.Engine.Tick + 300);
        while (s.Engine.Tick < end && s.Engine.Inspect().Logistics.Single().Trip is null) s.Step();
        var trip = Assert.Single(s.Engine.Inspect().Logistics).Trip;
        Assert.NotNull(trip);
        Assert.Equal(2, trip.Quantity);
        Assert.Equal(0, Fixtures.Count(s, target, "plank"));
        Step(s, route with { Enabled = false });
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(s));
        while (s.Engine.Tick < end && s.Engine.Inspect().Logistics.Single().Trip is not null) s.Step();
        var after = Assert.Single(s.Engine.Inspect().Logistics);
        Assert.True(after.Trip == null, $"t{s.Engine.Tick}: {after.ReasonCode} {after.Trip?.State} {after.Trip?.Position}");
        Assert.Equal(2, Fixtures.Count(s, target, "plank"));
        Assert.Equal(0, Fixtures.Count(s, source, "plank"));
        Assert.Equal(1, Assert.Single(s.Engine.Inspect().Logistics).CompletedTrips);
        Assert.Contains(s.Engine.Ledger(), p => p.Reason == "LogisticsWages" && p.AmountMinor > 0);
        copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(), copy.Engine.ComputeStateHash());
    }
}

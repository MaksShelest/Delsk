using Simulation.Core;

namespace Simulation.Hosting;

// Состояния на границе окна не суммируются. Остальные поля относятся только к (StartTick, EndTick].
internal sealed class LivingWindow
{
    // Денежный баланс и счётчики Core от начала мира.
    public long InitialMinor { get; set; }
    public long MoneyMinor { get; set; }
    public long TreasuryMinor { get; set; }
    public long ExternalInMinor { get; set; }
    public long ExternalOutMinor { get; set; }
    public long ErrorMinor { get; set; }
    public long WageBalanceMinor { get; set; }
    public long BudgetMinor { get; set; }
    public long AidBudgetMinor { get; set; }
    public long Reserve { get; set; }
    public long Unmet { get; set; }
    public long ResidentPaidMinor { get; set; }
    public long AidPaidMinor { get; set; }
    public long? PublicIncomeMinor { get; set; }
    public long? ExpiredMinor { get; set; }
    public long EarnedMinor { get; set; }
    public long ResidentConsumed { get; set; }
    public long AidConsumed { get; set; }
    public long Need { get; set; }
    public long FundedMinor { get; set; }
    public long AidPurchased { get; set; }
    public long FurniturePurchased { get; set; }
    public long Missed { get; set; }
    public long Targeted { get; set; }
    public long IncomeOutsideBudgetMinor { get; set; }
    public bool CityDemand { get; set; }

    // Длительности, количества и суммы только за данный интервал.
    public long StarvedMilliUnits { get; set; }
    public long ContractsClosed { get; set; }
    public long Fulfilled { get; set; }
    public long Expired { get; set; }
    public long DeliveryTicks { get; set; }
    public long WaitingForPickupTicks { get; set; }
    public long IncomingTicks { get; set; }
    public long Reordered { get; set; }
    public long BuyOrders { get; set; }
    public long FilledBuyOrders { get; set; }
    public long RoadFeesMinor { get; set; }
    public long RoadWagesMinor { get; set; }
    public long RoadRewardMinor { get; set; }
    public long PaverCostMinor { get; set; }
    public long RoadStages { get; set; }
    public long RoadImprovements { get; set; }
    public long Pavers { get; set; }
    public long? FirstVehicleTick { get; set; }
    public long VehicleTicks { get; set; }
    public long ActiveVehicleTicks { get; set; }
    public long EmptyLegs { get; set; }
    public long ManualLegs { get; set; }
    public long DelegatedLegs { get; set; }
    public long VolumeTicks { get; set; }
    public long CapacityTicks { get; set; }
    public long Delays { get; set; }
    public long MaxWaitingTicks { get; set; }
    public long ImportStockoutTicks { get; set; }
    public long ComparablePurchases { get; set; }
    public long LocalSavingMinor { get; set; }
    public long RemoteUnits { get; set; }
    public Dictionary<string, long> StaffTicks { get; init; } = [];
    public Dictionary<string, long> Distance { get; init; } = [];
    public Dictionary<string, long> Travel { get; init; } = [];
    public Dictionary<string, long> PairsMinor { get; init; } = [];
    public Dictionary<string, ImportObservation> Imports { get; init; } = [];
    public Dictionary<string, SaleObservation> Sales { get; init; } = [];
}

internal sealed class ImportObservation
{
    public long Remaining { get; set; }
    public long PriceMinor { get; set; }
    public long StockoutTicks { get; set; }
}

internal sealed class SaleObservation
{
    public long Quantity { get; set; }
    public long AmountMinor { get; set; }
}

internal sealed class LivingMeasurements
{
    private readonly SimulationEngine _engine;
    private readonly MovementMonitor? _movement;
    private readonly Dictionary<long, (Cell Position, Cell? Target)> _previous = [];
    private readonly string[] _imports;
    private readonly int _remoteLimit;

    internal LivingMeasurements(SimulationEngine engine, ScenarioDefinition scenario, MovementMonitor? movement)
    {
        _engine = engine;
        _movement = movement;
        _imports = scenario.Economy?.ProductionContent?.Imports.Select(r => r.ItemId).ToArray() ?? [];
        _remoteLimit = scenario.MapWidth / 3;
        if (movement is not null)
            foreach (var m in movement.Current)
                if (m.Kind == "Vehicle") _previous[m.Id] = (m.Position, m.Target);
    }

    private static void Finance(LivingWindow row, WorldView world, SimulationEngine engine)
    {
        long money = 0;
        foreach (var account in world.Accounts)
        {
            money += account.BalanceMinor;
            if (account.Kind == "Treasury") row.TreasuryMinor = account.BalanceMinor;
            if (account.Kind == "WagesSink") row.WageBalanceMinor = account.BalanceMinor;
        }
        row.InitialMinor = world.InitialMoneyMinor;
        row.MoneyMinor = money;
        row.ExternalInMinor = world.ExternalMoneyInMinor;
        row.ExternalOutMinor = world.ExternalMoneyOutMinor;
        row.ErrorMinor = money - world.InitialMoneyMinor - world.ExternalMoneyInMinor + world.ExternalMoneyOutMinor;
        if (engine.CityDemand is not { } demand) return;
        row.CityDemand = true;
        row.AidBudgetMinor = demand.AidBudgetMinor;
        row.BudgetMinor = demand.BudgetMinor;
        row.Reserve = demand.Reserve;
        row.Unmet = demand.Unmet;
        row.ResidentPaidMinor = demand.ResidentPaidMinor;
        row.AidPaidMinor = demand.AidPaidMinor;
        row.PublicIncomeMinor = engine.ResearchPublicPay;
        row.ExpiredMinor = engine.ResearchExpired;
        row.EarnedMinor = demand.EarnedMinor;
        row.ResidentConsumed = demand.ResidentConsumed;
        row.AidConsumed = demand.AidConsumed;
        row.Need = demand.Need;
        row.FundedMinor = demand.FundedMinor;
        row.AidPurchased = demand.AidPurchased;
        row.FurniturePurchased = demand.FurniturePurchased;
        row.Missed = demand.Missed;
        row.Targeted = demand.Targeted;
        row.IncomeOutsideBudgetMinor = demand.IncomeOutsideBudgetMinor;
    }

    private void Vehicles(LivingWindow row, long tick)
    {
        if (_movement is null) return;
        foreach (var m in _movement.Current)
        {
            if (m.Kind != "Vehicle" || _engine.ResearchVehicle(m.Id) is not { } cargo) continue;
            row.VehicleTicks++;
            bool seen = _previous.TryGetValue(m.Id, out var before);
            _previous[m.Id] = (m.Position, m.Target);
            if (m.Target is null && m.LastProgress != tick) continue;
            row.ActiveVehicleTicks++;
            var road = _engine.ResearchRoad(m.Position);
            string key = road switch { { OldRoad: true } => "OldRoad", { Level: 1 } => "Dirt",
                { Level: 2 } => "Improved", { Level: 3 } => "Highway", _ => "Terrain" };
            long distance = !seen ? 0 : Math.Abs(m.Position.X-before.Position.X)+Math.Abs(m.Position.Z-before.Position.Z);
            row.Distance[key] = row.Distance.GetValueOrDefault(key)+distance;
            row.Travel[key] = row.Travel.GetValueOrDefault(key)+1;
            row.VolumeTicks += cargo.Volume;
            row.CapacityTicks += cargo.Capacity;
            if (m.Target is not null && (!seen || before.Target != m.Target))
            {
                if (cargo.Volume == 0) row.EmptyLegs++;
                if (cargo.Manual) row.ManualLegs++;
                else row.DelegatedLegs++;
            }
            if (m.WaitTicks == 1) row.Delays++;
            row.MaxWaitingTicks = Math.Max(row.MaxWaitingTicks, m.WaitTicks);
        }
    }

    private static void AddSale(LivingWindow row, SimulationEvent evt, string channel)
    {
        var key = channel + "." + evt.ItemId;
        if (!row.Sales.TryGetValue(key, out var sale)) row.Sales[key] = sale = new();
        sale.AmountMinor += evt.AmountMinor;
        sale.Quantity += evt.Quantity;
    }

    private void Local(LivingWindow row, SimulationEvent evt, ParticipantId seller, ParticipantId buyer)
    {
        var key = $"{seller.Value}.{buyer.Value}";
        row.PairsMinor[key] = row.PairsMinor.GetValueOrDefault(key) + evt.AmountMinor;
        AddSale(row, evt, "local");
        if (_engine.ResearchImport(evt.ItemId) is not { } stock || stock.Remaining < evt.Quantity) return;
        row.ComparablePurchases++;
        row.LocalSavingMinor += _engine.ResearchImportPrice(evt.ItemId) * evt.Quantity - evt.AmountMinor;
    }

    internal void Sample(IndustrialWindow window, WorldView world, SimulationEvent[] events,
        Dictionary<long, int> deliveries, Dictionary<long, int> purchases)
    {
        var row = window.Living ??= new();
        Finance(row, world, _engine);
        Vehicles(row, world.Tick);
        foreach (var line in world.Logistics)
        {
            if (line.Trip is not { } trip) continue;
            if (trip.InboundSource.Value != 0) row.IncomingTicks++;
            if (trip.Freight is { Loaded: 0 }) row.WaitingForPickupTicks++;
        }
        foreach (var key in _imports)
        {
            if (_engine.ResearchImport(key) is not { } stock) continue;
            if (!row.Imports.TryGetValue(key, out var item)) row.Imports[key] = item = new();
            item.Remaining = stock.Remaining;
            if (stock.Remaining == 0) { item.StockoutTicks++; row.ImportStockoutTicks++; }
            if (item.PriceMinor == 0 || world.Tick % 1000 == 0) item.PriceMinor = _engine.ResearchImportPrice(key);
        }
        HashSet<long>? localOrders = null;
        foreach (var evt in events)
        {
            switch (evt.Type)
            {
                case "ImportRestocked" when row.Imports.TryGetValue(evt.ItemId, out var item):
                    item.PriceMinor = _engine.ResearchImportPrice(evt.ItemId); break;
                case "ImportPurchased": AddSale(row, evt, "imports"); break;
                case "ResidentPurchase" or "DurablePurchase": AddSale(row, evt, "resident"); break;
                case "MunicipalFood": AddSale(row, evt, "municipal"); break;
                case "ProvincialOutputPurchased":
                case "CapitalSaleSettled" when evt.AmountMinor > 0:
                    AddSale(row, evt, "external"); break;
                case "ResourceConsumed":
                    int comma = evt.ReasonCode.IndexOf(',');
                    if (comma > 0 && int.TryParse(evt.ReasonCode.AsSpan(0, comma), out int x) && x < _remoteLimit)
                        row.RemoteUnits += evt.Quantity;
                    break;
                case "VehiclePurchased":
                    if (evt.ItemId == "trakt_d1")
                    {
                        row.Pavers++;
                        row.PaverCostMinor += evt.AmountMinor;
                    }
                    else if (_engine.ResearchVehicle(evt.EntityId).HasValue) row.FirstVehicleTick ??= world.Tick;
                    break;
                case "RoadWorkStarted": row.RoadFeesMinor += evt.AmountMinor; break;
                case "RoadWorkAdvanced":
                case "RoadWorkTravelled": row.RoadWagesMinor += evt.AmountMinor; break;
                case "RoadOrderPaid": row.RoadRewardMinor += evt.AmountMinor; break;
                case "RoadStageCompleted":
                    row.RoadStages++;
                    if (evt.Quantity > 1) row.RoadImprovements++;
                    break;
                case "BuyOfferPublished": row.BuyOrders++; break;
                case "SupplyReordered": row.Reordered++; break;
                case "ShopPurchase":
                    var shop = world.Buildings.Single(b => b.Id.Value == long.Parse(evt.ReasonCode));
                    Local(row,evt,shop.OwnerId,evt.ActorId!.Value);
                    break;
                case "PurchaseCollected":
                    var a = world.MarketAllocations[purchases[evt.EntityId]];
                    Local(row, evt, a.Seller, a.Buyer);
                    break;
                case "DeliveryReceived":
                case "DeliveryExpired":
                    var d = world.DeliveryContracts[deliveries[evt.EntityId]];
                    if (evt.Type == "DeliveryReceived")
                    {
                        if (d.Buyer is { } buyer) Local(row, evt, d.Supplier, buyer);
                        else AddSale(row, evt, "external");
                    }
                    if (evt.ReasonCode is not ("Fulfilled" or "Expired")) break;
                    row.ContractsClosed++;
                    if (evt.ReasonCode == "Fulfilled")
                    {
                        if (d.BuyOfferId > 0) (localOrders ??= []).Add(d.BuyOfferId);
                        row.Fulfilled++;
                        row.DeliveryTicks += world.Tick - d.CreatedTick;
                    }
                    else row.Expired++;
                    break;
            }
        }
        // Объём одной заявки могут делить несколько договоров с разными поставщиками.
        if (localOrders is not null)
            foreach (var order in world.BuyOffers)
                if (localOrders.Contains(order.Id) && order.Quantity == order.AllocatedQuantity &&
                    world.DeliveryContracts.Where(d => d.BuyOfferId == order.Id).Sum(d => d.DeliveredQuantity) == order.Quantity)
                    row.FilledBuyOrders++;
    }
}

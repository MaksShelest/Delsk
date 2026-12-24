using Simulation.Core;

// Read-only observations at settlement. Repeated receipts on the same contract are
// partial unloads. A price comparison is not a reservation or an executable sale.
internal sealed class LocalTradeEvidence
{
    internal sealed class Trip(long contract, long trip, long tick)
    {
        public long Contract { get; } = contract;
        public long TripId { get; } = trip;
        public long PreparedTick { get; } = tick;
        public long? CompletedTick { get; set; }
        public long WagesMinor { get; set; }
    }

    private readonly Dictionary<long, Trip> _trips = [];
    private readonly HashSet<(long Buyer, string Item)> _purchases = [];
    public IEnumerable<Trip> Trips => _trips.Values.OrderBy(t => t.TripId);
    public List<object> Receipts { get; } = [];
    public List<object> Uses { get; } = [];
    public List<object> Shortages { get; } = [];

    public void Observe(SimulationEngine engine, WorldView world, SimulationEvent[] events)
    {
        foreach (var e in events)
        {
            switch (e.Type)
            {
                case "ImportRestocked" when e.ReasonCode == "ImportShortage":
                    var stock = engine.ProductionContentOf(world.Participants[0].Id)!.Imports.Single(r => r.ItemId == e.ItemId);
                    Shortages.Add(new { e.ItemId, e.Tick, stock.NextRefreshTick });
                    break;
                case "LogisticsTripPrepared":
                    var trip = world.Logistics.FirstOrDefault(l => l.Trip?.Id == e.EntityId)?.Trip;
                    if (trip is { ContractId: > 0 } &&
                        world.DeliveryContracts.Any(d => d.Id == trip.ContractId && d.Buyer.HasValue))
                        _trips.Add(e.EntityId, new(trip.ContractId, e.EntityId, e.Tick));
                    break;
                case "LogisticsWagesPaid" when _trips.TryGetValue(e.EntityId, out var work):
                    work.WagesMinor += e.AmountMinor;
                    break;
                case "LogisticsTripCompleted" when _trips.TryGetValue(e.EntityId, out var done):
                    done.CompletedTick = e.Tick;
                    done.WagesMinor = e.AmountMinor;
                    break;
                case "DeliveryReceived":
                    var contract = world.DeliveryContracts.First(d => d.Id == e.EntityId);
                    if (contract.Buyer is { } buyer)
                        Record(engine, world, e, contract.Supplier, buyer);
                    break;
                case "WholesaleSale":
                    Record(engine,world,e,e.ActorId!.Value,new(long.Parse(e.ReasonCode)));
                    break;
                case "ShopPurchase":
                    var shop = world.Buildings.Single(b => b.Id.Value == long.Parse(e.ReasonCode));
                    Record(engine,world,e,shop.OwnerId,e.ActorId!.Value);
                    break;
                case "PurchaseCollected":
                    var sale = world.MarketAllocations.First(m => m.Id == e.EntityId);
                    Record(engine, world, e, sale.Seller, sale.Buyer);
                    break;
                case "ConstructionMaterialConsumed":
                case "ProductionBatchStarted":
                    if (e.ActorId is { } owner && _purchases.Contains((owner.Value, e.ItemId)))
                        Uses.Add(new { actor = owner.Value, e.Tick, e.Type, e.ItemId, e.Quantity, e.EntityId });
                    break;
            }
        }
    }

    private void Record(SimulationEngine engine, WorldView world, SimulationEvent e, ParticipantId seller, ParticipantId buyer)
    {
        _purchases.Add((buyer.Value, e.ItemId));
        var imports = engine.ProductionContentOf(buyer);
        var supply = imports?.Imports.FirstOrDefault(r => r.ItemId == e.ItemId);
        long volume = 0, value = 0, best = 0;
        foreach (var bid in world.CapitalOffers.Where(b => b.ItemId == e.ItemId && b.RemainingQuantity > 0 &&
                     b.CreatedTick < e.Tick && (b.ExpiresAtTick is null || b.ExpiresAtTick >= e.Tick))
                     .OrderByDescending(b => b.UnitPriceMinor))
        {
            var n = Math.Min(e.Quantity - volume, bid.RemainingQuantity);
            best = Math.Max(best, bid.UnitPriceMinor);
            volume += n;
            value += n * bid.UnitPriceMinor;
            if (volume >= e.Quantity) break;
        }
        Receipts.Add(new
        {
            e.Tick, e.Type, contract = e.EntityId, seller = seller.Value, buyer = buyer.Value, e.ItemId, e.Quantity,
            e.AmountMinor, manual = e.CommandId is not null,
            importPriceMinor = imports?.Rules.Imports.FirstOrDefault(r => r.ItemId == e.ItemId)?.UnitPriceMinor,
            importAvailable = supply?.Remaining, nextRefresh = supply?.NextRefreshTick,
            bestBidMinor = best, bidQuantity = volume, bidValueMinor = value
        });
    }
}

namespace Simulation.Core;

public sealed record LocalTurnover(long Units, long Minor, int Sales)
{
    public decimal? MeanMinor => Units == 0 ? null : (decimal)Minor / Units;
}

public sealed record LocalPrice(string ItemId, int Window, LocalTurnover Recent, LocalTurnover Lifetime,
    long? Ask, long? Bid, long? CapitalBuys, long? CapitalSells, long AvailableImports, long Reference, decimal? PreviousMeanMinor)
{
    public long? Low { get; init; }
    public long? High { get; init; }
    public decimal Guide => Recent.MeanMinor ?? Lifetime.MeanMinor ?? Ask ?? Bid ?? CapitalSells ?? CapitalBuys ?? Reference;
    public string Source => Recent.Units > 0 ? "local" : Lifetime.Units > 0 ? "history" :
        Ask.HasValue ? "ask" : Bid.HasValue ? "bid" : CapitalSells.HasValue ? "import" : CapitalBuys.HasValue ? "export" : "base";
}

public sealed partial class SimulationEngine
{
    // Производный индекс. Каждая частичная выдача датирована фактическим платежом.
    // Два рейса по одной покупке не увеличивают число сделок.
    private sealed class PriceSeries
    {
        private readonly Queue<SimulationEvent> _payments = new(), _previous = new();
        private long _priorUnits, _priorMinor;
        private readonly Dictionary<long,int> _orders = [];
        private readonly HashSet<long> _all = [];
        private long _units, _minor, _allUnits, _allMinor;
        public void Add(SimulationEvent row)
        {
            _payments.Enqueue(row);
            long price = row.AmountMinor/row.Quantity;
            _range[price] = _range.GetValueOrDefault(price)+1;
            _all.Add(row.EntityId);
            _orders[row.EntityId] = _orders.GetValueOrDefault(row.EntityId) + 1;
            checked
            {
                _units += row.Quantity;
                _minor += row.AmountMinor;
                _allUnits += row.Quantity;
                _allMinor += row.AmountMinor;
            }
        }
        public LocalTurnover Recent(long after)
        {
            while (_payments.TryPeek(out var row) && row.Tick <= after)
            {
                _payments.Dequeue();
                long price = row.AmountMinor/row.Quantity;
                if (--_range[price] == 0) _range.Remove(price);
                _previous.Enqueue(row);
                _priorUnits = checked(_priorUnits+row.Quantity);
                _priorMinor = checked(_priorMinor+row.AmountMinor);
                if (--_orders[row.EntityId] == 0) _orders.Remove(row.EntityId);
                _units -= row.Quantity;
                _minor -= row.AmountMinor;
            }
            return new(_units, _minor, _orders.Count);
        }
        public decimal? Previous(long after)
        {
            while (_previous.TryPeek(out var row) && row.Tick<=after)
            {
                _previous.Dequeue();
                _priorUnits -= row.Quantity;
                _priorMinor -= row.AmountMinor;
            }
            return _priorUnits==0 ? null : (decimal)_priorMinor/_priorUnits;
        }
        public (long? Low, long? High) Range => _range.Count == 0 ? (null,null) : (_range.First().Key,_range.Last().Key);
        private readonly SortedDictionary<long,int> _range = [];
        public LocalTurnover Lifetime => new(_allUnits, _allMinor, _all.Count);
    }

    private readonly Dictionary<string,PriceSeries> _localPrices = new(StringComparer.Ordinal);
    private readonly HashSet<long> _publicSales = [];
    private int _saleCursor, _pickupCursor, _deliveryCursor;

    public LocalPrice[] LocalPrices()
    {
        while (_pickupCursor < _marketAllocations.Count)
        {
            var a = _marketAllocations[_pickupCursor++];
            if (a.NegotiationId == 0 && a.Seller != a.Buyer) _publicSales.Add(a.Id);
        }
        while (_deliveryCursor < _deliveryContracts.Count)
        {
            var d = _deliveryContracts[_deliveryCursor++];
            if (d.Buyer is not null && d.NegotiationId == 0 && d.Supplier != d.Buyer) _publicSales.Add(d.Id);
        }
        while (_saleCursor < _events.Count)
        {
            var row = _events[_saleCursor++];
            if (row.Type != "ShopPurchase" && (row.Type is not ("PurchaseCollected" or "DeliveryReceived") ||
                !_publicSales.Contains(row.EntityId) || row.AmountMinor <= 0 || row.Quantity <= 0)) continue;
            if (!_localPrices.TryGetValue(row.ItemId, out var series)) _localPrices[row.ItemId] = series = new();
            series.Add(row);
        }
        int window = _config.Economy?.StartingSpecializations?.Opening?.HistoryTicks ?? 2000;
        var asks = _marketOffers.Values.Where(o => o.Status != MarketOfferStatus.Closed)
            .GroupBy(o => o.Item).ToDictionary(g => g.Key, g => g.Min(o => (long?)o.BasePrice));
        var bids = _buyOffers.Values.Select(o => o.View).Where(b => b.Status == "Open" && b.RemainingQuantity > 0)
            .GroupBy(o => o.ItemId).ToDictionary(g => g.Key, g => g.Max(b => (long?)b.UnitPriceMinor));
        if (EconomyRules.FreeTrade)
        {
            foreach (var s in _shelves.Values.Where(s => s.Open && _economy.Inventories[_buildings[s.Shop].Input].Free(s.Item) > 0))
                asks[s.Item] = Math.Min(asks.GetValueOrDefault(s.Item) ?? long.MaxValue,s.Price);
            foreach (var n in _needs.Values) bids[n.Item] = Math.Max(bids.GetValueOrDefault(n.Item) ?? 0,n.Ceiling);
        }
        var exports = _orderedOffers.Where(o => o.Remaining > 0).GroupBy(o => o.Definition.ItemId)
            .ToDictionary(g => g.Key, g => g.Max(o => (long?)o.Definition.UnitPriceMinor));
        return _config.Items.Select(item =>
        {
            var series = _localPrices.GetValueOrDefault(item.Id);
            var import = Content?.Imports.FirstOrDefault(i => i.ItemId == item.Id);
            return new LocalPrice(item.Id, window, series?.Recent(Tick-window) ?? new(0,0,0),
                series?.Lifetime ?? new(0,0,0), asks.GetValueOrDefault(item.Id), bids.GetValueOrDefault(item.Id),
                exports.GetValueOrDefault(item.Id), import is null ? null : ImportPrice(import, Tick),
                _imports.GetValueOrDefault(item.Id)?.Remaining ?? 0, item.BasePriceMinor, series?.Previous(Tick-2L*window)) { Low = series?.Range.Low, High = series?.Range.High };
        }).ToArray();
    }
}

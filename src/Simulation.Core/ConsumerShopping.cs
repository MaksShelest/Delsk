namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private void ShopForConsumers(CommunityData town, CityDemandRules limits, ConsumerRules market)
    {
        var a = town.Living!;
        long period = Tick / limits.PeriodTicks;
        List<ConsumerOrder> active = [];
        var rows = new ConsumerFlow[market.Basket.Length];
        var asks = new long?[rows.Length];
        var shelves = SortedShelves().Where(s => s.Open).ToLookup(s => s.Item);
        // Порядок товаров внутри общего кошелька меняется по периодам.
        foreach (var group in market.Basket.Select((g,i) => (Good:g, Index:i))
                     .GroupBy(x => ConsumerRules.Items.Single(y => y.Item == x.Good.Item).Category))
        {
            var goods = group.ToArray();
            for (int j = 0; j < goods.Length; j++)
            {
                var (good, i) = goods[(int)((j + period - 1) % goods.Length)];
                int index = Array.FindIndex(ConsumerRules.Items, x => x.Item == good.Item);
                int k = group.Key;
                long need = town.Facts?.CurrentNeeds[i] ?? ConsumerRules.Need(good, period, _population);
                long basis = _items[good.Item].BasePriceMinor;
                long ceiling = Portion(basis, limits.PricePercent);
                long? import = ConsumerImportPrice(good.Item, Tick);
                long localLimit = Living is {SharedMarket:true} && import!=null && _imports[good.Item].Remaining<need
                    ? ceiling : Math.Min(ceiling, import ?? long.MaxValue);
                var offers = new List<GoodsOffer>();
                long expensive = 0;
                foreach (var shelf in shelves[good.Item])
                {
                    a.Offered[index]++;
                    long units = ListingFor(shelf, 0).Units;
                    if (units <= 0) { a.Empty++; continue; }
                    a.Stocked[index]++;
                    asks[i] = Math.Min(shelf.Price, asks[i] ?? long.MaxValue);
                    if (shelf.Price > localLimit)
                    {
                        a.PriceRejected++;
                        expensive += Math.Min(units, need);
                        continue;
                    }
                    a.PriceSum[index] += shelf.Price;
                    a.Listed[index]++;
                    if (a.Low[index] == 0 || a.Low[index] > shelf.Price) a.Low[index] = shelf.Price;
                    a.High[index] = Math.Max(a.High[index], shelf.Price);
                    offers.Add(new(shelf, units, index));
                }

                var random = new DeterministicRandom(unchecked(_config.Seed ^ ((ulong)Tick * 0x9E3779B97F4A7C15UL)
                    ^ (0xB45E7100UL + (uint)index)));
                long local = 0, cost = 0, deals = 0, left = need;
                long batch = (need + 31) / 32;
                // При низком доходе первый неделимый хлеб приоритетнее десерта.
                // Для остального спроса сохраняются отдельные бюджеты.
                long Funds() => town.Facts == null && k == 0 && left == need ? AvailableFor(town, k) : town.Wallet[k];
                long Affordable(long price) => town.Facts == null && k == 0 && left == need && town.Wallet[k] < price
                    ? Math.Min(1, Funds() / price) : town.Wallet[k] / price;
                while (left > 0)
                {
                    var choices = offers.Where(o => o.Left > 0 && o.Shelf.Price <= Funds()).ToArray();
                    if (choices.Length == 0) break;
                    var prices = choices.Select(o => o.Shelf.Price).ToArray();
                    var seller = choices.Length == 1 ? choices[0] : choices[SellerChoice.DrawConsumer(prices, random.Next())];
                    long price = seller.Shelf.Price;
                    long units = Math.Min(Math.Min(seller.Left, left), Affordable(price));
                    if (choices.Length > 1) units = Math.Min(units, batch);
                    PayForGoods(town, seller, k, units, units, false);
                    local += units;
                    cost += units * price;
                    deals++;
                    left -= units;
                    RecordCompetition(a, prices, price, units, seller.Left == 0 && left > 0);
                }

                long lack = Math.Max(0, left - offers.Sum(o => Math.Min(left, o.Left)));
                long costly = Math.Min(lack, expensive);
                if (town.Facts != null && left > 0)
                {
                    if (lack > costly)
                        Emit("ConsumerLocalGap",item:good.Item,quantity:lack-costly,reason:!shelves.Contains(good.Item)
                            ? "NoLocalOffer" : local > 0 ? "Volume" : "OfferUnavailable");
                    if (costly > 0) Emit("ConsumerLocalGap",item:good.Item,quantity:costly,reason:"Price");
                }
                int wait = market.Windows?.For(good.Item) ?? 0;
                if (left > 0 && wait > 0)
                {
                    // Бронь распределяем после всех немедленных местных покупок.
                    rows[i] = new(good.Item, need, checked(need * basis), local, cost, deals,
                        NoLocalStock: lack-costly, LocalTooDear: costly, Pending: left);
                    active.Add(new(_nextId++, i, good.Item, left, left, 0, localLimit, Tick, Tick+wait));
                    continue;
                }
                ObserveLocal("regular",good.Item,left,localLimit,Funds());
                long imported = 0, paid = 0;
                if (left > 0 && import is { } priceAtDoor && priceAtDoor <= ceiling)
                {
                    imported = HouseholdStock(good.Item,Math.Min(left, Affordable(priceAtDoor)));
                    if (imported > 0)
                    {
                        ImportForResidents(town, good.Item, k, imported, priceAtDoor);
                        paid = checked(imported * priceAtDoor);
                        left -= imported;
                    }
                }
                // Единственная конечная причина на упаковку. Наличие доступного
                // канала при пустом кошельке не считается дефицитом предложения.
                long money = import <= ceiling ? left : left - lack;
                if (Living is {SharedMarket:true} && import<=ceiling && _imports[good.Item].Remaining==0)
                    money=Math.Max(0,left-Affordable(import.Value));
                long dear = import > ceiling ? lack : Math.Min(costly, left - money);
                long absent = left - money - dear;
                if (town.Facts != null && left > 0)
                {
                    if (money > 0) Emit("ConsumerMiss",item:good.Item,quantity:money,reason:"NoBudget");
                    if (dear > 0) Emit("ConsumerMiss",item:good.Item,quantity:dear,reason:"Price");
                    if (absent > 0) Emit("ConsumerMiss",item:good.Item,quantity:absent,reason:"NoStock");
                }
                a.Misses[k * 7 + 3] += money;
                a.Misses[k * 7 + 2] += dear;
                a.Misses[k * 7 + (shelves.Contains(good.Item) ? 1 : 0)] += absent;
                rows[i] = new(good.Item, need, checked(need * basis), local, cost, deals, imported, paid,
                    imported > 0 ? 1 : 0, lack - costly, costly, absent, dear, money);
            }
        }
        var open = FundOrders(town, rows, active);
        var state = town.Consumers!;
        var current = new ConsumerPeriod(Tick, [..rows], [..asks]);
        town.Consumers = new([..state.Totals.Zip(rows, (a,b) => a.Add(b))],
            [..state.Recent.Append(current).TakeLast(market.WindowPeriods)]) { Active = open };
        WatchConsumerShelves(open);
        PublishConsumption(town.Consumers);
        if (Policy is {} policy && Tick % policy.DurablePeriod == 0)
            ShopFromSavings(town,policy,limits,shelves);
    }

    private static void RecordCompetition(LivingAccounts a, long[] prices, long price, long units, bool exhausted)
    {
        if (prices.Length == 1) { a.Sole += units; return; }
        long min = prices.Min();
        a.Contested += units;
        a.Sellers += units * prices.Length;
        a.Premium += (price - min) * units;
        if (price == min) a.Cheapest += units;
        if (prices.Count(p => p == min) > 1) a.Tied += units;
        if (price == min && exhausted) a.SoldOut++;
        if (prices.Length != 2) return;
        int band = PremiumBand(min, prices.Max());
        a.Pairs[band] += units;
        if (price > min) a.Dear[band] += units;
    }

    private void CheckConsumerHistory(CommunityData town, bool restoring)
    {
        if (town.Consumers is not { } state)
        {
            if (EconomyRules.Industry?.City?.Consumer != null) throw new InvalidOperationException("MissingConsumerHistory");
            return;
        }
        var rules = EconomyRules.Industry!.City!.Consumer ?? throw new InvalidOperationException("UnexpectedConsumption");
        var a = town.Living!;
        if (state.Totals.Length != rules.Basket.Length || state.Totals.Sum(f => f.Demand) != a.Needs.Sum() ||
            state.Totals.Sum(f => f.LocalUnits) != a.Units.Sum() || state.Totals.Sum(f => f.LocalMinor) != a.Cost.Sum() ||
            state.Totals.Sum(f => f.Unmet) != a.Misses.Sum() || state.Totals.Any(f => !f.Balanced()))
            throw new InvalidOperationException("Unbalanced consumer history");
        if (!restoring) return;
        RestoreOrders(town, state, rules);
        long interval = EconomyRules.CityDemand!.PeriodTicks;
        long through = Tick / interval * interval;
        if (state.Recent.Length != Math.Min(rules.WindowPeriods, Tick / interval))
            throw new CheckpointException("InvalidConsumerWindow");
        for (int n = 0; n < state.Recent.Length; n++)
        {
            var p = state.Recent[n];
            if (p.Tick != through - (state.Recent.Length - 1 - n) * interval ||
                p.Items.Length != rules.Basket.Length || p.LocalAsks.Length != p.Items.Length ||
                p.LocalAsks.Any(x => x <= 0) || p.Items.Where((x,i) => x.Item != rules.Basket[i].Item || !x.Balanced()).Any())
                throw new CheckpointException("InvalidConsumerWindow");
        }
        var receipts = _events.Where(e => e.Type is "ConsumerImport" or "ResidentPurchase").ToLookup(e => e.ItemId);
        for (int i = 0; i < state.Totals.Length; i++)
        {
            var row = state.Totals[i];
            var imports = receipts[row.Item].Where(e => e.Type == "ConsumerImport").ToArray();
            var local = receipts[row.Item].Where(e => e.Type == "ResidentPurchase").ToArray();
            if (row.Item != rules.Basket[i].Item || row.DemandMinor != checked(row.Demand * _items[row.Item].BasePriceMinor) ||
                imports.Length != row.ImportDeals || imports.Sum(e => e.AmountMinor) != row.ImportMinor ||
                imports.Sum(e => e.Quantity) != row.ImportUnits || local.Length != row.LocalDeals ||
                local.Sum(e => e.AmountMinor) != row.LocalMinor || local.Sum(e => e.Quantity) != row.LocalUnits ||
                imports.Any(e => e.Quantity <= 0 || e.Tick % interval != (rules.Windows?.For(row.Item) ?? 0) % interval ||
                    e.AmountMinor != checked(ConsumerImportPrice(row.Item, e.Tick) * e.Quantity)))
                throw new CheckpointException("InvalidConsumerReceipts");
        }
        if (!_economy.Entries("ConsumerImport").Select(e => (e.Tick,e.AmountMinor,e.DebitAccount,e.CreditAccount))
            .SequenceEqual(_events.Where(e => e.Type == "ConsumerImport").Select(e => (e.Tick,e.AmountMinor,_wages,0L))))
            throw new CheckpointException("InvalidConsumerLedger");
        PublishConsumption(state);
    }
}

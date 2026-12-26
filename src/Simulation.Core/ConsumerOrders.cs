using System.Collections.Immutable;

namespace Simulation.Core;

public sealed record OrderWindows(int Staples = 20, int Fresh = 25, int Household = 50,
    int Building = 75, int Durable = 100)
{
    public int For(string item) => item switch
    {
        "bread" => Staples,
        "milk" or "cheese" or "cream" or "curd" or "pastry" => Fresh,
        "furniture" or "electronics" => Durable,
        "cement" or "plank" or "wood" or "glass" or "window" => Building,
        _ => Household
    };

    internal void Validate(int period)
    {
        if (new[] { Staples, Fresh, Household, Building, Durable }.Any(t => t < 0 || t > period))
            throw new ArgumentException("Ожидание покупки должно укладываться в бюджетный период");
    }
}

public sealed record ConsumerOrder(long Id, int Index, string Item, long Initial, long Remaining, long ReservedMinor,
    long Ceiling, long Created, long Expires)
{
    public long Payable => Math.Min(Remaining, ReservedMinor / Ceiling);
}

public sealed partial class SimulationEngine
{
    // Производный индекс. Уведомления приходят только при фиксации транзакции.
    private readonly HashSet<long> _consumerInputs = [];
    // После фазы заявок полка может измениться ещё в этом же тике.
    // Для повторяемости перераспределения сохраняем сигнал до следующей обработки.
    private bool _legacyShelfChanged;
    private bool ConsumerShelfChanged
    {
        get => _town?.Facts?.RecheckOrders ?? _legacyShelfChanged;
        set
        {
            if (_town?.Facts is {} facts)
                facts.RecheckOrders = value && _town.Consumers is { Active.IsDefaultOrEmpty: false };
            else _legacyShelfChanged = value;
        }
    }
    private long _nextConsumerDeadline = long.MaxValue;

    private void WatchConsumerShelves(ImmutableArray<ConsumerOrder> orders, bool recheck = false)
    {
        _consumerInputs.Clear();
        ConsumerShelfChanged = recheck;
        _nextConsumerDeadline = long.MaxValue;
        _economy.StockChanged = null;
        if (orders.IsDefaultOrEmpty) return;
        _nextConsumerDeadline = orders.Min(x => x.Expires);
        foreach (var shelf in _shelves.Values)
            if (shelf.Open && orders.Any(x => x.Item == shelf.Item))
                _consumerInputs.Add(_buildings[shelf.Shop].Input);
        _economy.StockChanged = id => ConsumerShelfChanged |= _consumerInputs.Contains(id);
    }

    private static int ConsumerCategory(string item) => ConsumerRules.Items.Single(x => x.Item == item).Category;

    private ImmutableArray<ConsumerOrder> FundOrders(CommunityData town, ConsumerFlow[] rows, List<ConsumerOrder> active)
    {
        if (active.Count == 0) return default;
        // Средства уже удержаны BasketHold. Внутри него одна сотая относится максимум к одной заявке.
        var available = (long[])town.Wallet.Clone();
        var result = ImmutableArray.CreateBuilder<ConsumerOrder>();
        var reservations = new long[active.Count];
        // Сначала каждая группа сохраняет свою долю. Остатки от всех групп
        // переходят к неудовлетворённым заявкам в порядке базовых потребностей.
        for (int i = 0; i < active.Count; i++)
        {
            var order = active[i];
            int k = ConsumerCategory(order.Item);
            reservations[i] = Math.Min(checked(order.Remaining * Math.Min(available[k],order.Ceiling)),available[k]);
            available[k] -= reservations[i];
        }
        for (int i = 0; i < active.Count; i++)
        {
            var raw = active[i];
            int k = ConsumerCategory(raw.Item);
            long held = reservations[i];
            if (town.Facts != null)
                held += Reassign(town, available, k, raw.Remaining * raw.Ceiling - held);
            long ceiling = Math.Min(held, raw.Ceiling);
            Emit("ConsumerOrderOpened", entity:raw.Id, item:raw.Item, quantity:raw.Initial, money:held);
            if (held == 0)
            {
                ObserveLocal("regular",raw.Item,raw.Remaining,raw.Ceiling,0,raw.Id);
                var row = rows[raw.Index];
                rows[raw.Index] = row with { Pending = 0, NoMoney = raw.Remaining };
                town.Living!.Misses[k*7+3] += raw.Remaining;
                Emit("ConsumerOrderClosed", entity:raw.Id, item:raw.Item, quantity:raw.Remaining,
                    reason:town.Facts != null && _economy.Accounts[_wages].Balance == 0 ? "NoMoney" : "NoBudget");
                continue;
            }
            result.Add(raw with { ReservedMinor = held, Ceiling = ceiling });
            Emit("ConsumerOrderFunded", entity:raw.Id, item:raw.Item, quantity:Math.Min(held/ceiling,raw.Initial), money:ceiling);
        }
        return result.ToImmutable();
    }

    internal static long Reassign(CommunityData town, long[] surplus, int target, long needed)
    {
        long moved = 0;
        for (int k = 0; k < surplus.Length && moved < needed; k++)
        {
            long amount = Math.Min(surplus[k], needed-moved);
            surplus[k] -= amount;
            town.Wallet[k] -= amount;
            town.Wallet[target] += amount;
            moved += amount;
        }
        return moved;
    }

    private void ServeConsumerOrders()
    {
        if (_town is not { Consumers: {} history } town || history.Active.IsDefaultOrEmpty ||
            !ConsumerShelfChanged && Tick < _nextConsumerDeadline) return;
        var active = ImmutableArray.CreateBuilder<ConsumerOrder>();
        var recent = history.Recent[^1];
        var shelves = SortedShelves().Where(s => s.Open).ToLookup(s => s.Item);
        var totals = history.Totals;
        var items = recent.Items;
        var surplus = (long[])town.Wallet.Clone();
        foreach (var reserved in history.Active) surplus[ConsumerCategory(reserved.Item)] -= reserved.ReservedMinor;
        foreach (var order in history.Active)
        {
            int i = order.Index;
            int k = ConsumerCategory(order.Item);
            int index = Array.FindIndex(ConsumerRules.Items, x => x.Item == order.Item);
            long left = order.Remaining, held = order.ReservedMinor, local = 0, cost = 0, deals = 0;
            long? door = ConsumerImportPrice(order.Item, Tick);
            long ceiling = order.Ceiling;
            if (town.Facts != null)
            {
                long cap = Portion(_items[order.Item].BasePriceMinor,EconomyRules.CityDemand!.PricePercent);
                held += Reassign(town,surplus,k,Math.Max(0,left*cap-held));
                ceiling = Math.Min(cap,held);
            }
            long limit = Living is {SharedMarket:true} && door!=null && _imports[order.Item].Remaining<left
                ? ceiling : Math.Min(door ?? long.MaxValue, ceiling);
            var offers = shelves[order.Item].Select(x => new GoodsOffer(x, ListingFor(x,0).Units,index))
                .Where(x => x.Left > 0).ToArray();
            var random = new DeterministicRandom(unchecked(_config.Seed ^ (ulong)order.Id ^ (ulong)Tick*0x9E3779B97F4A7C15UL));
            while (left > 0)
            {
                var choices = offers.Where(x => x.Left > 0 && x.Shelf.Price <= Math.Min(held,limit)).ToArray();
                if (choices.Length == 0) break;
                var prices = choices.Select(x => x.Shelf.Price).ToArray();
                var seller = choices.Length == 1 ? choices[0] : choices[SellerChoice.DrawConsumer(prices,random.Next())];
                long price = seller.Shelf.Price;
                long units = Math.Min(Math.Min(left, seller.Left), held/price);
                if (choices.Length > 1) units = Math.Min(units, (order.Initial+31)/32);
                PayForGoods(town,seller,k,units,units,false);
                RecordCompetition(town.Living!,prices,price,units,seller.Left == 0 && left > units);
                left -= units;
                held -= price*units;
                local += units;
                cost += price*units;
                deals++;
                Emit("ConsumerOrderFilled", entity:order.Id, item:order.Item, quantity:units, money:price*units);
            }
            bool close = left == 0 || Tick >= order.Expires || held == 0;
            if (!close) active.Add(order with { Remaining = left, ReservedMinor = held, Ceiling = ceiling });
            if (!close && local == 0 && held == order.ReservedMinor && ceiling == order.Ceiling) continue;
            long imported = 0, paid = 0, money = 0, dear = 0, absent = 0;
            if (close)
            {
                ObserveLocal("regular",order.Item,left,Math.Min(door ?? long.MaxValue,
                    Portion(_items[order.Item].BasePriceMinor,EconomyRules.CityDemand!.PricePercent)),held,order.Id);
                if (town.Facts != null && left > 0 && Tick >= order.Expires)
                    Emit("ConsumerDeadline",entity:order.Id,item:order.Item,quantity:left,reason:"Time");
                if (left > 0 && Tick >= order.Expires && door is {} price && price <= ceiling)
                {
                    imported = HouseholdStock(order.Item,Math.Min(left,held/price));
                    if (imported > 0)
                    {
                        ImportForResidents(town,order.Item,k,imported,price);
                        left -= imported;
                        paid = imported*price;
                        Emit("ConsumerOrderImported",entity:order.Id,item:order.Item,quantity:imported,money:paid);
                    }
                }
                long priceLimit = town.Facts == null ? ceiling :
                    Portion(_items[order.Item].BasePriceMinor,EconomyRules.CityDemand!.PricePercent);
                if (Living is {SharedMarket:true} && door<=priceLimit && _imports[order.Item].Remaining==0)
                {
                    absent=Math.Min(left,(held-paid)/door.Value);
                    money=left-absent;
                }
                else if (door <= priceLimit || held == paid || offers.Any(o => o.Left > 0 && o.Shelf.Price <= limit))
                    money = left;
                else if (door > priceLimit || offers.Any(o => o.Left > 0)) dear = left;
                else absent = left;
                surplus[k] += held-paid;
                var misses = town.Living!.Misses;
                misses[k*7+3] += money;
                misses[k*7+2] += dear;
                misses[k*7+(shelves.Contains(order.Item) ? 1 : 0)] += absent;
                string reason = left == 0 ? imported > 0 ? "Imported" : "Filled" :
                    money > 0 ? "NoBudget" : dear > 0 ? "Price" : "NoStock";
                if (town.Facts != null && left > 0)
                {
                    if (money > 0) reason = _economy.Accounts[_wages].Balance == 0 ? "NoMoney" : "NoBudget";
                    else if (absent > 0) reason = !shelves.Contains(order.Item)
                        ? "NoLocalOffer" : offers.Length == 0 ? "OfferUnavailable" : "NoStock";
                }
                Emit("ConsumerOrderClosed", entity:order.Id,item:order.Item,quantity:left,reason:reason);
            }
            long stock = Math.Min(local,items[i].NoLocalStock);
            long costly = Math.Min(local-stock,items[i].LocalTooDear);
            var change = new ConsumerFlow(order.Item, LocalUnits:local, LocalMinor:cost, LocalDeals:deals,
                ImportUnits:imported, ImportMinor:paid, ImportDeals:imported > 0 ? 1 : 0,
                NoLocalStock:-stock, LocalTooDear:-costly, NoStock:absent, TooDear:dear, NoMoney:money,
                Pending:close ? -order.Remaining : -local);
            items = items.SetItem(i,items[i].Add(change));
            totals = totals.SetItem(i,totals[i].Add(change));
        }
        var open = active.ToImmutable();
        WatchConsumerShelves(open);
        if (items == recent.Items) return;
        town.Consumers = new(totals,history.Recent.SetItem(history.Recent.Length-1,recent with { Items = items }))
            { Active = open };
        PublishConsumption(town.Consumers);
    }

    private void RestoreOrders(CommunityData town, ConsumerHistory state, ConsumerRules market)
    {
        var orders = state.Active.IsDefault ? [] : state.Active;
        if (orders.Length > market.Basket.Length || orders.Select(x => x.Item).Distinct().Count() != orders.Length ||
            orders.Any(x => market.Windows == null || state.Recent.IsDefaultOrEmpty ||
                x.Index < 0 || x.Index >= market.Basket.Length || x.Item != market.Basket[x.Index].Item ||
                x.Created != state.Recent[^1].Tick || x.Id <= 0 || x.Id >= _nextId ||
                x.Expires <= Tick || x.Expires != x.Created+market.Windows.For(x.Item) ||
                x.Remaining <= 0 || x.Initial < x.Remaining || x.Initial > state.Recent[^1].Items[x.Index].Demand ||
                x.Ceiling <= 0 || x.Ceiling > Portion(_items[x.Item].BasePriceMinor,EconomyRules.CityDemand!.PricePercent) ||
                x.ReservedMinor <= 0 || x.ReservedMinor > checked(x.Ceiling*x.Initial)) ||
            orders.GroupBy(x => ConsumerCategory(x.Item)).Any(g => g.Sum(x => x.ReservedMinor) > town.Wallet[g.Key]) ||
            state.Totals.Any(t => t.Pending != orders.Where(x => x.Item == t.Item).Sum(x => x.Remaining)) ||
            state.Recent.Any(p => p.Items.Any(t => t.Pending != orders.Where(x => x.Item == t.Item && x.Created == p.Tick).Sum(x => x.Remaining))))
            throw new CheckpointException("InvalidConsumerOrders");
        WatchConsumerShelves(state.Active, town.Facts?.RecheckOrders ?? true);
    }
}

using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simulation.Core;

// Число целых упаковок на сто жителей в период покупки.
// Интервал задаётся в потребительских периодах города.
public sealed record HouseholdGood(string Item, int UnitsPerHundred, int Interval = 1);
public sealed record ConsumerRules(ImmutableArray<HouseholdGood> Basket, int WindowPeriods, bool Imports = true)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OrderWindows? Windows { get; init; }

    internal static readonly (string Item, int Category)[] Items =
        [.. LivingCityRules.Goods.Select(x => (x.Item, x.Category)), ("milk", 1)];

    internal void Validate()
    {
        if (WindowPeriods is < 1 or > 32 || Basket.IsDefaultOrEmpty ||
            Basket.Any(g => g is null || g.UnitsPerHundred is < 1 or > 1000 || g.Interval is < 1 or > 1000 ||
                            !Items.Any(x => x.Item == g.Item)) ||
            Basket.Select(g => g.Item).Distinct(StringComparer.Ordinal).Count() != Basket.Length)
            throw new ArgumentException("Некорректная потребительская корзина");
    }

    internal static long Need(HouseholdGood good, long period, long population)
    {
        if (period == 0 || period % good.Interval != 0) return 0;
        return checked((population * good.UnitsPerHundred + 99) / 100);
    }
}

// Отсутствие и дороговизна местного товара могут закончиться покупкой в столице.
// Три последние причины относятся только к оставшейся неудовлетворённой потребности.
public sealed record ConsumerFlow(string Item, long Demand = 0, long DemandMinor = 0,
    long LocalUnits = 0, long LocalMinor = 0, long LocalDeals = 0,
    long ImportUnits = 0, long ImportMinor = 0, long ImportDeals = 0,
    long NoLocalStock = 0, long LocalTooDear = 0, long NoStock = 0, long TooDear = 0, long NoMoney = 0,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Pending = 0)
{
    [JsonIgnore] public long Unmet => checked(NoStock + TooDear + NoMoney);
    internal ConsumerFlow Add(ConsumerFlow b)
    {
        if (Item != b.Item) throw new InvalidOperationException("ConsumerItemMismatch");
        checked
        {
            return new(Item, Demand + b.Demand, DemandMinor + b.DemandMinor,
                LocalUnits + b.LocalUnits, LocalMinor + b.LocalMinor, LocalDeals + b.LocalDeals,
                ImportUnits + b.ImportUnits, ImportMinor + b.ImportMinor, ImportDeals + b.ImportDeals,
                NoLocalStock + b.NoLocalStock, LocalTooDear + b.LocalTooDear,
                NoStock + b.NoStock, TooDear + b.TooDear, NoMoney + b.NoMoney, Pending + b.Pending);
        }
    }

    internal bool Balanced() =>
        Pending >= 0 && Demand == checked(LocalUnits + ImportUnits + Unmet + Pending) &&
        Demand >= 0 && DemandMinor >= 0 && LocalUnits >= 0 && LocalDeals >= 0 && LocalDeals <= LocalUnits &&
        LocalMinor >= LocalUnits && (LocalUnits == 0) == (LocalMinor == 0) && (LocalUnits == 0) == (LocalDeals == 0) &&
        ImportUnits >= 0 && ImportDeals >= 0 && ImportDeals <= ImportUnits && ImportMinor >= ImportUnits &&
        (ImportUnits == 0) == (ImportMinor == 0) && (ImportUnits == 0) == (ImportDeals == 0) &&
        NoLocalStock >= 0 && LocalTooDear >= 0 && NoStock >= 0 && TooDear >= 0 && NoMoney >= 0 &&
        checked(NoLocalStock + LocalTooDear) <= Demand - LocalUnits;
}

public sealed record ConsumerPeriod(long Tick, ImmutableArray<ConsumerFlow> Items, ImmutableArray<long?> LocalAsks);
public sealed record ConsumerHistory(ImmutableArray<ConsumerFlow> Totals, ImmutableArray<ConsumerPeriod> Recent)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<ConsumerOrder> Active { get; init; }

    internal static ConsumerHistory Empty(ConsumerRules rules) =>
        new([..rules.Basket.Select(x => new ConsumerFlow(x.Item))], []);
    [JsonIgnore] public long Imported => Totals.Sum(x => x.ImportUnits);
    [JsonIgnore] public long ImportMinor => Totals.Sum(x => x.ImportMinor);
}

public sealed record ConsumerSignal(long ThroughTick, int Periods, ConsumerFlow Sales, long DemandChange,
    long? LocalAskMinor, long? MeanLocalMinor, long? MeanImportMinor, long? LocalBasisPoints,
    long? ImportBasisPoints, long Unmet);

public sealed partial class SimulationEngine
{
    private ImmutableArray<ConsumerSignal> _consumerSignals;
    private ImmutableArray<CityOrder> _consumerOrders;

    private void PublishConsumption(ConsumerHistory history)
    {
        _consumerSignals = [];
        _consumerOrders = [];
        if (history.Recent.Length == 0) return;
        var signals = ImmutableArray.CreateBuilder<ConsumerSignal>();
        var orders = ImmutableArray.CreateBuilder<CityOrder>();
        var last = history.Recent[^1];
        for (int i = 0; i < history.Totals.Length; i++)
        {
            var sum = new ConsumerFlow(history.Totals[i].Item);
            foreach (var period in history.Recent) sum = sum.Add(period.Items[i]);
            long change = last.Items[i].Demand - history.Recent[0].Items[i].Demand;
            long? Share(long units) => sum.Demand == 0 ? null : checked((long)((Int128)units * 10000 / sum.Demand));
            signals.Add(new(last.Tick, history.Recent.Length, sum, change, last.LocalAsks[i],
                sum.LocalUnits > 0 ? sum.LocalMinor / sum.LocalUnits : null,
                sum.ImportUnits > 0 ? sum.ImportMinor / sum.ImportUnits : null,
                Share(sum.LocalUnits), Share(sum.ImportUnits), sum.Unmet));
            // Оценка сбыта для прежней ShopPolicy по оплаченным покупкам за окно.
            // Это ориентир, а не заказ или обещание будущей выручки.
            long paid = sum.LocalUnits + sum.ImportUnits;
            if (paid > 0)
                orders.Add(new(sum.Item, (paid + history.Recent.Length - 1) / history.Recent.Length,
                    sum.ImportUnits > 0 ? sum.ImportMinor / sum.ImportUnits : sum.LocalMinor / sum.LocalUnits, false));
        }
        _consumerSignals = signals.ToImmutable();
        _consumerOrders = orders.ToImmutable();
    }

    private long[] RenewConsumerBudget(CommunityData town, IndustrialRules industry, CityDemandRules rules,
        long earned, long funded, ConsumerRules market)
    {
        var a = town.Living!;
        var allocation = industry.City!.Allocation(funded, industry);
        if (town.Facts is {} funds) funds.PreviousSavings = a.Savings;
        a.Savings = earned - funded;
        long period = Tick / rules.PeriodTicks;
        var demand = new long[LivingCityRules.Groups];
        for (int i = 0; i < market.Basket.Length; i++)
        {
            var good = market.Basket[i];
            int k = ConsumerCategory(good.Item);
            if (town.Facts is not {} state) demand[k] += ConsumerRules.Need(good, period, _population);
            else
            {
                long n = state.QuotaCarry[i];
                if (period > 0 && period % good.Interval == 0) n += _population * good.UnitsPerHundred;
                demand[k] += state.CurrentNeeds[i] = n / 100;
                state.QuotaCarry[i] = n % 100;
            }
        }
        a.FoodNeed += demand[0] + demand[1] + demand[2];
        for (int k = 0; k < demand.Length; k++)
        {
            town.Unmet[k] += town.Demand[k];
            town.Demand[k] = demand[k];
            a.Needs[k] += demand[k];
            long added = allocation[k] - a.Allocated[k];
            a.Allocated[k] = allocation[k];
            long available = checked(town.Wallet[k] + added);
            long price = ConsumerRules.Items.Where(x => x.Category == k)
                .Select(x => _items[x.Item].BasePriceMinor).DefaultIfEmpty().Max();
            // Лимит сверх цены одной упаковки или нескольких начислений высвобождается.
            long cap = Math.Max(Portion(price, rules.PricePercent),
                checked(added * (k < 3 ? industry.FoodCarry : industry.DurableCarry)));
            town.Wallet[k] = Math.Min(available, cap);
            town.Expired += available - town.Wallet[k];
        }
        if (town.Facts != null) a.Savings += town.Expired - town.Facts.DurablePaid;
        return demand;
    }

    private long? ConsumerImportPrice(string item, long tick)
    {
        if (EconomyRules.Industry?.City?.Consumer is not { Imports: true } ||
            Content?.Imports.FirstOrDefault(x => x.ItemId == item) is not { } supply ||
            ImportCycle(supply, tick).Closed) return null;
        long terminal = ImportPrice(supply, tick);
        return checked((long)(((Int128)terminal * (100 + EconomyRules.Industry.LogisticsPercent) + 99) / 100));
    }

    private long HouseholdStock(string item,long desired) => Living is {SharedMarket:true}
        ? Math.Min(desired,_imports[item].Remaining) : desired;

    private void WithdrawHouseholdStock(string item,long quantity)
    {
        if (Living is not {SharedMarket:true}) return;
        var stock=_imports[item];
        if (quantity<=0 || quantity>stock.Remaining) throw new InvalidOperationException("Insufficient import stock");
        _imports[item]=stock with {Remaining=stock.Remaining-quantity};
    }

    private void ImportForResidents(CommunityData t, string item, int category, long units, long price)
    {
        long amount = checked(units * price);
        var tx = _economy.Begin(Tick);
        tx.DebitExternal(_wages, amount, "ConsumerImport", BasketHold);
        tx.Commit();
        WithdrawHouseholdStock(item,units);
        ChargeResidents(t, category, amount, units);
        // Потребление у внешнего продавца. Нет оприходования на чей-либо склад.
        Emit("ConsumerImport", item:item, quantity:units, money:amount);
    }

    private void ChargeResidents(CommunityData t, int k, long amount, long units)
    {
        long basic = Math.Min(t.Wallet[k], amount);
        t.Wallet[k] -= basic;
        if (amount > basic)
        {
            if (k != 0) throw new InvalidOperationException("ConsumerWalletExceeded");
            long dessert = Math.Min(t.Wallet[2], amount - basic);
            t.Wallet[2] -= dessert;
            t.Wallet[1] -= amount - basic - dessert;
        }
        t.Spend[k] += amount;
        t.Demand[k] -= units;
        t.Living!.Covered[k] += units;
        var b = _basket!;
        _basket = b with { Paid = checked(b.Paid + amount), ResidentConsumed = checked(b.ResidentConsumed + units),
            Unmet = b.Unmet - units };
    }
}

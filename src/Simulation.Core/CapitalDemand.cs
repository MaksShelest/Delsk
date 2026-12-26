using System.Collections.Immutable;

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private DeterministicRandom? _demandRandom;
    private int _commonPhase;
    private ImmutableArray<CommodityCycle> _commodityCycles = [];
    private ImmutableArray<FlowView> _demandBaseline = [];
    private readonly List<DemandPeriodView> _demandPeriods = [];
    private ImmutableArray<MarketPricePoint> PublicCapitalPrices(bool history) => [.. _demandPeriods
        .TakeLast(history ? 16 : 1).SelectMany(p => p.Goods.Select(g => new MarketPricePoint(g.ItemId, g.UnitPriceMinor, p.Tick)))];
    private ImmutableArray<FlowView> CurrentFlows() => [.. _flows.Values.OrderBy(f => f.Id, StringComparer.Ordinal)
        .Select(f => new FlowView(f.Id, f.Initial, f.Harvested, f.RecipeInput, f.Produced, f.Exported, f.ConstructionInput,f.Lost,f.ConstructionRecovered,ImportQuantity(f.Id),f.ProvincialSupplied,f.FinalUse))];
    private static long Physical(FlowView f) => checked(f.Initial + f.Imported + f.ProvincialSupplied + f.Harvested + f.Produced - f.RecipeInput - f.FinalUse - f.ConstructionInput - f.Exported-f.Lost+f.ConstructionRecovered);
    private void InitializeCapitalDemand()
    {
        if (_config.CapitalDemand is not { } settings) return;
        _demandRandom = new(unchecked(_config.Seed ^ 0xD3A4AD18UL));
        _commonPhase = _demandRandom.Index(settings.CommonWaveTicks);
        _commodityCycles = [.. _items.Keys.Order(StringComparer.Ordinal).Select(item =>
            new CommodityCycle(item, _demandRandom.Index(settings.ItemWaveTicks), _demandRandom.Index(settings.ItemWaveTicks)))];
        _demandBaseline = CurrentFlows(); PublishCapitalDemand();
    }
    private static int Wave(long tick, int period, int phase, int minimum, int maximum)
    {
        long position = (tick + phase) % period;
        return minimum + (int)(Math.Min(position, period - position) * 2L * (maximum - minimum) / period);
    }
    private long MarketPrice(ItemDefinition item, long tick, DeterministicRandom random, CommodityCycle? known = null)
    {
        var settings = _config.CapitalDemand!;
        var cycle = known ?? _commodityCycles.Single(c => c.ItemId == item.Id);
        int common = Wave(tick, settings.CommonWaveTicks, _commonPhase, EconomyRules.CommonPriceMinimumBasisPoints, EconomyRules.CommonPriceMaximumBasisPoints);
        int commodity = Wave(tick, settings.ItemWaveTicks, cycle.PricePhase, EconomyRules.ItemPriceMinimumBasisPoints, EconomyRules.ItemPriceMaximumBasisPoints);
        int noise = EconomyRules.NoiseMinimumBasisPoints + random.Index(EconomyRules.NoiseMaximumBasisPoints - EconomyRules.NoiseMinimumBasisPoints + 1);
        long price = Math.Max(1, checked((long)((Int128)item.BasePriceMinor * common * commodity * noise * settings.PriceScaleBasisPoints / 10000000000000000L)));
        if(EconomyRules.Industry is {} rules)price=Math.Max(1,checked((long)((Int128)price*rules.Terms(item.Id).Bid/100)));
        if (Exchange?.Lines.Single(x=>x.Item==item.Id) is {Special: >0} special)
            price=checked((item.BasePriceMinor*special.Special+50)/100);
        if (Living is {Components:true} experiment)
            price=item.Id switch { "prochip"=>experiment.ProchipMinor, "drive"=>experiment.DriveMinor, _=>price };
        return LimitCapitalBid(item.Id, price);
    }
    private void AdvanceCapitalDemand()
    {
        if (_config.CapitalDemand is { } settings && Tick % settings.PeriodTicks == 0) PublishCapitalDemand();
    }

    private static long CapitalTarget(CapitalDemandSettings settings, long smoothed)
    {
        Int128 target = Int128.Max(settings.BootstrapBaseBudgetMinor, (Int128)smoothed * settings.DemandNumerator / settings.DemandDenominator);
        if (settings.Allocation is { } allocation)
            target = Int128.Min(target, (Int128)settings.BootstrapBaseBudgetMinor * allocation.MaximumBudgetMultiplier);
        return checked((long)target);
    }

    private long AllocateProductionDemand(DemandCommodityView[] goods, long[] quantities, long remaining,
        CapitalDemandAllocation allocation)
    {
        // Include two earlier periods so that intermittent batches also contribute to the order mix.
        var recent = _demandPeriods.TakeLast(2).ToArray();
        var available = goods.Select((good, index) => checked(good.Produced + recent.Sum(period => period.Goods[index].Produced))).ToArray();
        var values = goods.Select((good, index) => (Int128)available[index] * _items[good.ItemId].BasePriceMinor).ToArray();
        Int128 total = values.Aggregate(Int128.Zero, (sum, value) => sum + value);
        if (total == 0) return remaining;

        long budget = checked((long)((Int128)remaining * allocation.ProductionBudgetPercent / 100));
        for (int i = 0; i < goods.Length; i++)
        {
            long price = _items[goods[i].ItemId].BasePriceMinor;
            // Decimal-free proportional allocation. The budget and unit amount are both bounded.
            Int128 share = (Int128)budget * available[i] / total;
            long additional = checked((long)Int128.Min(available[i], share));
            quantities[i] = checked(quantities[i] + additional);
            remaining = checked(remaining - additional * price);
        }
        return remaining;
    }

    // Дорогая единица могла никогда не поместиться в среднюю долю и остаток округления.
    // Один лот конкурирует за прежний бюджет. Цена, срок и физическая сдача остаются общими.
    private long AllocateLot(DemandCommodityView[] goods, long[] quantities, long remaining, int percent)
    {
        if (percent == 0 || remaining == 0) return remaining;
        long target = (long)((Int128)remaining * percent / 100);
        long mean = remaining / goods.Length;
        int[] candidates = Enumerable.Range(0, goods.Length).Where(i =>
        {
            long cost = _items[goods[i].ItemId].BasePriceMinor;
            return quantities[i] == 0 && cost > mean && cost <= remaining;
        }).ToArray();
        if (candidates.Length == 0) return remaining;

        // Отдельный поток не сдвигает волны цен или случайность выборов.
        var random = new DeterministicRandom(unchecked(_config.Seed + (ulong)Tick * 0x9E3779B97F4A7C15UL));
        int index = candidates[random.Index(candidates.Length)];
        long price = _items[goods[index].ItemId].BasePriceMinor;
        // Для неделимого изделия дороже доли вероятность заказа ограничена отношением доли к цене.
        if (price > target && (Int128)random.Next() * price >= (Int128)target << 64) return remaining;
        long units = Math.Max(1, target / price);
        quantities[index] = units;
        return remaining - units * price;
    }

    private void PublishCapitalDemand()
    {
        var settings = _config.CapitalDemand!;
        var flows = CurrentFlows(); var previous = _demandPeriods.LastOrDefault();
        var metrics = flows.Select(f => {
            var old = _demandBaseline.Single(o => o.ItemId == f.ItemId);
            return new DemandCommodityView(f.ItemId, f.Harvested - old.Harvested, f.Produced - old.Produced,
                checked(f.FinalUse - old.FinalUse + f.RecipeInput + f.ConstructionInput - old.RecipeInput - old.ConstructionInput),
                f.Exported - old.Exported, checked(Physical(f) - Physical(old)), 0, 0, f.Lost-old.Lost,f.ConstructionRecovered-old.ConstructionRecovered,f.Imported-old.Imported,f.ProvincialSupplied-old.ProvincialSupplied);
        }).ToArray();
        long gross = metrics.Aggregate(0L, (sum, m) => checked(sum + checked((m.Harvested + m.Produced) * _items[m.ItemId].BasePriceMinor)));
        long consumed = metrics.Aggregate(0L, (sum, m) => checked(sum + checked(m.Consumed * _items[m.ItemId].BasePriceMinor)));
        long stockChange = metrics.Aggregate(0L, (sum, m) => checked(sum + checked(m.StockChange * _items[m.ItemId].BasePriceMinor)));
        Int128 smoothNumerator = (Int128)(previous?.SmoothedOutputBaseMinor ?? 0) + gross + (previous?.SmoothingRemainder ?? 0);
        long smoothed = checked((long)(smoothNumerator / 2)); int carry = (int)(smoothNumerator % 2);
        ExportAllowance? cap=null;
        long target,spent;
        long[] quantities,prices;
        if (Exchange is {} exchange)
        {
            cap=BeginExchange(exchange);
            prices=metrics.Select(m=>MarketPrice(_items[m.ItemId],Tick,_demandRandom!)).ToArray();
            quantities=AllocateExchange(cap,Tick,metrics,prices,_demandPeriods);
            spent=metrics.Select((m,i)=>checked(quantities[i]*_items[m.ItemId].BasePriceMinor)).Sum();
            target=spent;
        }
        else
        {
        target = CapitalTarget(settings, smoothed);
        var raw = _config.ResourceNodes.Select(n => n.ItemId).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        quantities = metrics.Select(m => raw.Contains(m.ItemId) ? 1L : 0L).ToArray();
        if (settings.Allocation is { } basket)
        {
            var starter = StartingSpecializations.Directions.Select(d => d.OutputItem).ToHashSet(StringComparer.Ordinal);
            for (int i = 0; i < metrics.Length; i++)
                if (starter.Contains(metrics[i].ItemId))
                    quantities[i] = Math.Max(quantities[i], basket.StarterOrderQuantity);
        }
        long remaining = checked(target - metrics.Select((m, i) => checked(quantities[i] * _items[m.ItemId].BasePriceMinor)).Sum());
        if (settings.Allocation is { } allocation)
        {
            remaining = AllocateLot(metrics, quantities, remaining, allocation.LotPercent);
            remaining = AllocateProductionDemand(metrics, quantities, remaining, allocation);
        }
        long[] weights = metrics.Select(m => (long)Wave(Tick, settings.ItemWaveTicks,
            _commodityCycles.Single(c => c.ItemId == m.ItemId).DemandPhase, EconomyRules.DemandWeightMinimumBasisPoints, EconomyRules.DemandWeightMaximumBasisPoints)).ToArray();
        long totalWeight = weights.Sum();
        for (int i = 0; i < metrics.Length; i++)
            quantities[i] = checked(quantities[i] + (long)((Int128)remaining * weights[i] / totalWeight / _items[metrics[i].ItemId].BasePriceMinor));
        spent = metrics.Select((m, i) => checked(quantities[i] * _items[m.ItemId].BasePriceMinor)).Sum();
        long residual = checked(target - spent);
        // Allocate rounding residue deterministically, then fill with the cheapest unit.
        foreach (int i in Enumerable.Range(0, metrics.Length).OrderByDescending(i => (Int128)remaining * weights[i] % totalWeight).ThenBy(i => i))
        {
            long cost = _items[metrics[i].ItemId].BasePriceMinor;
            if (cost <= residual) { ++quantities[i]; residual -= cost; }
        }
        int cheapest = Enumerable.Range(0, metrics.Length).OrderBy(i => _items[metrics[i].ItemId].BasePriceMinor).ThenBy(i => i).First();
        quantities[cheapest] = checked(quantities[cheapest] + residual / _items[metrics[cheapest].ItemId].BasePriceMinor);
        spent = metrics.Select((m, i) => checked(quantities[i] * _items[m.ItemId].BasePriceMinor)).Sum();
        prices=metrics.Select(m=>MarketPrice(_items[m.ItemId],Tick,_demandRandom!)).ToArray();
        }
        var orders = new List<CapitalOffer>(); long next = _nextId, monetary = 0;
        for (int i = 0; i < metrics.Length; i++)
        {
            long price = prices[i];
            metrics[i] = metrics[i] with { DemandQuantity = quantities[i], UnitPriceMinor = price };
            if (quantities[i] == 0) continue;
            long id = next; next = checked(next + 1);
            var order = new CapitalOffer(new(id, metrics[i].ItemId, quantities[i], price, settings.Terminal), $"capital-offer:{id}")
                { CreatedTick = Tick, ExpiresAtTick = checked(Tick + settings.OrderTtlTicks) };
            monetary = checked(monetary + checked(quantities[i] * price)); orders.Add(order);
        }
        // Refunds from closed future contracts may already be available. Fund only the shortfall.
        long funding = Math.Max(0, checked(monetary - _economy.Accounts[_capital].Available));
        var tx = _economy.Begin(Tick);
        if (funding > 0) tx.CreditExternal(_capital, funding, "CapitalDemandBudget");
        foreach (var o in orders) tx.HoldMoney(_capital, o.BudgetHold, checked(o.Definition.Quantity * o.Definition.UnitPriceMinor));
        tx.Commit(); _nextId = next;
        foreach (var o in orders) _offers.Add(o.Definition.Id, o);
        _demandView = null;
        _demandPeriods.Add(new(Tick / settings.PeriodTicks, Tick, gross, consumed, stockChange, smoothed, carry,
            target, spent, monetary, funding, [.. metrics]) {Allowance=cap});
        _demandBaseline = flows;
        Emit("CapitalDemandPublished", quantity: Tick / settings.PeriodTicks, money: funding);
    }
    private void ExpireCapitalOrders()
    {
        foreach (var o in CurrentOrders().Where(o => o.ExpiresAtTick == Tick && o.Remaining > 0))
        {
            if (o.Requests.Count + o.SupplyRequests.Count != 0) throw new InvalidOperationException("Capital window survived expiry");
            long budget = checked(o.Remaining * o.Definition.UnitPriceMinor);
            var tx = _economy.Begin(Tick); tx.ReleaseMoney(_capital, o.BudgetHold);
            tx.DebitExternal(_capital, budget, "CapitalDemandRetired"); tx.Commit();
            _demandView = null;
            o.ReleasedQuantity = o.Remaining; o.Remaining = 0; o.Cutoff = null;
            Emit("CapitalDemandExpired", entity: o.Definition.Id, quantity: o.ReleasedQuantity, money: budget);
        }
    }
    // Публикация содержит только неизменяемые записи и первоначальные количества.
    // Остатки и заявки по-прежнему читаются из живых CapitalOffer.
    private CapitalDemandView? _demandView;
    private CapitalDemandView? CapitalDemandState() => _demandRandom is null ? null : _demandView ??= new(_demandRandom.State,
        _commonPhase, _commodityCycles, _demandBaseline, [.. _demandPeriods],
        [.. _offers.Values.OrderBy(o => o.Definition.Id).Select(o => new CapitalOrderRecord(o.Definition,
            o.CreatedTick, o.ExpiresAtTick!.Value, o.ReleasedQuantity))]);
    private void RestoreCapitalDemand(CapitalDemandView? saved)
    {
        if ((_config.CapitalDemand is null) != (saved is null)) throw new CheckpointException("InvalidCapitalDemandState");
        if (saved is null) return;
        _demandView = null;
        _demandRandom!.RestoreState(saved.RandomState); _commonPhase = saved.CommonPhase;
        _commodityCycles = saved.Cycles; _demandBaseline = saved.Baseline;
        _demandPeriods.Clear(); _demandPeriods.AddRange(saved.Periods); _offers.Clear(); _orderedOffers = []; _expiredOffers = []; _expiredCount = 0;
        foreach (var v in saved.Orders) _offers.Add(v.Definition.Id, new(v.Definition, $"capital-offer:{v.Definition.Id}")
            { CreatedTick = v.CreatedTick, ExpiresAtTick = v.ExpiresAtTick, ReleasedQuantity = v.ReleasedQuantity });
    }
}

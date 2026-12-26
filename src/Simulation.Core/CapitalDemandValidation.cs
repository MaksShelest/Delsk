namespace Simulation.Core;

public static partial class ScenarioValidation
{
    public static long MinimumBootstrap(IEnumerable<ItemDefinition> items, HashSet<string> raw, CapitalDemandSettings d)
    {
        var starter = d.Allocation is null ? [] : StartingSpecializations.Directions.Select(x => x.OutputItem).ToHashSet(StringComparer.Ordinal);
        return items.Sum(item => checked(item.BasePriceMinor *
            Math.Max(raw.Contains(item.Id) ? 1 : 0, starter.Contains(item.Id) ? d.Allocation!.StarterOrderQuantity : 0)));
    }

    private static void ValidateCapitalDemand(ScenarioDefinition s, GridMap map)
    {
        ValidateExchange(s);
        if (s.CapitalDemand is not { } d) return;
        if (s.CapitalOffers.Length != 0 || !map.Walkable(d.Terminal) ||
            (s.Plots ?? []).Any(p => p.Position == d.Terminal && !p.IsCorridor) ||
            d.PeriodTicks < 1 || d.PeriodTicks > 1000000 || d.OrderTtlTicks < s.TradeWindowTicks || d.OrderTtlTicks > 1000000 ||
            d.CommonWaveTicks < 2 || d.CommonWaveTicks > 1000000 || d.ItemWaveTicks < 2 || d.ItemWaveTicks > 1000000 ||
            d.DemandNumerator < 1 || d.DemandNumerator > 100 || d.DemandDenominator < 1 || d.DemandDenominator > 100 ||
            d.PriceScaleBasisPoints < 1000 || d.PriceScaleBasisPoints > 30000 || d.BootstrapBaseBudgetMinor <= 0 ||
            d.BootstrapBaseBudgetMinor > long.MaxValue / 16 || s.Items.Any(i => i.BasePriceMinor > long.MaxValue / 16) ||
            s.ResourceNodes.Length == 0)
            throw new ArgumentException("Invalid capital demand settings");
        try
        {
            var raw = s.ResourceNodes.Select(n => n.ItemId).ToHashSet(StringComparer.Ordinal);
            if (d.Allocation is { } allocation &&
                (allocation.StarterOrderQuantity is < 1 or > 10 || allocation.ProductionBudgetPercent is < 0 or > 100 ||
                 allocation.MaximumBudgetMultiplier is < 1 or > 10 || allocation.LotPercent is < 0 or > 100))
                throw new ArgumentException("Invalid capital demand allocation");
            long minimum=MinimumBootstrap(s.Items,raw,d);
            if (d.BootstrapBaseBudgetMinor < minimum)
                throw new ArgumentException(d.Allocation is null ? "Bootstrap demand cannot buy each raw resource" : "Bootstrap demand cannot fund the minimum orders");
            _ = checked(s.MaxTicks + d.OrderTtlTicks);
        }
        catch (OverflowException ex) { throw new ArgumentException("Capital demand arithmetic overflow", ex); }
    }
}

public sealed partial class SimulationEngine
{
    // История опубликованных периодов и определения заказов неизменяемы.
    // Мемоизация только внутри шага. Состояние денег, заявок и потоков сверяется каждый тик.
    private sealed record DemandProof(DemandPeriodView[] Periods,CapitalOffer[] Orders,ulong RandomState,
        Dictionary<string,long[]> Totals);
    private DemandProof? _verifiedDemand;

    private void ValidateCapitalDemandInvariants()
    {
        if (_config.CapitalDemand is not { } settings)
        {
            if (_demandRandom is not null) throw new InvalidOperationException("Unexpected demand state");
            return;
        }
        var items = _items.Keys.Order(StringComparer.Ordinal).ToArray();
        if (_demandRandom is null || _demandPeriods.Count != Tick / settings.PeriodTicks + 1 ||
            _commodityCycles.IsDefault || !_commodityCycles.Select(c => c.ItemId).SequenceEqual(items) ||
            _demandBaseline.IsDefault || !_demandBaseline.Select(f => f.ItemId).SequenceEqual(items))
            throw new InvalidOperationException("Invalid demand periods or baseline");
        var random = new DeterministicRandom(unchecked(_config.Seed ^ 0xD3A4AD18UL));
        if (_commonPhase != random.Index(settings.CommonWaveTicks)) throw new InvalidOperationException("Invalid common price phase");
        foreach (var cycle in _commodityCycles)
            if (cycle.PricePhase != random.Index(settings.ItemWaveTicks) || cycle.DemandPhase != random.Index(settings.ItemWaveTicks))
                throw new InvalidOperationException("Invalid commodity phase");
        if (!_stepping || _verifiedDemand is not { } proof || proof.Periods.Length != _demandPeriods.Count ||
            proof.Orders.Length != _offers.Count || !proof.Periods.SequenceEqual(_demandPeriods,ReferenceEqualityComparer.Instance) ||
            !proof.Orders.SequenceEqual(_offers.Values,ReferenceEqualityComparer.Instance))
            _verifiedDemand = VerifyPublishedDemand(items,settings,random);

        var totals = _verifiedDemand.Totals;
        long retired = 0;
        foreach (var o in _offers.Values)
        {
            retired = checked(retired + o.ReleasedQuantity * o.Definition.UnitPriceMinor);
            if (o.Definition.Id < 1000 || o.Definition.Position != settings.Terminal || o.CreatedTick < 0 || o.CreatedTick > Tick ||
                o.CreatedTick % settings.PeriodTicks != 0 || o.ExpiresAtTick != o.CreatedTick + settings.OrderTtlTicks ||
                o.ReleasedQuantity < 0 || (o.ExpiresAtTick <= Tick && (o.Remaining != 0 || o.Requests.Count + o.SupplyRequests.Count > 0)) ||
                (o.ReleasedQuantity > 0 && o.ExpiresAtTick > Tick) || o.Cutoff > o.ExpiresAtTick)
                throw new InvalidOperationException("Invalid generated order lifecycle");
        }
        if (_verifiedDemand.RandomState != _demandRandom.State || _economy.Entries("CapitalDemandBudget").Sum(l => l.AmountMinor) != _demandPeriods.Sum(p => p.ExternalFundingMinor) ||
            _economy.Entries("CapitalDemandRetired").Sum(l => l.AmountMinor) != retired)
            throw new InvalidOperationException("Demand funding/random state mismatch");
        foreach (var f in _demandBaseline)
            if (f.Harvested != totals[f.ItemId][0] ||
                f.Imported!=totals[f.ItemId][1] || f.Imported>ImportQuantity(f.ItemId) ||
                f.Produced != totals[f.ItemId][2] ||
                f.FinalUse < 0 || f.FinalUse > _flows[f.ItemId].FinalUse || f.FinalUse + f.RecipeInput + f.ConstructionInput != totals[f.ItemId][3] ||
                f.Exported != totals[f.ItemId][4] ||
                f.Harvested > _flows[f.ItemId].Harvested || f.Produced > _flows[f.ItemId].Produced || f.RecipeInput > _flows[f.ItemId].RecipeInput ||
                f.ConstructionInput > _flows[f.ItemId].ConstructionInput || f.Exported > _flows[f.ItemId].Exported ||
                f.Lost != totals[f.ItemId][5] || f.Lost>_flows[f.ItemId].Lost || f.ConstructionRecovered!=totals[f.ItemId][6] || f.ConstructionRecovered>_flows[f.ItemId].ConstructionRecovered ||
                f.ProvincialSupplied!=totals[f.ItemId][7] || f.ProvincialSupplied>_flows[f.ItemId].ProvincialSupplied)
                throw new InvalidOperationException("Demand baseline does not match measured periods");
    }

    private DemandProof VerifyPublishedDemand(string[] items, CapitalDemandSettings settings, DeterministicRandom random)
    {
        var generatedOrders = new Dictionary<(long,string), CapitalOfferDefinition>(_offers.Count);
        foreach (var offer in _offers.Values)
            if (!generatedOrders.TryAdd((offer.CreatedTick, offer.Definition.ItemId), offer.Definition))
                throw new InvalidOperationException("Generated order differs from published demand");
        var totals = items.ToDictionary(id => id, id => new long[8], StringComparer.Ordinal);
        var definitions = items.Select(id => _items[id]).ToArray();
        long minimumPrice = definitions.Min(i => i.BasePriceMinor);
        long smooth = 0; int remainder = 0;
        foreach (var p in _demandPeriods)
        {
            if (p.Goods.IsDefault || p.Goods.Length != items.Length || p.Tick != p.Period * settings.PeriodTicks ||
                p.Period < 0 || p.Tick > Tick || _demandPeriods[(int)p.Period] != p)
                throw new InvalidOperationException("Invalid city output accounting");
            long gross = 0, consumption = 0, stock = 0, ordered = 0, budget = 0;
            for (int i = 0; i < items.Length; i++)
            {
                var g = p.Goods[i];
                if (g.ItemId != items[i] || g.Imported < 0 || g.ProvincialSupplied < 0 || g.Harvested < 0 ||
                    g.Produced < 0 || g.Consumed < 0 || g.Exported < 0 || g.DemandQuantity < 0 || g.Lost < 0 || g.ConstructionRecovered < 0 ||
                    g.StockChange != checked(g.Imported + g.ProvincialSupplied + g.Harvested + g.Produced - g.Consumed - g.Exported - g.Lost + g.ConstructionRecovered))
                    throw new InvalidOperationException("Invalid city output accounting");
                var sum = totals[g.ItemId];
                long price = definitions[i].BasePriceMinor;
                checked
                {
                    gross += (g.Harvested + g.Produced) * price;
                    consumption += g.Consumed * price;
                    stock += g.StockChange * price;
                    ordered += g.DemandQuantity * price;
                    budget += g.DemandQuantity * g.UnitPriceMinor;
                    sum[0] += g.Harvested; sum[1] += g.Imported; sum[2] += g.Produced; sum[3] += g.Consumed;
                    sum[4] += g.Exported; sum[5] += g.Lost; sum[6] += g.ConstructionRecovered; sum[7] += g.ProvincialSupplied;
                }
                if (g.UnitPriceMinor != MarketPrice(definitions[i], p.Tick, random, _commodityCycles[i]))
                    throw new InvalidOperationException("Invalid fixed market price");
                bool found = generatedOrders.TryGetValue((p.Tick, g.ItemId), out var order);
                if (found != (g.DemandQuantity != 0) || found && (order!.Quantity != g.DemandQuantity || order.UnitPriceMinor != g.UnitPriceMinor))
                    throw new InvalidOperationException("Generated order differs from published demand");
            }
            if (p.GrossOutputBaseMinor != gross || p.InternalConsumptionBaseMinor != consumption || p.StockChangeBaseMinor != stock)
                throw new InvalidOperationException("Invalid city output accounting");
            Int128 numerator = (Int128)smooth + p.GrossOutputBaseMinor + remainder;
            smooth = checked((long)(numerator / 2)); remainder = (int)(numerator % 2);
            VerifyAllowance(p);
            if (p.SmoothedOutputBaseMinor != smooth || p.SmoothingRemainder != remainder ||
                p.TargetBaseMinor != (Exchange==null ? CapitalTarget(settings, smooth) : ordered) || p.OrderedBaseMinor != ordered ||
                p.OrderedBaseMinor > p.TargetBaseMinor || p.TargetBaseMinor - p.OrderedBaseMinor >= minimumPrice ||
                p.MonetaryBudgetMinor != budget || p.ExternalFundingMinor < 0 || p.ExternalFundingMinor > p.MonetaryBudgetMinor)
                throw new InvalidOperationException("Invalid smoothed demand budget");
        }
        return new([.._demandPeriods],[.._offers.Values],random.State,totals);
    }
}

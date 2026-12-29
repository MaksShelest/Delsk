using Simulation.Core;
using Simulation.Hosting;

// Читаем закрытые проводки и совершённые операции. Снимки заказов не являются продажами.
internal static class CityExperiment
{
    internal static object? Report(SimulationEngine engine, WorldView state, IndustrialHistory history, bool complete)
    {
        if (engine.EconomyRules.Industry?.City?.Consumer is null || engine.Community() is not {} city) return null;
        var prices = new Dictionary<string,long>(RealEconomyV115.ComparablePrices());
        foreach (var part in TradeEconomy.ReferenceParts()) prices.Add(part.Item,part.Price);
        var scenario = engine.Configuration();
        if (scenario.Items.Any(i => !prices.ContainsKey(i.Id))) return null;
        var entries = engine.Ledger();
        var events = engine.EventsSince(0);
        var starts = events.Where(e => e.Type == "WorkshopBatchStarted").ToDictionary(e => e.EntityId);
        var recipes = events.Where(e => e.Type == "ProductionCompleted" && starts.ContainsKey(e.EntityId))
            .GroupBy(e => new { Actor = e.ActorId!.Value.Value, Line = starts[e.EntityId].ReasonCode,
                Recipe = starts[e.EntityId].ItemId, Item = e.ItemId })
            .Select(g => new { g.Key.Actor, g.Key.Line, g.Key.Recipe, g.Key.Item, Batches = g.Count(), Units = g.Sum(e => e.Quantity) });
        var misses = events.Where(e => e.Quantity > 0 && e.Type is "ConsumerOrderClosed" or "ConsumerMiss" or
                "DurableMiss" or "ConsumerLocalGap" or "ConsumerDeadline")
            .GroupBy(e => new { Basket = e.Type == "DurableMiss" ? "durable" : "regular",
                Stage = e.Type is "ConsumerLocalGap" or "ConsumerDeadline" ? "observation" : "final",
                Item = e.ItemId, Reason = e.ReasonCode })
            .Select(g => new { g.Key.Basket, g.Key.Stage, g.Key.Item, g.Key.Reason, Cases = g.Count(), Units = g.Sum(e => e.Quantity) });
        var facts = city.Data.Facts;
        long taxes = entries.Where(l => l.Reason.StartsWith("ResidentIncomeTax:",StringComparison.Ordinal)).Sum(l => l.AmountMinor);
        long? ticks = facts?.PrivateTicks.Sum() + facts?.CivicTicks.Sum();
        decimal? PerMinute(long delta, long? duration) => duration > 0 ? 60m*delta/duration : null;
        var owners = state.Participants.Select(p =>
        {
            long actor = p.Id.Value;
            var windows = history.Windows.Select(w => w.Actors[actor]).ToArray();
            long? personal = complete ? state.Tick - windows.Sum(w => w.OwnerIdleTicks) : null;
            long investment = windows.Sum(w => w.InvestmentMinor);
            long grants = entries.Where(l => l.CreditAccount == p.AccountId && l.Reason is
                "ProvincialParcelGrant" or "ProvincialConstructionGrant" or "ProvincialOperatingReserve").Sum(l => l.AmountMinor);
            long start = scenario.Participants.Single(x => x.Id == actor).CashMinor;
            long end = state.Accounts.Single(x => x.Id == p.AccountId).BalanceMinor;
            long after = end - start - grants;
            return new
            {
                Actor = actor, InitialCash = start, Cash = end, CashGrants = grants, PersonalTicks = personal,
                Investment = complete ? (long?)investment : null, BeforeInvestment = complete ? (long?)(after+investment) : null,
                AfterInvestment = after, WorldMinute = PerMinute(after,state.Tick), PersonalMinute = PerMinute(after,personal),
                ReturnOnInitialCash = start > 0 ? (decimal?)after/start : null,
                Capital = engine.CapitalOf(p.Id).TotalMinor, ComparableCapital = engine.CapitalOf(p.Id,prices).TotalMinor
            };
        });
        var goods = state.Flows.Select(f =>
        {
            long stock = state.Inventories.Sum(i => i.Stock.Where(x => x.ItemId == f.ItemId).Sum(x => x.Quantity)
                + (i.Overflow?.Where(x => x.ItemId == f.ItemId).Sum(x => x.Quantity) ?? 0));
            long adjustment = engine.ResearchModifications.Where(m => m.Kind == "Stock" && m.Item == f.ItemId).Sum(m => m.NewValue-m.OldValue);
            long delta = f.Initial + f.Imported + f.ProvincialSupplied + f.Harvested + f.Produced + adjustment -
                f.RecipeInput - f.FinalUse - f.Exported - f.ConstructionInput - f.Lost + f.ConstructionRecovered - stock;
            return new { f.ItemId, f.Initial, f.Imported, f.ProvincialSupplied, f.Harvested, f.Produced, Adjustment = adjustment,
                f.RecipeInput, f.FinalUse, f.Exported, f.ConstructionInput, f.Lost, f.ConstructionRecovered, Stock = stock, Error = delta };
        });
        return new
        {
            PriceBasis = RealEconomyV115.ProfileId, state.Tick, Net = city.Income-taxes, Withheld = taxes,
            PrivatePay = city.Income-city.Data.Salary.Sum(), PaidTicks = ticks,
            Fte = state.Tick > 0 ? (decimal?)ticks/state.Tick : null,
            PrivateJobs = Enum.GetValues<EmploymentRole>().Select(role => new
            {
                Role = role, Jobs = state.EmploymentGroups.Where(g => g.Role == role).Sum(g => g.Headcount),
                PaidTicks = facts?.PrivateTicks[(int)role]
            }),
            Commerce = TradeReport.Read(state,city,events,entries,engine.EconomyRules.Industry.Supply!=null), Owners = owners, Production = recipes, Misses = misses, Goods = goods
        };
    }
}

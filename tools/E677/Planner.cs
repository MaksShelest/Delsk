using Simulation.Core;

sealed partial class Study
{
    // Граница поиска — одна поставка и от одной до семи будущих партий.
    // Держим отдельно доход прямо сейчас и ценность следующего окна.
    // Непроданный хвост оцениваем в ноль. Реальный расчёт остаётся в Core.
    sealed record Schedule(string Source, long Batches, long Input, long Cost, long Units, long Paid,
        long Tax, long Work, long Travel, long Cash, long Score, long NearCash);
    static long Ceil(long x, long y) => (x + y - 1) / y;
    Schedule ScheduleBread(ControllerObservation o, ControllerInventory input, ControllerInventory shelf,
        ControllerInventory output, ControllerInventory bag, Listing? offer, long ask)
    {
        var port = o.ProductionContent!;
        var policy = o.Economics!.Industry!;
        var recipe = d.Recipes.Single(r => r.Id == "bake_bread");
        var line = o.Enterprises.Single();
        var labor = o.EmploymentGroups.Single(x => x.Id == line.Workshops.Single().GroupId);
        long batch = recipe.OutputQuantity;
        long staff = recipe.RequiredStaff;
        long variable = WorkshopRules.Payroll(o.Economics.Workshops, labor.WageMinor, staff * recipe.FullStaffTicks) + recipe.EnergyPerBatchMinor;
        var signal = o.Retail!.ConsumerSignals.Single(x => x.Sales.Item == "bread");
        long volume = signal.Sales.LocalUnits + signal.Sales.ImportUnits;
        long periods = Math.Max(1, signal.Periods);
        long window = d.Economy!.CityDemand!.PeriodTicks;
        long days = Math.Min(8, (limit - T) / window);
        long committed = new[] { bag, input, output, shelf }.Sum(i => i.Stock.Where(x => x.ItemId == "bread").Sum(x => x.Quantity));
        long ready = input.Stock.Where(x => x.ItemId == "flour").Sum(x => x.Quantity - x.Reserved);
        long Walk(Cell a, Cell b) => MovementTiming.TryPersonalTicks(o, a, b) ?? 100000;
        long haul = Walk(output.Position, shelf.Position) + Walk(shelf.Position, output.Position) + 20;
        var import = port.Rules.Imports.Single(x => x.ItemId == "flour");
        Schedule best = new("Wait", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        void Option(string source, long price, long stock, Cell pos)
        {
            long trip = Walk(o.Participant.Position, pos) + Walk(pos, input.Position) + (source == "terminal" ? 15 : 10);
            long count = Math.Min(14, Math.Min(stock, (bag.Capacity - bag.OccupiedVolume) / Volume("flour")));
            for (long n = 1; n <= 7; n++)
            {
                long q = n * recipe.Ingredients.Single().Quantity;
                long units = n * batch;
                long shipments = Ceil(units, bag.Capacity / Volume("bread"));
                long travel = trip + shipments * haul;
                long work = recipe.FullStaffTicks * n;
                long cost = q * price + variable * n;
                if (q > count || q * Volume("flour") > input.Capacity - input.OccupiedVolume ||
                    cost + 6000 > o.Account.AvailableMinor || Math.Max(travel, trip + work) > limit - T) continue;
                long Demand(long h) => Math.Max(0, volume * h / periods - committed - ready / 2 * batch);
                long sell = Math.Min(units, Demand(days));
                long gross = sell * ask;
                long tax = policy.TaxOn(gross, o.Retail.TaxCarry).Tax;
                long cash = gross - tax - cost;
                long near = Math.Min(sell, Math.Min(48, Demand(Math.Min(days, 2)))) * ask;
                long early = (trip + work / n + haul / 2 > 200 ? 0 : near - policy.TaxOn(near, o.Retail.TaxCarry).Tax) - cost;
                // 1 сотая за тик занятого владельца, вес кассы 200 тиков — 1/5.
                long score = 5 * (cash - travel) + early;
                if (score > best.Score) best = new(source, n, q, cost, sell, gross, tax, work, travel, cash, score, early);
            }
        }
        // Текущая готовая мука уже оплачена. Экспорт — её упущенная альтернатива.
        long own = output.Stock.Where(x => x.ItemId == "flour").Sum(x => x.Quantity - x.Reserved);
        if (own > 0)
        {
            long bid = o.CapitalOffers.Where(x => x.ItemId == "flour" && x.RemainingQuantity > x.RequestedQuantity)
                .Select(x => x.UnitPriceMinor).DefaultIfEmpty().Max();
            Option("store", bid - policy.TaxOn(bid, o.Retail.TaxCarry).Tax, own, output.Position);
        }
        if (offer != null) Option("partner", offer.Shelf.Price, offer.Units, offer.Position);
        Option("terminal", import.UnitPriceMinor, port.Imports.Single(x => x.ItemId == "flour").Remaining, port.Terminal);
        if (best.Input > 0) trace.Add(new { tick = T, actor = o.Participant.Id.Value, best, volume, periods, committed, ready });
        return best;
    }
}

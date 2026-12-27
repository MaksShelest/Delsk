using Simulation.Core;

namespace Simulation.Hosting;

// Состояние наблюдателя входит только в сопутствующий файл восстановления Runner.
// В окне суммируются человеко-тики, тики оборудования, деньги и продукция в разных полях.
internal sealed class IndustrialHistory
{
    // Последняя цель MoveTo сохраняется вместе с наблюдателем при загрузке в пути.
    public Dictionary<long,string> TravelGoals { get; init; } = [];
    public Dictionary<long,long> LastLeg { get; init; } = [];
    public List<IndustrialWindow> Windows { get; init; } = [];
    public List<UpgradeWait> Upgrades { get; init; } = [];
    public Dictionary<long, LineStops> Stops { get; init; } = [];
}

internal sealed record UpgradeWait(long Actor, long Enterprise, int FromLevel, int TargetLevel, long StartTick, long PriceMinor)
{
    public long? FirstFundedTick { get; set; }
}

internal sealed class IndustrialWindow(long startTick)
{
    public long StartTick { get; } = startTick;
    public long EndTick { get; set; }
    public Dictionary<long, ProductionFlow> Production { get; init; } = [];
    public LivingWindow? Living { get; set; }
    public MigrationWindow? Migration { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<MigrationReading>? CityChecks { get; set; }
    public long PopulationTicks { get; set; }
    public long? PublicStaffTicks { get; set; }
    public long UnemployedTicks { get; set; }
    public long NetRecruitment { get; set; }
    public long OpenVacancyTicks { get; set; }
    public long FundedVacancyTicks { get; set; }
    public Dictionary<long, IndustrialActor> Actors { get; init; } = [];
}

// Равные интервалы StepTicks. Доля дефицита измеряется на всех оценках,
// условия переезда отдельно на границах периода роста.
internal sealed class MigrationWindow
{
    public long Steps { get; set; }
    public long Shortage { get; set; }
    public long Surplus { get; set; }
    public List<LaborAssessment> Checks { get; init; } = [];

    internal void Add(LaborAssessment a)
    {
        Steps++;
        if (a.Funded > a.Workforce) Shortage++;
        if (a.Funded < a.Workforce) Surplus++;
        if (a.Checked) Checks.Add(a);
    }
}

internal sealed class LineUsage
{
    public long LineTicks { get; set; }
    public long AdvancedTicks { get; set; }
    public long WorkPoints { get; set; }
    public long EnabledTicks { get; set; }
    public long OpenOrderTicks { get; set; }
    public long OpenOrderAdvancedTicks { get; set; }
    public long ContractTicks { get; set; }
    public long ContractAdvancedTicks { get; set; }
}

internal sealed class IndustrialActor
{
    public Dictionary<long, LineUsage> Lines { get; init; } = [];
    public long FullStaffTicks { get; set; }
    public long ProductionStaffTicks { get; set; }
    public long StaffTicks { get; set; }
    public long WorkingTicks { get; set; }
    public long ProductionWorkingTicks { get; set; }
    public long RetainedTicks { get; set; }
    public long PayrollMinor { get; set; }
    public long ProductionPayrollMinor { get; set; }
    public long EnergyMinor { get; set; }
    public long OutputUnits { get; set; }
    public long Batches { get; set; }
    public long LineTicks { get; set; }
    public long AdvancedTicks { get; set; }
    public long WorkPoints { get; set; }
    public long StarvedTicks { get; set; }
    public Dictionary<string,long> Elsewhere {get;init;} = [];
    public long StarvedWithStock {get;set;}
    public long StarvedNoTruck {get;set;}
    public Dictionary<string, long> MissingItems { get; init; } = [];
    public long OwnerIdleTicks { get; set; }
    public Dictionary<string,long> TravelModes { get; init; } = [];
    public Dictionary<string,long> TravelGoals { get; init; } = [];
    public long CartLoads { get; set; }
    public long CartUnits { get; set; }
    public long OwnerTravelTicks { get; set; }
    public long OwnerLoadedTicks { get; set; }
    public long OwnerDrivingTicks { get; set; }
    public long OwnerHarvestTicks { get; set; }
    public long OwnerSaleTicks { get; set; }
    public long OwnerHandlingTicks { get; set; }
    public long EquipmentTicks { get; set; }
    public long EquipmentWorkTicks { get; set; }
    public long MachineUnits { get; set; }
    public long ManualUnits { get; set; }
    public long Trips { get; set; }
    public long LogisticsMinor { get; set; }
    public long ServiceFundingMinor { get; set; }
    public long ServiceRefundMinor { get; set; }
    public long ExternalSalesMinor { get; set; }
    public long InternalSalesMinor { get; set; }
    public long ProductSalesMinor { get; set; }
    public long ProductSalesUnits { get; set; }
    public long ImportsMinor { get; set; }
    public long InvestmentMinor { get; set; }
    public long IncomeMinor { get; set; }
    public long SpendingMinor { get; set; }
    public long CashMinor { get; set; }
    public long AvailableMinor { get; set; }
    public Dictionary<string, long> IdleReasons { get; init; } = [];
    public Dictionary<string, long> IdleCauses { get; init; } = [];
}

internal sealed class LineStops(long actor)
{
    public long Actor { get; } = actor;
    public long CurrentTicks { get; set; }
    public long LongestTicks { get; set; }
    public long? LongestStart { get; set; }
    public string? LastCause { get; set; }
    public long LongEpisodes { get; set; }
    public long LongEpisodeTicks { get; set; }
    public Dictionary<string, long> CurrentCauses { get; init; } = [];
    public Dictionary<string, long> LongestCauses { get; init; } = [];

    internal void Update(long tick, string? cause)
    {
        if (cause is null)
        {
            CurrentTicks = 0;
            CurrentCauses.Clear();
            return;
        }
        CurrentCauses[cause] = CurrentCauses.GetValueOrDefault(cause) + 1;
        CurrentTicks++;
        LastCause = cause;
        if (CurrentTicks == 60) { LongEpisodes++; LongEpisodeTicks += 60; }
        else if (CurrentTicks > 60) LongEpisodeTicks++;
        if (CurrentTicks <= LongestTicks) return;
        if (LongestStart != tick - CurrentTicks + 1)
        {
            LongestCauses.Clear();
            foreach (var pair in CurrentCauses) LongestCauses[pair.Key] = pair.Value;
        }
        else LongestCauses[cause] = CurrentCauses[cause];
        LongestTicks = CurrentTicks;
        LongestStart = tick - CurrentTicks + 1;
    }
}

internal sealed class IndustrialMeasurements
{
    private readonly record struct Progress(long Batch, long Work, long Required, long Completed);
    private readonly SimulationEngine _engine;
    private readonly Dictionary<string, RecipeDefinition> _recipes;
    private readonly Dictionary<string,long> _volume;
    private readonly Dictionary<(string Type, int Level), long> _prices;
    private readonly Dictionary<long, long> _accounts = [];
    private readonly Dictionary<long, Progress> _previous = [];
    private readonly Dictionary<long, (long Wage, long Group)> _tripWages = [];
    private readonly Dictionary<long, int> _laborChanges = [];
    private readonly Dictionary<long, UpgradeWait> _upgrade = [];
    private readonly Dictionary<long, EmploymentView> _groups = [];
    private readonly Dictionary<long, string> _harvesting = [];
    private readonly HashSet<int> _orders = [];
    private readonly HashSet<string> _demand = [];
    private readonly HashSet<string> _products;
    private readonly HashSet<int> _contracts = [];
    private readonly HashSet<(ParticipantId Actor, string Item)> _committed = [];
    private readonly Dictionary<long, int> _deliveries = [];
    private readonly Dictionary<long, int> _purchases = [];
    private readonly MovementMonitor? _movement;
    private readonly LivingMeasurements _living;
    private Dictionary<long, ProductionFlow> _production = [];
    private readonly bool _recipeStaffing;
    private int _posted, _seenOrders;
    private long _sequence;
    internal IndustrialHistory History { get; }

    internal IndustrialMeasurements(SimulationEngine engine, WorldView initial, IndustrialHistory? saved = null, MovementMonitor? movement = null)
    {
        _engine = engine;
        _movement = movement;
        History = saved ?? new();
        if (History.Windows.Count != 0 && History.Windows[^1].EndTick != initial.Tick)
            throw new InvalidDataException("RecoveryIndustrialTickMismatch");
        foreach (var row in History.Upgrades) _upgrade[row.Enterprise] = row;
        var scenario = engine.Configuration();
        _living = new(engine, scenario, movement);
        if (initial.Tick % 1000 != 0 && History.Windows.Count > 0) _production = History.Windows[^1].Production;
        engine.ObserveProduction(_production, previous: initial.Tick % 1000 == 0 ? History.Windows.LastOrDefault()?.Production : null);
        _recipeStaffing = scenario.Economy?.Workshops?.RecipeStaffing == true;
        _volume = scenario.Items.ToDictionary(i=>i.Id,i=>i.UnitVolume);
        _recipes = scenario.Recipes.ToDictionary(r => r.Id);
        _products = scenario.Recipes.Select(r => r.OutputItem).ToHashSet(StringComparer.Ordinal);
        _prices = (scenario.BuildingTypes ?? []).SelectMany(type =>
            type.Levels.Select(level => (type.Id, level.Level, level.PriceMinor))).ToDictionary(t => (t.Id, t.Level), t => t.PriceMinor);
        foreach (var p in initial.Participants) _accounts.Add(p.AccountId.Value, p.Id.Value);
        foreach (var e in initial.Enterprises)
        {
            if (e.Workshops.IsDefaultOrEmpty) _previous.Add(e.Id.Value, new(e.BatchId, e.WorkDone, e.WorkRequired, e.CompletedBatches));
            else foreach (var u in e.Workshops) _previous.Add(u.Id, new(u.BatchId, u.WorkDone, u.WorkRequired, u.CompletedBatches));
        }
        foreach (var m in initial.Equipment) _previous.Add(m.Id.Value, new(m.CycleId, m.WorkDone, m.WorkRequired, m.CompletedCycles));
        UpdateTrips(initial);
        var counts = engine.HistoryCounts;
        _sequence = counts.Events;
        _posted = counts.Postings;
    }

    private void UpdateTrips(WorldView world)
    {
        _tripWages.Clear();
        foreach (var l in world.Logistics)
            if (l.Trip is { } trip) _tripWages.Add(trip.Id, (trip.CommittedWageMinor,l.GroupId.Value));
    }

    internal void Sample(WorldView world, SimulationEvent[]? delta = null)
    {
        long tick = world.Tick;
        if (History.Windows.Count == 0 || (tick - 1) % 1000 == 0)
        {
            var next = new IndustrialWindow(tick - 1) { Production = _production };
            foreach (var p in world.Participants) next.Actors.Add(p.Id.Value, new());
            History.Windows.Add(next);
        }
        var window = History.Windows[^1];
        window.EndTick = tick;
        if (tick % 1000 == 0) _engine.ObserveProduction(_production = [], previous: window.Production);
        var actors = window.Actors;
        if (_engine.ResearchLabor is {} assessment && assessment.Tick == tick)
            (window.Migration ??= new()).Add(assessment);
        if (_engine.ResearchMigration is {} check && check.Tick==tick)
            (window.CityChecks ??= []).Add(check);
        window.PopulationTicks += world.Population;
        window.UnemployedTicks += world.Unemployed;
        if (_engine.ResearchPublicJobs is { } jobs)
        {
            if (tick==window.StartTick+1) window.PublicStaffTicks=0;
            window.PublicStaffTicks+=jobs;
        }
        if (world.EmploymentGroups.Length != 0)
        {
            var vacancies = _engine.InspectLaborDemand();
            window.OpenVacancyTicks += vacancies.Open;
            window.FundedVacancyTicks += vacancies.Funded;
        }
        UpdateMarkets(world);

        // Состав на этапе работы, до перемещений персонала в фазе 5.
        var events = delta ?? _engine.EventsSince(_sequence);
        if (events.Length != 0) _sequence = events[^1].Sequence;
        _living.Sample(window, world, events, _deliveries, _purchases);
        _laborChanges.Clear();
        _groups.Clear();
        foreach (var e in events)
            if (e.Phase == 5 && e.Type == "EmploymentChanged")
            {
                _laborChanges[e.EntityId] = (int)e.Quantity;
                window.NetRecruitment += e.Quantity;
            }
        foreach (var group in world.EmploymentGroups)
        {
            _groups.Add(group.Id.Value, group);
            var row = actors[group.OwnerId.Value];
            int employed = group.Headcount - _laborChanges.GetValueOrDefault(group.Id.Value);
            row.StaffTicks += employed;
            var staff = window.Living!.StaffTicks;
            string role = group.Role.ToString();
            staff[role] = staff.GetValueOrDefault(role)+employed;
            if (group.Role == EmploymentRole.Production) row.ProductionStaffTicks += employed;
        }
        _harvesting.Clear();
        foreach (var person in world.Participants)
        {
            var row = actors[person.Id.Value];
            var account = world.Accounts.First(a => a.Id == person.AccountId);
            row.CashMinor = account.BalanceMinor;
            row.AvailableMinor = account.AvailableMinor;
            if (!person.Busy) { row.OwnerIdleTicks++; continue; }
            if (person.Destination is not null)
            {
                row.OwnerTravelTicks++;
                var cargo = _engine.ResearchCargo(person.Id);
                if (cargo.Loaded) row.OwnerLoadedTicks++;
                if (cargo.Driving) row.OwnerDrivingTicks++;
                string goal=History.TravelGoals.GetValueOrDefault(person.Id.Value,"Unknown");
                row.TravelGoals[goal]=row.TravelGoals.GetValueOrDefault(goal)+1;
                row.TravelModes[cargo.Mode]=row.TravelModes.GetValueOrDefault(cargo.Mode)+1;
                if (cargo.Mode=="CartLoaded" && History.LastLeg.GetValueOrDefault(person.Id.Value)!=tick-1)
                {
                    row.CartLoads++;
                    row.CartUnits+=cargo.Units;
                }
                History.LastLeg[person.Id.Value]=tick;
            }
            else if (_engine.HarvestOf(person.Id) is { } job)
            {
                row.OwnerHarvestTicks++;
                _harvesting.Add(person.Id.Value, job.ItemId);
            }
            else if (_engine.TransfersOf(person.Id) is [{ } transfer] && transfer.Kind != "Delivery") row.OwnerHandlingTicks++;
            else row.OwnerSaleTicks++;
        }
        foreach (var e in events)
        {
            if (e.ActorId is not { } id) continue;
            var row = actors[id.Value];
            if (e.Type is "ShopRevenue" or "ResidentPurchase" or "DurablePurchase" or "MunicipalFood" or "CapitalSaleSettled" or "ProvincialOutputPurchased" or "DeliveryReceived" or "PurchaseCollected" &&
                e.AmountMinor > 0 && _products.Contains(e.ItemId))
            {
                var seller = e.Type == "PurchaseCollected"
                    ? actors[world.MarketAllocations[_purchases[e.EntityId]].Seller.Value] : row;
                seller.ProductSalesMinor += e.AmountMinor;
                seller.ProductSalesUnits += e.Quantity;
            }
            switch (e.Type)
            {
                case "ProductionCompleted": row.OutputUnits += e.Quantity; row.Batches++; break;
                case "EquipmentCycleCompleted": row.MachineUnits += e.Quantity; break;
                case "HarvestCompleted": row.ManualUnits += e.Quantity; break;
                case "PersonalEquipmentHarvestCompleted":
                    // Следом идёт общая квитанция HarvestCompleted той же операции.
                    row.MachineUnits += e.Quantity;
                    row.ManualUnits -= e.Quantity;
                    break;
                case "LogisticsTripCompleted" or "RouteCompleted": row.Trips++; break;
                case "RouteWages": row.WorkingTicks++; break;
                case "ShopRevenue": row.InternalSalesMinor += e.AmountMinor; break;
                case "WagesPaid" or "EquipmentTravelWagesPaid":
                    var group = _groups[e.EntityId];
                    // Численность до фазы найма. Деление выплаты с переносом дробей
                    // на номинальную ставку даёт лишние тики, особенно на низких ставках.
                    var work = e.Quantity > 0 && group.Role == EmploymentRole.Production ? e.Quantity :
                        _engine.EconomyRules.Industry?.City?.Policy != null ?
                        group.Headcount - _laborChanges.GetValueOrDefault(e.EntityId) : e.AmountMinor / group.WageMinor;
                    row.WorkingTicks += work;
                    if (group.Role == EmploymentRole.Production)
                    {
                        row.ProductionWorkingTicks += work;
                        row.ProductionPayrollMinor += e.AmountMinor;
                    }
                    break;
                case "LogisticsWagesPaid":
                    var paid = _tripWages[e.EntityId];
                    row.WorkingTicks += _engine.EconomyRules.Industry?.City?.Policy != null ?
                        _groups[paid.Group].Headcount - _laborChanges.GetValueOrDefault(paid.Group) : e.AmountMinor / paid.Wage;
                    break;
                case "RoadWorkAdvanced" or "RoadWorkTravelled" when e.AmountMinor > 0: row.WorkingTicks += e.Quantity; break;
                case "DeliveryReceived":
                    if (world.DeliveryContracts[_deliveries[e.EntityId]].Buyer.HasValue) row.InternalSalesMinor += e.AmountMinor;
                    else row.ExternalSalesMinor += e.AmountMinor;
                    break;
            }
        }
        UpdateTrips(world);
        int postings = _engine.HistoryCounts.Postings;
        while (_posted < postings) Record(actors, _engine.ResearchPosting(_posted++));
        foreach (var row in actors.Values) row.RetainedTicks = row.StaffTicks - row.WorkingTicks;
        foreach (var e in world.Enterprises)
        {
            var row = actors[e.OwnerId.Value];
            if (e.Workshops.IsDefaultOrEmpty)
                Line(world, row, e, e.Id.Value, e.RecipeId, e.ReasonCode, new(e.BatchId, e.WorkDone, e.WorkRequired, e.CompletedBatches), e.Enabled, false);
            else foreach (var u in e.Workshops)
                Line(world, row, e, u.Id, u.RecipeId, u.ReasonCode, new(u.BatchId, u.WorkDone, u.WorkRequired, u.CompletedBatches), u.Enabled, true);
            Upgrade(world, row, e);
        }
        foreach (var m in world.Equipment)
        {
            var row = actors[m.OwnerId.Value];
            row.EquipmentTicks++;
            long work = Work(m.Id.Value, new(m.CycleId, m.WorkDone, m.WorkRequired, m.CompletedCycles), 1);
            // Личное задание занимает машину от начала до освобождения, в том числе в старых профилях
            // без счётчика WorkDone. В автоматическом режиме учитывается продвижение цикла.
            if (m.Mode == EquipmentMode.Personal ? m.PersonalJobId != 0 : work > 0) row.EquipmentWorkTicks++;
        }
    }

    private void UpdateMarkets(WorldView world)
    {
        // Заказы добавляются по монотонному id. Убираем закрытые индексы из активного набора.
        for (; _seenOrders < world.CapitalOffers.Length; _seenOrders++) _orders.Add(_seenOrders);
        _demand.Clear();
        _orders.RemoveWhere(i => world.CapitalOffers[i].RemainingQuantity == 0);
        foreach (int i in _orders) _demand.Add(world.CapitalOffers[i].ItemId);
        for (int i = _purchases.Count; i < world.MarketAllocations.Length; i++)
            _purchases.Add(world.MarketAllocations[i].Id, i);
        for (int i = _deliveries.Count; i < world.DeliveryContracts.Length; i++)
        {
            _deliveries.Add(world.DeliveryContracts[i].Id, i);
            _contracts.Add(i);
        }
        _contracts.RemoveWhere(i => world.DeliveryContracts[i].ClosedTick is not null);
        _committed.Clear();
        foreach (int i in _contracts)
        {
            var contract = world.DeliveryContracts[i];
            if (contract.UnprovidedQuantity > 0) _committed.Add((contract.Supplier, contract.ItemId));
        }
    }

    private void Upgrade(WorldView world, IndustrialActor row, EnterpriseView e)
    {
        if (_prices.Count == 0) return;
        if (!_upgrade.TryGetValue(e.Id.Value, out var u) || u.FromLevel != e.Level)
        {
            var building = world.Buildings.FirstOrDefault(b => b.Id.Value == e.Id.Value);
            if (building is null || !_prices.TryGetValue((building.TypeId, e.Level + 1), out var price)) return;
            u = new(e.OwnerId.Value, e.Id.Value, e.Level, e.Level + 1, world.Tick, price);
            _upgrade[e.Id.Value] = u;
            History.Upgrades.Add(u);
        }
        if (row.AvailableMinor >= u.PriceMinor) u.FirstFundedTick ??= world.Tick;
    }

    private void Record(Dictionary<long, IndustrialActor> actors, LedgerEntry entry)
    {
        string reason = entry.Reason;
        int suffix = reason.IndexOf(':');
        if (suffix >= 0) reason = reason[..suffix];
        long value = entry.AmountMinor;
        if (_accounts.TryGetValue(entry.CreditAccount, out long receiver))
        {
            var row = actors[receiver];
            row.IncomeMinor += value;
            if (reason is "ProvincialOutputPurchase" or "CapitalSettlement") row.ExternalSalesMinor += value;
            if (reason == "PickupPayment") row.InternalSalesMinor += value;
            if (reason is "ServiceRefund" or "ServiceLateRefund") row.ServiceRefundMinor += value;
        }
        if (!_accounts.TryGetValue(entry.DebitAccount, out long payer)) return;
        var costs = actors[payer];
        costs.SpendingMinor += value;
        if (reason is "ServiceDriverWages" or "HandlingWages") costs.WorkingTicks++; // обе группы одноместные
        if (reason is "Wages" or "LogisticsWages" or "HandlingWages" or "ServiceDriverWages" or "EquipmentTravelWages" or "RoadWages")
            costs.PayrollMinor += value;
        if (reason is "LogisticsWages" or "HandlingService" or "HandlingWages" or "ServiceDriverWages" or "RoadPrincipal" or "RoadPenalty")
            costs.LogisticsMinor += value;
        if (reason == "ServiceFunding") costs.ServiceFundingMinor += value;
        if (reason == "Energy") costs.EnergyMinor += value;
        if (reason == "ImportPurchase") costs.ImportsMinor += value;
        if (reason is "PlotPurchase" or "ParcelPurchase" or "Construction" or "BuildingUpgrade" or "WorkshopOutfit"
            or "WorkshopModernization" or "VehiclePurchase" or "EquipmentPurchase" or "EquipmentUpgrade"
            or "LogisticsPurchase" or "LogisticsUpgrade" or "VehicleHandlingKit" or "LoadingPlatformUpgrade"
            or "HandcartPurchase" or "ResourcePurchase" or "RoadConstruction") costs.InvestmentMinor += value;
    }

    private long Work(long id, Progress current, long oneBatch)
    {
        bool existed = _previous.TryGetValue(id, out var last);
        _previous[id] = current;
        if (!existed) return 0;
        if (current.Completed > last.Completed) return last.Required > 0 ? last.Required - last.Work : oneBatch;
        return current.Batch == last.Batch ? Math.Max(0, current.Work - last.Work) : current.Work;
    }

    private void Line(WorldView world, IndustrialActor row, EnterpriseView e, long id, string recipeId, string reason,
        Progress current, bool enabled, bool parallel)
    {
        var recipe = _recipes[recipeId];
        var group = _groups[id];
        int full = parallel && _recipeStaffing ? recipe.RequiredStaff : group.Capacity;
        row.LineTicks++;
        row.FullStaffTicks += full;
        long work = Work(id, current, recipe.FullStaffTicks * (parallel ? 100 : full));
        if (!History.Stops.TryGetValue(id, out var stop)) History.Stops.Add(id, stop = new(e.OwnerId.Value));
        if (!row.Lines.TryGetValue(id, out var line)) row.Lines.Add(id, line = new());
        line.LineTicks++;
        if (enabled) line.EnabledTicks++;
        if (_demand.Contains(recipe.OutputItem))
        {
            line.OpenOrderTicks++;
            if (work > 0) line.OpenOrderAdvancedTicks++;
        }
        if (_committed.Contains((e.OwnerId, recipe.OutputItem)))
        {
            line.ContractTicks++;
            if (work > 0) line.ContractAdvancedTicks++;
        }
        if (work > 0)
        {
            long points = parallel ? work : (long)Int128.Min(100, (Int128)work * 100 / full);
            row.AdvancedTicks++;
            row.WorkPoints += points;
            line.AdvancedTicks++;
            line.WorkPoints += points;
            stop.Update(world.Tick, null);
            return;
        }
        string cause = reason;
        if (reason is "NoInputs" or "NoStaff")
        {
            var shortage = _engine.ResearchShortage(id);
            if (shortage.Missing is { } item)
            {
                row.StarvedTicks++;
                if(world.Equipment.Any(m=>m.OwnerId==e.OwnerId&&m.Deployed==true&&world.Inventories.Any(i=>
                    i.Id==m.StorageId&&i.Stock.Any(s=>s.ItemId==item&&s.Quantity>s.Reserved))))
                {
                    row.StarvedWithStock++;
                    if(!world.Logistics.Any(l=>l.EnterpriseId==e.Id&&l.VehicleId>0&&(l.Enabled||l.InboundEnabled)))
                        row.StarvedNoTruck++;
                }
                // Верхняя оценка при полном составе без учёта одновременных ограничений.
                if (History.Windows[^1].Living is { } living && recipe.FullStaffTicks > 0)
                    living.StarvedMilliUnits += recipe.OutputQuantity * 1000 / recipe.FullStaffTicks;
                row.MissingItems[item] = row.MissingItems.GetValueOrDefault(item) + 1;
                cause = SupplyCause(world, e, item);
                if (cause=="InputsElsewhere")
                {
                    var detail = Elsewhere(world,e,recipe,enabled,group.Headcount);
                    row.Elsewhere[detail]=row.Elsewhere.GetValueOrDefault(detail)+1;
                }
            }
            else if (shortage.OutputFull) cause = "NoOutputSpace";
            else if (group.ReadinessReason is "NoPaidOffer" or "NoMoney") cause = group.ReadinessReason;
            else if (reason == "NoStaff" && world.Unemployed == 0 &&
                world.EmploymentGroups.Any(g => g.OwnerId != e.OwnerId && g.Ready && g.AttractionWageMinor > group.AttractionWageMinor))
                cause = "WageBelowMarket";
        }
        if (cause == "NoOutputSpace" && !_demand.Contains(recipe.OutputItem) &&
            !_committed.Contains((e.OwnerId, recipe.OutputItem))) cause = "NoCapitalOrder";
        row.IdleReasons[reason] = row.IdleReasons.GetValueOrDefault(reason) + 1;
        row.IdleCauses[cause] = row.IdleCauses.GetValueOrDefault(cause) + 1;
        stop.Update(world.Tick, cause);
    }

    // Вложенное разбиение прежней причины. Даже комплект в руках владельца
    // не доказывает, что срыв можно было предотвратить на предыдущем тике.
    private string Elsewhere(WorldView world, EnterpriseView e, RecipeDefinition recipe, bool enabled, long staff)
    {
        var owner=world.Participants.First(x=>x.Id==e.OwnerId);
        var input=world.Inventories.First(x=>x.Id==e.InputId);
        var output=world.Inventories.First(x=>x.Id==e.OutputId);
        var bag=world.Inventories.First(x=>x.Id==owner.InventoryId);
        long space=0, carry=0;
        bool transit=false;
        foreach (var part in recipe.Ingredients)
        {
            long all=0, reserved=0, inside=0, held=0, vehicle=0;
            foreach (var store in world.Inventories)
            {
                if (store.OwnerId!=owner.Id) continue;
                foreach (var stock in store.Stock)
                {
                    if (stock.ItemId!=part.ItemId) continue;
                    long free=stock.Quantity-stock.Reserved;
                    all+=free;
                    reserved+=stock.Reserved;
                    if (store.Id==input.Id) inside+=free;
                    else if (store.Id==bag.Id) held+=free;
                    else if (free>0 && world.Logistics.Any(x=>x.CargoInventory==store.Id)) vehicle+=free;
                }
            }
            if (all<part.Quantity)
                return all+reserved>=part.Quantity?"Reserved":recipe.Ingredients.Length>1?"IncompleteKit":"TooFew";
            if (_committed.Contains((owner.Id,part.ItemId))) return "Commitment";
            transit|=all-vehicle<part.Quantity;
            long missing=Math.Max(0,part.Quantity-inside);
            space+=missing*_volume[part.ItemId];
            carry+=Math.Max(0,missing-held)*_volume[part.ItemId];
        }
        if (transit) return "Vehicle";
        if (space>input.Capacity-input.OccupiedVolume-input.ReservedCapacity) return "InputFull";
        if (recipe.OutputQuantity*_volume[recipe.OutputItem]>output.Capacity-output.OccupiedVolume-output.ReservedCapacity)
            return "OutputFull";
        if (!enabled || staff<recipe.MinimumStaff) return "OtherGate";
        if (owner.Busy) return "OwnerBusy";
        if (carry>bag.Capacity-bag.OccupiedVolume-bag.ReservedCapacity) return "CarrierFull";
        if (!_demand.Contains(recipe.OutputItem) && !_committed.Contains((owner.Id,recipe.OutputItem))) return "NoVisibleOrder";
        return carry>0?"ReviewHaul":owner.Position==input.Position?"AtInput":"InHand";
    }

    private string SupplyCause(WorldView world, EnterpriseView e, string item)
    {
        bool noCrew = false;
        foreach (var line in world.Logistics)
        {
            if (line.OwnerId != e.OwnerId) continue;
            if (line.Trip is { } trip && trip.ItemId == item && trip.Freight?.Destination == e.InputId &&
                trip.Freight.Received + trip.Freight.Cancelled + trip.Freight.Returned < trip.Quantity)
            {
                if (_movement?.Vehicle(line.VehicleId)?.Warning == true) return "CarrierBlocked";
                if (line.ReasonCode == "NoStaff") return "CarrierMissing";
                return trip.Freight.Cargo > 0 ? "InputInTransit" : "AwaitingPickup";
            }
            if (line.EnterpriseId == e.Id && line.ReasonCode == "NoStaff" && line.InboundEnabled) noCrew = true;
        }
        if (noCrew) return "CarrierMissing";
        foreach (var machine in world.Equipment)
            if (machine.OwnerId == e.OwnerId && machine.ResourceItem == item && machine.ReasonCode == "NoOutputSpace")
                return "MachineFull";
        if (_harvesting.GetValueOrDefault(e.OwnerId.Value) == item) return "OwnerHarvesting";
        foreach (var inv in world.Inventories)
            if (inv.OwnerId == e.OwnerId && inv.Id != e.InputId)
                foreach (var stock in inv.Stock)
                    if (stock.ItemId == item && stock.Quantity > stock.Reserved) return "InputsElsewhere";
        return world.Participants.First(p => p.Id == e.OwnerId).Busy ? "OwnerOccupied" : "InputUnavailable";
    }
}

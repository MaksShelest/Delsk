using System.Collections.Immutable;

namespace Simulation.Core;

// Параметры фиксируются в сценарии. null оставляет правила уже начатых партий.
public sealed record CityDevelopment(bool ExtraShelf = true, bool FlexibleRotation = true, bool StartingCart = true);

public sealed record MigrationReading(long Tick, long Initial, long Before, long? Maximum, bool Enabled,
    int Employment, int Purchasing, int Food, int Other, int Fiscal, int Roads, int Score, int Smoothed,
    int Potential, int Rate, long Carry, long Change, string Reason);

public enum ContractAccess { Disabled, Recovery, Always }

public sealed record DurableLimit(string Item, int Quantity);

// Квоты на крупные покупки заданы на ReferencePopulation жителей.
// Вектор долей использует индексы LivingCityRules, включая пустую медицинскую группу.
public sealed record CityPolicy(
    ImmutableArray<int> Shares, ImmutableArray<DurableLimit> Durables,
    ImmutableArray<int> Weights, ImmutableArray<int> Thresholds, ImmutableArray<int> MigrationPerMille,
    int Version = 1, bool DynamicEmployment = false, bool Migration = false,
    ContractAccess Contracts = ContractAccess.Disabled, int ShiftTicks = 180, long ShiftNetMinor = 3000,
    long RecoveryMinor = 3000, int RemoteRefillTicks = 100, int ReferencePopulation = 200,
    int DurablePeriod = 1000, long DurableBudgetMinor = 85000, int SmoothingTicks = 1500,
    int CrisisTicks = 1500, int MinimumEmployment = 65, int MinimumSupply = 67)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CityDevelopment? Development { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProcurementRules? Institutions { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ExchangeRules? Exchange { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int DurableWait { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool VariableSpending { get; init; }

    // В текущую корзину переводится только часть нового заработка. Остатки
    // прежних периодов, бюджет покупки долговечных товаров и их лимиты неизменны.
    internal int SpendingShare(int regular,long savings,long population,bool shortfall)
    {
        if (!VariableSpending || !shortfall || population<=0 || savings<=0) return regular;
        Int128 periods=(Int128)savings*ReferencePopulation/((Int128)DurableBudgetMinor*population);
        return Math.Min(100,regular+5*(periods>=3 ? 3 : (int)periods));
    }

    internal void Validate(ConsumerRules? market, CityDemandRules? demand)
    {
        Institutions?.Validate();
        Exchange?.Validate();
        if (DurableWait < 0 || DurableWait >= DurablePeriod || Version != 1 || market?.Windows is null || demand?.PeriodTicks != 100 ||
            Shares.IsDefault || Shares.Length != LivingCityRules.Groups || Shares.Any(x => x is < 0 or > 100) || Shares.Sum() != 100 ||
            Durables.IsDefaultOrEmpty || Durables.DistinctBy(x => x.Item).Count() != Durables.Length ||
            Durables.Any(x => x.Quantity is < 1 or > 1000 || !market.Basket.Any(g => g.Item == x.Item)) ||
            Weights.IsDefault || Weights.Length != 6 || Weights.Any(x => x is < 0 or > 100) || Weights.Sum() != 100 ||
            Thresholds.IsDefault || Thresholds.Length != 6 || Thresholds[^1] != 0 || !Thresholds.SequenceEqual(Thresholds.Distinct().OrderDescending()) ||
            MigrationPerMille.IsDefault || MigrationPerMille.Length != 6 || MigrationPerMille.Any(x => x is < -100 or > 100) ||
            !Enum.IsDefined(Contracts) || ShiftTicks <= 0 || ShiftNetMinor <= 0 || RecoveryMinor < 0 ||
            RemoteRefillTicks <= 0 || ReferencePopulation <= 0 || DurableBudgetMinor <= 0 ||
            DurablePeriod <= 0 || DurablePeriod % demand.PeriodTicks != 0 || SmoothingTicks is < 100 or > 100000 ||
            SmoothingTicks % demand.PeriodTicks != 0 || CrisisTicks < 0 ||
            MinimumEmployment is < 0 or > 100 || MinimumSupply is < 0 or > 100)
            throw new ArgumentException("Некорректные параметры города 1.15");
    }
}

// Счётчики ограничены размерами справочников и окном благополучия.
public sealed record CityAccounts
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IndustrialKit? Kit { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProcurementBook? Procurement { get; set; }
    public long[] PrivateTicks { get; init; } = new long[Enum.GetValues<EmploymentRole>().Length];
    public long[] CivicTicks { get; init; } = new long[4];
    public long[] CivicPending { get; init; } = new long[4];
    public long[] QuotaCarry { get; init; } = [];
    public long[] CurrentNeeds { get; init; } = [];
    public long[] DurableCarry { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecheckOrders { get; set; }
    public long BudgetCarry { get; set; }
    public long PreviousSavings { get; set; }
    public long DurablePaid { get; set; }
    public long DurableLocal { get; set; }
    public ImmutableArray<ConsumerFlow> Purchases { get; set; }
    public ImmutableArray<int> Scores { get; set; } = [];
    public ImmutableArray<int> Factors { get; set; } = [];
    public long Crisis { get; set; }
    public long MigrationCarry { get; set; }
    public int Rate { get; set; }
    public long RemoteCapacity { get; set; }
    public long[] MunicipalCapacity { get; init; } = [];
    internal CityAccounts Copy() => this with
    {
        PrivateTicks = [..PrivateTicks], CivicTicks = [..CivicTicks], CivicPending = [..CivicPending],
        QuotaCarry = [..QuotaCarry], CurrentNeeds = [..CurrentNeeds],
        DurableCarry = [..DurableCarry], MunicipalCapacity = [..MunicipalCapacity]
    };
    internal static CityAccounts? Create(IndustrialRules rules, long population)
    {
        if (rules.City?.Policy is not {} p) return null;
        var seats = rules.Split(population);
        int n = rules.City.Consumer!.Basket.Length;
        return new()
        {
            Procurement=p.Institutions==null ? null : ProcurementBook.New(p.Institutions),
            QuotaCarry = new long[n], CurrentNeeds = new long[n],
            DurableCarry = new long[p.Durables.Length],
            Purchases = [..p.Durables.Select(x => new ConsumerFlow(x.Item))],
            RemoteCapacity = seats[0], MunicipalCapacity = seats[1..4]
        };
    }
}

public sealed partial class SimulationEngine
{
    private CityPolicy? Policy => EconomyRules.Industry?.City?.Policy;
    // Измерение только последней проверки. Не меняет мир и не читается контроллером.
    public MigrationReading? ResearchMigration { get; private set; }

    private void ResizeCivicJobs(long population)
    {
        if (Policy is not { Development: not null, Migration: true }) return;
        var seats = EconomyRules.Industry!.Split(population);
        var state = _town!.Facts!;
        state.RemoteCapacity = seats[0];
        Array.Copy(seats, 1, state.MunicipalCapacity, 0, 3);
    }

    private int WageFactor => EconomyRules.Workshops?.WagePercent ?? 100;

    private long CrewCost(EmploymentGroup g, int count, long? wage = null) =>
        WorkshopRules.CrewPayroll(checked((wage ?? g.Wage) * count), WageFactor, g.CrewRemainder);
    private long CrewBudget(long nominal) => WorkshopRules.CrewPayroll(nominal, WageFactor, 99);

    // После успешного платежа. Резервирование само по себе временем работы не считается.
    private void RecordCrew(EmploymentGroup g, int count)
    {
        if (_town?.Facts is not {} state) return;
        if (g.Role != EmploymentRole.Production)
            g.CrewRemainder = (int)(((Int128)g.Wage * count * WageFactor + g.CrewRemainder) % 100);
        state.PrivateTicks[(int)g.Role] += count;
    }

    private void AssignCivicJobs(CommunityData t, CityPolicy policy)
    {
        var state = t.Facts!;
        var p = EconomyRules.Industry!;
        long available = _unemployed;
        int[] rates = [p.RemoteRate,p.OfficeRate,p.UtilityRate,p.SocialRate];
        for (int i = 1; i <= 3; i++)
        {
            long jobs = Math.Min(available, state.MunicipalCapacity[i-1]);
            if (rates[i] == 0 || _economy.Accounts[_treasury].Available <= p.ReserveMinor) jobs = 0;
            t.Jobs[i] = jobs;
            available -= jobs;
        }
        long target = rates[0] == 0 ? 0 : Math.Min(state.RemoteCapacity, available);
        t.Jobs[0] = !policy.DynamicEmployment || Tick == 0 ? target :
            Math.Min(target, t.Jobs[0] + (Tick % policy.RemoteRefillTicks == 0 ? 1 : 0));
    }

    private bool BeatsRemote(EmploymentGroup g) =>
        Attraction(g) * (Int128)100 > (Int128)EconomyRules.Industry!.RemoteRate * WageFactor;

    private long LocalWorkforce(long population, LaborWorkplace[] groups, Dictionary<long,int> funded)
    {
        if (_town?.Facts is not {} state) return PrivateWorkforce(population);
        long seats = state.MunicipalCapacity.Sum() + state.RemoteCapacity;
        if (Policy!.DynamicEmployment)
        {
            long competing = groups.Where(e => BeatsRemote(e.Group))
                .Sum(e => Math.Max(0L, funded.GetValueOrDefault(e.Group.Id) - e.Group.Headcount));
            seats = _town.Jobs.Sum() - Math.Min(competing, _town.Jobs[0]);
        }
        return Math.Max(0,population-seats);
    }

    private int SpendingShare(CommunityData town,int regular)
    {
        if (Policy is not {VariableSpending:true} policy || town.Consumers is not {} history ||
            town.Living is not {} living) return regular;
        return policy.SpendingShare(regular,living.Savings,_population,
            history.Recent.Any(window=>window.Items.Any(item=>item.NoMoney>0)));
    }

    // До пересмотра штата. Учитываем только завершённый цикл потребления.
    private long Migrate(CityPolicy p)
    {
        int step = EconomyRules.CityDemand!.PeriodTicks;
        if (Tick % step != 0 || _town!.Consumers!.Recent.IsEmpty) return 0;
        var state = _town.Facts!;
        var rows = _town.Consumers.Recent[^1].Items;
        static int Percent(long n, long d) => d <= 0 ? 100 : (int)Int128.Clamp((Int128)n*100/d,0,100);
        int Supply(bool food)
        {
            var goods = _town.Consumers.Recent.SelectMany(period => period.Items)
                .Where(x => (ConsumerCategory(x.Item)<3) == food).ToArray();
            return Percent(goods.Sum(x => x.LocalUnits+x.ImportUnits),goods.Sum(x => x.Demand));
        }
        int employment = Percent(_population-FreeResidents,_population);
        long budget = Portion(Earned(_basket!) - _basket!.Earned, SpendingShare(_town,EconomyRules.CityDemand.WagePercent));
        int purchasing = Percent(budget, rows.Sum(x => x.DemandMinor));
        long available = _economy.Accounts[_treasury].Available - EconomyRules.Industry!.ReserveMinor;
        int fiscal = Percent(available, Math.Max(1,_config.StartingTreasuryMinor));
        int roads = Percent(_roads.Values.Sum(x => (long)x.Level), _roads.Count * (Roads?.Stages.Length ?? 0L));
        int food = Supply(true);
        int other=Supply(false);
        if (state.Procurement is {} book && p.Institutions is {} civic)
        {
            int Blend(int value,Institution buyer) =>
                (value*(100-civic.WelfareWeight)+book.Facilities[(int)buyer].Coverage*civic.WelfareWeight)/100;
            other=(Blend(other,Institution.School)+Blend(other,Institution.Hospital))/2;
            fiscal=Blend(fiscal,Institution.TownHall);
            roads=Blend(roads,Institution.Utilities);
        }
        state.Factors = [employment,purchasing,food,other,fiscal,roads];
        int score = state.Factors.Zip(p.Weights,(x,w) => x*w).Sum()/100;
        state.Scores = [..state.Scores.Append(score).TakeLast(p.SmoothingTicks/step)];
        int smooth = state.Scores.Sum()/state.Scores.Length;
        state.Crisis = smooth < p.Thresholds[^2] ? state.Crisis+step : 0;
        int rate = p.MigrationPerMille[p.Thresholds.Count(x => x > smooth)];
        int potential = rate;
        string reason = !p.Migration ? "Disabled" :
            rate < 0 ? state.Crisis < p.CrisisTicks ? "ShortCrisis" : "Crisis" :
            _population >= Labor.MaximumPopulation ? "PopulationCap" :
            employment < p.MinimumEmployment ? "BelowEmployment" :
            food < p.MinimumSupply ? "Food" : available <= 0 ? "Treasury" :
            rate == 0 ? "Welfare" : "Growth";
        if (reason is not ("Growth" or "Crisis")) rate = 0;
        state.Rate = rate;
        Int128 total = state.MigrationCarry + (Int128)_population * rate * step;
        // Выбывают только незанятые. Отсечённый пределом поток не создаёт очередь переселенцев.
        long change = (long)Int128.Clamp(total / 1_000_000, -Math.Min(_population-1, FreeResidents),
            (Labor.MaximumPopulation ?? long.MaxValue) - _population);
        state.MigrationCarry = (long)(total % 1_000_000);
        if (rate != 0 && change == 0) reason = rate < 0 && FreeResidents == 0 ? "NoFreeResidents" : "Fraction";
        ResearchMigration = new(Tick,_config.Population,_population,Labor.MaximumPopulation,p.Migration,
            employment,purchasing,food,other,fiscal,roads,score,smooth,potential,rate,state.MigrationCarry,change,reason);
        return change;
    }
}

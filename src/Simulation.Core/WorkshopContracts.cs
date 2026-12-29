using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simulation.Core;

// Дополнительное масштабирование уже разрешённого рецепта в эксперименте 1.15.
// Разность округлённых накопленных длительностей хранит фазу в счётчике самой линии.
public sealed record ProductionTrial(int DurationPercent, int WageBasisPoints)
{
    public void Validate()
    {
        if ((DurationPercent, WageBasisPoints) is not ((150, 10000 or 8000 or 6667) or (170, 10000 or 7000 or 5882)))
            throw new ArgumentException("Unknown production experiment");
    }

    public long Ticks(long ticks, long completed = 0)
    {
        long phase = (ticks % 100 * DurationPercent * (completed % 100) + 50) % 100;
        return checked((long)(((Int128)ticks * DurationPercent + phase) / 100));
    }
}

public sealed record RecipeTiming(string Id, int Ticks, int AdvancedPercent);

/// <summary>Opt-in D1 execution; old resolved profiles keep their original production rules.</summary>
public sealed record WorkshopRules(long ServiceMinorPerFullTick = 2,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FillSingleIngredientInboundCargo = false)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecipeStaffing { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProductionTrial? Trial { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int IndustrialPace { get; init; }

    public long BatchTicks(RecipeDefinition recipe, int level, long completed = 0)
    {
        if (IndustrialPace == 0) return BatchTicks(recipe.FullStaffTicks, completed);
        // Переоснащение всего здания ускоряет даже ранее открытый ассортимент.
        int percent = level switch { 1 => 100, 2 => IndustrialPace==5 ? 77 : 74,
            3 => IndustrialPace==5 ? 59 : 55, 4 => IndustrialPace==5 ? 45 : 43, 5 => 33,
            _ => throw new ArgumentOutOfRangeException(nameof(level)) };
        return Math.Max(1, checked((recipe.FullStaffTicks * percent + 50) / 100));
    }

    public long BatchTicks(long ticks, long completed) => Trial?.Ticks(ticks, completed) ?? ticks;

    // У исторических цехов пять мест. Новые профили задают предел всех рецептов одной линии.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? StaffLimit { get; init; }
    // При отсутствии коэффициента действуют прежние единицы, формулы и округление.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CyclePercent { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<RecipeTiming> Schedule { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? WagePercent { get; init; }

    // Время партии не меняет ни стоимость энергии, ни номинальную ставку.
    public long Duration(long serviceTicks, string basis, int version)
    {
        if (Schedule.IsDefault) return Duration(serviceTicks);
        var timing = Schedule.Single(x => x.Id == basis);
        // Полная норма партии связана с исходной операцией, в том числе у версий ×5 и ×3.
        if (IndustrialPace != 0)
            return checked((timing.Ticks * (version switch { 1 => 100L, 2 => 450L, 3 => 245L,
                _ => throw new ArgumentOutOfRangeException(nameof(version)) }) + 50)/100);
        return version == 1 ? timing.Ticks :
            Math.Max(1, checked((Duration(serviceTicks) * timing.AdvancedPercent + 50) / 100));
    }

    public long Duration(long ticks) => checked((ticks * (CyclePercent ?? 100) + 50) / 100);

    // Исходная сетка ставок остаётся в сотых за базовый тик. Для работников цеха
    // объявляем целую ставку за 100 тиков нового цикла, округлив её только один раз.
    private long BaseRate(long nominal) => CyclePercent is int percent
        ? checked((long)(((Int128)nominal * 10000 + percent / 2) / percent))
        : checked(nominal * 100);

    // Округление котировки не влияет на перенос дробной части реальной выплаты.
    private Int128 RateNumerator(long nominal) =>
        (Int128)BaseRate(nominal) * (WagePercent ?? 1) * (Trial?.WageBasisPoints ?? 1);
    internal int Denominator => Trial != null ? 100_000_000 : WagePercent.HasValue ? 10000 : 100;
    public static long CrewPayroll(long nominal, int factor, int remainder = 0) =>
        checked((long)(((Int128)nominal * factor + remainder) / 100));

    public long Rate100(long nominal) =>
        checked((long)((RateNumerator(nominal) * 100 + Denominator / 2) / Denominator));

    // Сметы поддержки и стартовых активов остаются рассчитанными через прежнюю Payroll.
    public long ProductionPayroll(long nominal, long peopleTicks) =>
        checked((long)((RateNumerator(nominal) * peopleTicks + Denominator - 1) / Denominator));

    public static long MarketRate(WorkshopRules? rules, EmploymentRole role, long nominal) =>
        rules?.CyclePercent is null ? nominal :
        role == EmploymentRole.Production ? rules.Rate100(nominal) : checked(nominal * (rules.WagePercent ?? 100));

    public static long Payroll(WorkshopRules? rules, long nominal, long peopleTicks) =>
        rules?.CyclePercent is null ? checked(nominal * peopleTicks) :
        checked((long)(((Int128)rules.BaseRate(nominal) * (rules.WagePercent ?? 100) * peopleTicks + 9999) / 10000));

    public (long Paid, int Remainder) Accrue(long nominal, int staff, int remainder)
    {
        if (CyclePercent is null) return (checked(nominal * staff), 0);
        Int128 sum = RateNumerator(nominal) * staff + remainder;
        return (checked((long)(sum / Denominator)), (int)(sum % Denominator));
    }

    internal int Places => StaffLimit ?? 5;

    public int Productivity(int staff, RecipeDefinition recipe)
    {
        if (!RecipeStaffing) return Rate(staff);
        if (StaffLimit is null) return Math.Min(100, staff * 100 / recipe.RequiredStaff);
        if (staff < recipe.MinimumStaff) return 0;
        if (staff >= recipe.RequiredStaff) return 100;
        // Линейная интерполяция по (штат %, выпуск %) через 20/10, 40/30, 80/80.
        // Округление вниз единожды. Неполная смена не экономит человеко-тиков.
        int full = recipe.RequiredStaff;
        int share = staff * 100;
        if (share <= 20 * full) return Math.Max(1, share / (2 * full));
        if (share <= 40 * full) return share / full - 10;
        if (share <= 80 * full) return 5 * share / (4 * full) - 20;
        return share / full;
    }

    public static int Rate(int staff) => staff switch { 0 => 0, 1 => 25, 2 => 45, 3 => 65, 4 => 85, 5 => 100, _ => throw new ArgumentOutOfRangeException(nameof(staff)) };
    public void Validate()
    {
        Trial?.Validate();
        if (IndustrialPace is < 0 or > 5 || IndustrialPace != 0 &&
            (Trial != null || CyclePercent is null || Schedule.IsDefaultOrEmpty || Schedule.Any(x=>x.Ticks>10000)))
            throw new ArgumentException("Invalid industrial progression");
        if (Trial != null && (CyclePercent is null || WagePercent is null))
            throw new ArgumentException("Production trial requires industrial payroll");
        if (!Schedule.IsDefault && (Schedule.IsEmpty || Schedule.DistinctBy(x => x.Id).Count() != Schedule.Length ||
            Schedule.Any(x => x.Ticks <= 0 || x.AdvancedPercent is < 1 or > 100)) ||
            WagePercent is < 100 or > 200)
            throw new ArgumentException("Invalid production schedule");
        if (CyclePercent is not null && (CyclePercent is not (100 or 125 or 150) || StaffLimit is null))
            throw new ArgumentException("Invalid industrial cycle");
        if (ServiceMinorPerFullTick is < 0 or > 10000) throw new ArgumentException("Invalid workshop service cost");
        if (StaffLimit is < 1 or > 100 || StaffLimit.HasValue && !RecipeStaffing)
            throw new ArgumentException("Workshop staff limit requires recipe staffing and 1..100 places");
    }
}
public sealed record WorkshopOutfit(long PriceMinor, ImmutableArray<MaterialCost> Materials, long Ticks = 60);
public sealed record WorkshopBatchTerms(RecipeDefinition Recipe, long WageMinor, long ServiceMinorPerFullTick);
public sealed record WorkshopView(long Id, EmploymentGroupId GroupId, string RecipeId, bool Enabled,
    int Staff, string ReasonCode, long BatchId, long WorkDone, long WorkRequired,
    long CompletedBatches, long ServicePaidMinor, long? BatchWageMinor, int ProductivityPercent);
public sealed record WorkshopInstallation(long Id, EnterpriseId Enterprise, long StartTick, long EndTick,
    long PriceMinor, ImmutableArray<MaterialCost> Materials, string CommandId);
internal sealed record SavedWorkshop(long Enterprise, SavedEnterprise Unit);
internal sealed record WorkshopTurn(long Id, long LastStart);
internal sealed record WorkshopCheckpoint(long StartSerial, WorkshopTurn[] Turns,
    SavedWorkshop[] Additional, WorkshopInstallation[] Installations);

using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simulation.Core;

/// <summary>Opt-in D1 execution; old resolved profiles keep their original production rules.</summary>
public sealed record WorkshopRules(long ServiceMinorPerFullTick = 2,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FillSingleIngredientInboundCargo = false)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecipeStaffing { get; init; }

    // У исторических цехов пять мест. Новые профили задают предел всех рецептов одной линии.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? StaffLimit { get; init; }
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

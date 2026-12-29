namespace Simulation.Core;

/// <summary>Параметры профиля. Ноль партий означает расчёт по сроку подвоза.</summary>
public sealed record ContinuousSupplyRules(int TargetBatches = 0, int ReviewTicks = 20, int SafetyBatches = 1,
    int DispatchLoadPercent = 60, bool LocalOrders = true)
{
    internal const int MaximumMaintenanceBatch=12;
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ForecastOrders {get;init;}

    // Ноль сохраняет прежнюю закупку деталей по одной даже при долге.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int MaintenanceBatch {get;init;}

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AdaptiveMaintenance { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AdaptiveMaintenanceV2 { get; init; }

    // У владельца появляется вариант личной покупки при долге по ТО.
    // Разрешения и ценовой предел снабженца остаются в его поручении.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ServicePricing { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReuseOutput { get; init; }

    internal void Validate(bool flexible=false)
    {
        if (TargetBatches<0 || !flexible && TargetBatches>12 || ReviewTicks is < 1 or > 240 || SafetyBatches is < 0 or > 4 ||
            DispatchLoadPercent is < 0 or > 100 || MaintenanceBatch is <0 or >MaximumMaintenanceBatch || MaintenanceBatch>0 && !ForecastOrders ||
            AdaptiveMaintenance && (!ForecastOrders || MaintenanceBatch>0) || AdaptiveMaintenanceV2 && !AdaptiveMaintenance ||
            ServicePricing && !ForecastOrders)
            throw new ArgumentException("Invalid continuous supply rules");
    }
}

/// <summary>Добровольный местный заказ с доставкой. Цена и остаток денег указаны в сотых долях монеты.</summary>
public sealed record SupplyPolicy(int TargetBatches, long CeilingMinor, long ReserveMinor)
{
    internal bool ValidFor(bool flexible) => TargetBatches>=0 && (flexible || TargetBatches<=12) && CeilingMinor > 0 && ReserveMinor >= 0;
}

/// <summary>Решение владельца и незакрытая часть соответствующей заявки. Принятые договоры существуют отдельно.</summary>
public sealed record SupplyPlan(string ItemId, SupplyPolicy Policy, long OfferId = 0);

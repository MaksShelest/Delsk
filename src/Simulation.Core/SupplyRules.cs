using System.Collections.Immutable;

namespace Simulation.Core;

public sealed record BoxSize(string Item, int Units);
public sealed record SupplyRules(ImmutableArray<BoxSize> Boxes, int ServiceTicks=500, int BayCapacity=512,
    int ReceiptTicks=1000, int MaxTerm=50000,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    LivingRules? Living=null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool FinishAcceptedLoads {get;init;}

    // Время ожидания вносит единицу, работа каждой линии добавляет 199.
    public static int ServiceLoad(int workingLines) => checked(1 + 199 * workingLines);
    public long ServiceDenominator() => checked(200L * ServiceTicks);

    public int PerBox(string item)=>Boxes.FirstOrDefault(b=>b.Item==item)?.Units??0;
    public static long PackedVolume(long units,long unit)=>checked((units*unit*3+4)/5);
    public static int Efficiency(int damage) => damage switch
    {
        <1000=>100, <2500=>95, <5000=>80, <7500=>60, <9000=>40, _=>20
    };
    public static int Waste(int damage) => damage switch { <5000=>0, <7500=>10, <9000=>25, _=>50 };
    internal void Validate(IndustrialRules rules)
    {
        Living?.Validate();
        if (rules.Packaging || !rules.Automation || rules.City?.Policy==null ||
            ServiceTicks is <1 or >100000 || BayCapacity is <1 or >100000 ||
            ReceiptTicks is <1 or >100000 || MaxTerm is <2 or >1000000 ||
            Boxes.IsDefaultOrEmpty || Boxes.Any(b=>b.Units is <1 or >1000 || b.Item is "" or "box") ||
            Boxes.DistinctBy(b=>b.Item).Count()!=Boxes.Length)
            throw new ArgumentException("Invalid supply rules");
    }
}

public sealed partial class SimulationEngine
{
    private SupplyRules? SupplyProfile=>EconomyRules.Industry?.Supply;
}

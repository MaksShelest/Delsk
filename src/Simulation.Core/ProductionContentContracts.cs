using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simulation.Core;

public sealed record ImportSupply(string ItemId,long Package,long RefreshTicks,long UnitPriceMinor);
public sealed record RecipeVersionLink(string BaseRecipe,string RecipeId,int Version,int TechnologyLevel);
public sealed record WorkshopModernization(int Version,long PriceMinor,ImmutableArray<MaterialCost> Materials,long Ticks);
public sealed record ProductionContentRules(ImmutableArray<ImportSupply> Imports,ImmutableArray<RecipeVersionLink> Versions,ImmutableArray<WorkshopModernization> Modernizations,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CapitalTradeRules? Trade=null);
public sealed record CapitalTradeRules(int ShortagePeriods=1, int CyclePeriods=6, int PriceSwingPercent=6,
    int VolumeSwingPercent=30, int SpreadPercent=100, bool Enabled=true)
{
    // Одинаковое округление для терминала и статической сметы лаборатории.
    public long DeliveredPrice(long basis, ImportSupply rule, int change)
    {
        if (!Enabled) return rule.UnitPriceMinor;
        Int128 markup = ((Int128)(rule.UnitPriceMinor - basis) * SpreadPercent + 99) / 100;
        return checked((long)Int128.Max(basis + 1, (((Int128)basis + markup) * (100 + change) + 99) / 100));
    }
}
public sealed record ImportStock(string ItemId,long Remaining,long NextRefreshTick);
public sealed record ImportPickup(ParticipantId Owner,InventoryId Inventory);
public sealed record WorkshopTechnology(long Workshop,int Version);
public sealed record ModernizationProject(long Id,long Enterprise,long Workshop,int Version,long StartedTick,long EndTick,string CommandId);
public sealed record ProductionContentState(ImmutableArray<ImportStock> Imports,ImmutableArray<ImportPickup> Pickups,ImmutableArray<WorkshopTechnology> Technologies,ImmutableArray<ModernizationProject> Projects);
public sealed record ProductionContentObservation(ImmutableArray<ImportStock> Imports,InventoryId? Pickup,ImmutableArray<WorkshopTechnology> Technologies,ImmutableArray<ModernizationProject> Projects,ProductionContentRules Rules,Cell Terminal);

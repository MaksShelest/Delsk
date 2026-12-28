using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simulation.Core;

public sealed record VehicleModel(string Id, string Name, int Speed, long CapacityVolume, long PriceMinor,
    long HandlingMax, bool MaterialsOnly = false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? EquipmentTypeId=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] int EquipmentLevel=0);
public sealed record HandlingUpgrade(int Level, long Throughput, long PriceMinor, ImmutableArray<MaterialCost> Materials,
    long Ticks, int Staff = 1, long ServiceMinor = 0);
public sealed record FleetRules(ImmutableArray<VehicleModel> Models, ImmutableArray<HandlingUpgrade> Kits,
    ImmutableArray<HandlingUpgrade> Platforms, int SupplyTicks = 500, int MinimumStockTicks = 2500,
    int PurchaseWindowTicks = 5, long WageMinor = 20,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] int EquipmentDealerVersion=0)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int BaseHandling { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool SmallVan {get;init;}
    public long Handling(VehicleModel model) => BaseHandling == 0 ? 10 : Math.Min(BaseHandling, model.HandlingMax);
}
public sealed record DealerVehicle(long Id, string ModelId, Cell Position, long DeliveredTick);
public sealed record VehiclePurchase(long VehicleId, ParticipantId Owner, string ModelId, long Tick, long PriceMinor, string CommandId);
public sealed record VehiclePurchaseRequest(long VehicleId, ParticipantId Actor, long CutoffTick, string CommandId)
{
    public string MoneyHold => "vehicle-purchase:" + CommandId;
}
/// <summary>A paid request for a model that has no free physical bay yet. Version 2 dealer only.</summary>
public sealed record VehicleCatalogWait(ParticipantId Actor, string ModelId, string CommandId)
{
    public string MoneyHold => "vehicle-purchase:" + CommandId;
}
public sealed record HandlingInstallation(int Level, long StartedTick, long CompletionTick);
// Position belongs solely to CargoInventory; neither an actor nor logistics owns a copy of the vehicle.
public sealed record OwnedVehicle(long Id, ParticipantId Owner, string ModelId, InventoryId CargoInventory,
    long Driver = 0, int HandlingLevel = 0, HandlingInstallation? Installation = null,
    int OffsetX = SimulationEngine.TravelCenter, int OffsetZ = SimulationEngine.TravelCenter,
    int FacingX = 0, int FacingZ = -1);
public sealed record VehicleView(OwnedVehicle Vehicle, VehicleModel Model, Cell Position, string State, LogisticsId Logistics);
public sealed record LoadingPlatform(long Id, long Building, int Level, HandlingInstallation? Installation, long LastWorkedTick, EmploymentView Group)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long LastDemandTick { get; init; }
}
public sealed record FleetState(ulong RandomState, long NextSupplyTick, ImmutableArray<DealerVehicle> Stock,
    ImmutableArray<OwnedVehicle> Vehicles, ImmutableArray<VehiclePurchaseRequest> Requests,
    ImmutableArray<VehiclePurchase> Purchases, ImmutableArray<LoadingPlatform> Platforms)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<VehicleCatalogWait> CatalogWaits { get; init; }
}
public sealed record FleetObservation(Cell Dealer, ImmutableArray<VehicleModel> Models, ImmutableArray<DealerVehicle> Stock,
    ImmutableArray<VehicleView> Vehicles, ImmutableArray<VehiclePurchaseRequest> OwnRequests,
    ImmutableArray<LoadingPlatform> Platforms, ImmutableArray<HandlingUpgrade> Kits, ImmutableArray<HandlingUpgrade> PlatformUpgrades,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<EquipmentTypeDefinition> EquipmentTypes=default,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long NextSupplyTick=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<VehicleCatalogWait> CatalogWaits=default,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] int BaseHandling=0)
{
    public long LoadingRate(VehicleModel model, int level) => level == 0
        ? Math.Min(BaseHandling == 0 ? 10 : BaseHandling, model.HandlingMax)
        : Kits.Single(k => k.Level == level).Throughput;
}
internal sealed class PlatformState(long id, long building, long owner, long wage)
{
    public long Id { get; } = id;
    public long Building { get; } = building;
    public int Level { get; set; } = 1;
    public HandlingInstallation? Installation { get; set; }
    public long LastWorkedTick { get; set; }
    public long LastDemandTick { get; set; }
    public EmploymentGroup Group { get; } = new(id, owner, 0, 1, wage, EmploymentRole.Handling);
    public LoadingPlatform View() => new(Id, Building, Level, Installation, LastWorkedTick, Group.View()) { LastDemandTick = LastDemandTick };
}

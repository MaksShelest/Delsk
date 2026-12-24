using System.Collections.Immutable;

namespace Simulation.Core;

// Immutable allowlist: no ScenarioDefinition, world hash, seed, journal or foreign accounts/stock.
public record ControllerInventory(InventoryId Id, Cell Position, long Capacity, long OccupiedVolume,
    long ReservedCapacity, ImmutableArray<StockView> Stock);
public record ControllerBuilding(BuildingId Id, string TypeId, BuildingKind Kind, int Level, Cell Position,
    ImmutableArray<Cell> Footprint, InventoryId InputId, InventoryId? OutputId);
public record ControllerBuildingLevel(int Level, string RecipeId, long PriceMinor,
    ImmutableArray<MaterialCost> Materials, long InputCapacity, long OutputCapacity, int StaffCapacity,
    long WageMinor, int WorkRateMultiplier, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<string> AdditionalRecipeIds = default,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int WorkshopSlots=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<Cell> Footprint=default,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long ConstructionTicks=0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> UnlockedRecipes => string.IsNullOrEmpty(RecipeId) ? [] : new[]{RecipeId}.Concat(AdditionalRecipeIds.IsDefault ? [] : AdditionalRecipeIds);
}
public record ControllerBuildingType(string Id, BuildingKind Kind, ImmutableArray<Cell> Footprint,
    ImmutableArray<ControllerBuildingLevel> Levels,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorkshopOutfit? WorkshopOutfit=null);
public record ControllerEquipmentType(string Id, string ItemId, ImmutableArray<EquipmentLevelDefinition> Levels,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<string> Items = default)
{
    public bool Accepts(string item) => Items.IsDefault || Items.IsEmpty ? item == ItemId : Items.Contains(item);
    public string[] CompatibleItems() => Items.IsDefault || Items.IsEmpty ? [ItemId] : Items.ToArray();
}
public record ControllerMap(int Width, int Height, ImmutableArray<Cell> BlockedCells,
    ImmutableArray<ResourceNodeDefinition> ResourceNodes, ImmutableArray<ItemDefinition> Items,
    ImmutableArray<RecipeDefinition> Recipes, int MoveTicksPerCell, int HarvestTicksPerUnit, int TradeWindowTicks,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int MovementSpeedDivisor=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<Cell> MovementCorridor=default,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<Cell> MovementPublicRoad=default,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<Cell> MovementRestrictedTurns=default,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] MovementRules? Movement=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] VehicleControlRules? VehicleControl=null);
public record PaidSale(string Item, long Quantity, long Minor, string Channel);
public record ControllerEconomics(LaborSettings Labor,HandlingRules Handling,int WageExponent,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorkshopRules? Workshops=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ResourceRightsRules? ResourceRights=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IndustrialParcelRules? IndustrialParcels=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? StartingIndustry=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] EnterpriseSupplyRules? EnterpriseSupply=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] HandcartView? Handcart=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool BasicStalls=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IndustrialRules? Industry=null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<PaidSale> Receipts { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IndustrialOpening { get; init; }
}
public record ControllerObservation(long Tick, ParticipantView Participant, AccountView Account,
    ImmutableArray<ControllerInventory> Inventories, ImmutableArray<EnterpriseView> Enterprises,
    ImmutableArray<CapitalOfferView> CapitalOffers, ImmutableArray<PlotView> Plots,
    ImmutableArray<ControllerBuilding> Buildings, ImmutableArray<ControllerBuildingType> BuildingTypes,
    ImmutableArray<EmploymentView> EmploymentGroups, ImmutableArray<PublicEmploymentView> LaborMarket,
    long Population, long Unemployed, ImmutableArray<EquipmentView> Equipment,
    ImmutableArray<ControllerEquipmentType> EquipmentTypes, ControllerMap Map,
    ImmutableArray<MarketOfferView> MarketOffers, ImmutableArray<MarketBidView> OwnMarketBids,
    ImmutableArray<MarketAllocationView> OwnMarketAllocations, MarketSettings MarketRules, ImmutableArray<BuyOfferView> BuyOffers, ImmutableArray<SupplyRequest> OwnSupplyRequests,
    ImmutableArray<DeliveryContractView> OwnDeliveryContracts, DeliverySettings DeliveryRules, ImmutableArray<LogisticsView> OwnLogistics, LogisticsSettings LogisticsRules,
    ImmutableArray<MarketPricePoint> CapitalPrices, ImmutableArray<MarketPricePoint> CapitalPriceHistory, ElectionObservation Elections, SupportObservation Support, CityEconomy City)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ControllerEconomics? Economics {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DevelopmentObservation? Development {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FleetObservation? Fleet {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RetailView? Retail {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Cell? MunicipalOffice {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CityDemandView? CityDemand {get;init;}
    public RoadObservation? Roads {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PersonalAccount? PersonalAccount {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public ServiceObservation? Services {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public EconomicOpportunities? EconomicOpportunities {get;init;}
    public ProductionContentObservation? ProductionContent {get;init;}
    public System.Collections.Immutable.ImmutableArray<ResourceSiteView> Resources { get; init; } = [];
    public System.Collections.Immutable.ImmutableArray<TradeNegotiation> Negotiations {get;init;}=[];
    public NegotiationSettings NegotiationRules {get;init;}=new();
    public System.Collections.Immutable.ImmutableArray<ParticipantId> TradingParticipants {get;init;}=[];
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProvincialProgramView? ProvincialProgram {get;init;}
}
public record ModelDecisionTrace(string DecisionId, long RequestedTick, long ApplyTick, long SessionEpoch,
    string Resolution, string ReasonCode, string RequestJson, string? ResponseJson = null,
    long? LatencyMilliseconds = null, long? PromptTokens = null, long? CompletionTokens = null, string? Model = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int RetryCount {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ModelDecisionEvidence? Evidence { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ModelAdviceTiming? AdviceTiming { get; init; }
}
public record ModelAdviceTiming(long? ReplyObservedTick, long? ResolvedTick, int PromptBytes,
    long? QueueMilliseconds, long? PromptMilliseconds, long? GenerationMilliseconds, long? LoadMilliseconds);
public record ModelDecisionEvidence(string? ApiOutcome, bool? Parsed, string? SelectedOption,
    string? BaselineGoal, bool? SameAsBaseline);
public record BusinessDecision(long Plant, long Workshop, string Item, string Constraint, long Need,
    long Available, long Cost, long Benefit, long Duration, int RiskPercent, int Options, string Strategy,
    string Review, long Stalled, long ReviewAt, string[] Excluded);
public record ControllerDecision(string Goal, string Reason, ImmutableArray<GameAction> Actions, bool Record = true,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ModelDecisionTrace? ModelTrace = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<UtilityScore>? Candidates = null, int PlanStep = 0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? InvestmentId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BusinessDecision? Business {get;init;}
}
public record UtilityScore(string Goal,string Reason,long Score,int Steps);
public record ControllerCheckpoint(string Kind, int Version, ParticipantId Actor, string StateJson, ImmutableArray<string> PendingCommandIds);
public record ControllerSessionContext(string SessionId, long Epoch, long Tick, bool Restored);
public record BallotDecision(ParticipantId? Candidate, string Reason, ModelDecisionTrace? ModelTrace = null);

/// <summary>Replaceable policy; only the host assigns identity and submits validated commands.</summary>
public interface IController
{
    ParticipantId Actor { get; }
    ControllerDecision Decide(ControllerObservation observation, ImmutableArray<CommandResult> ownResults);
    ControllerCheckpoint Capture();
    void CommandSubmitted(string commandId);
    void BindSession(ControllerSessionContext context) { }
    void BeginDecisionBarrier(long tick) { }
    void EndDecisionBarrier(long tick) { }
    bool WaitingForModel => false;
    bool UsesEconomicPlanning=>false;
    bool UsesSaleFeedback => false;
    void BeginBallotBarrier(long barrier) { }
    void EndBallotBarrier(long barrier, long election) { }
    BallotDecision DecideBallot(ControllerObservation observation) => new(observation.Elections.Voting?.RequiredCandidate ?? observation.Elections.OwnChoice ?? Actor, "ExplicitSelfBallot");
}

public sealed partial class SimulationEngine
{
    // Одинаковая для всех участников неизменяемая часть наблюдения. При загрузке
    // создаётся заново из сохранённой конфигурации. Права и остатки в неё не входят.
    private sealed record ControllerCatalog(ImmutableArray<ControllerBuildingType> Buildings,
        ImmutableArray<ControllerEquipmentType> Equipment, ImmutableArray<ResourceNodeDefinition> Nodes,
        ImmutableArray<ItemDefinition> Items, ImmutableArray<RecipeDefinition> Recipes);
    private ControllerCatalog? _controllerCatalog;
    private ControllerCatalog CreateControllerCatalog() => new(
            CopyBuildingCatalog().Select(t => new ControllerBuildingType(t.Id, t.Kind, [.. t.Footprint],
                t.Levels.Select(l => new ControllerBuildingLevel(l.Level, l.RecipeId, l.PriceMinor,
                    [.. l.Materials], l.InputCapacity, l.OutputCapacity, l.StaffCapacity,
                    l.WageMinor, l.WorkRateMultiplier, l.AdditionalRecipeIds,l.WorkshopSlots,l.Footprint,Development is null?0:l.ConstructionTicks)).ToImmutableArray(),t.WorkshopOutfit)).ToImmutableArray(),
            CopyEquipmentCatalog().Select(t => new ControllerEquipmentType(t.Id, t.ItemId, [.. t.Levels], t.Items)).ToImmutableArray(),
            [.. _config.ResourceNodes], [.. _config.Items], [.. _config.Recipes]);

    private ControllerMap? _lastControllerMap;
    private static bool SameNavigation(ControllerMap a, ControllerMap b) =>
        a.BlockedCells.AsSpan().SequenceEqual(b.BlockedCells.AsSpan()) &&
        a.MovementCorridor.AsSpan().SequenceEqual(b.MovementCorridor.AsSpan()) &&
        a.MovementPublicRoad.AsSpan().SequenceEqual(b.MovementPublicRoad.AsSpan()) &&
        a.MovementRestrictedTurns.AsSpan().SequenceEqual(b.MovementRestrictedTurns.AsSpan()) &&
        (a with { BlockedCells=b.BlockedCells, MovementCorridor=b.MovementCorridor,
            MovementPublicRoad=b.MovementPublicRoad, MovementRestrictedTurns=b.MovementRestrictedTurns }) == b;

    public ControllerObservation ObserveController(ParticipantId actor,bool economicPlanning=false)
    {
        ObservationBoundary?.Invoke("begin", actor.Value);
        var o = Observe(actor, includeCatalogs:false);
        var catalog = _controllerCatalog ??= CreateControllerCatalog();
        ObservationBoundary?.Invoke("projection", actor.Value);
        var services = ServicesOf(actor);
        ObservationBoundary?.Invoke("catalog", actor.Value);
        var opportunities = economicPlanning ? EconomicOpportunitiesOf(actor, services) : null;
        ObservationBoundary?.Invoke("opportunities", actor.Value);
        var road=_config.Layout?.InitialCityDirtCells.FirstOrDefault(o.Participant.Position)??o.Participant.Position;
        int moveTicks=economicPlanning&&Fleet is not null?80/FleetSpeed(road,road):_config.MoveTicksPerCell;
        var navigation=UsesAcceleratedMovement&&Roads is not null?_controllerBatchNavigation??MovementNavigationSnapshot():null;
        var map = _controllerBatchMap;
        if (map is null || map.MoveTicksPerCell != moveTicks)
        {
            map = new(_config.MapWidth, _config.MapHeight, _controllerBatchWalls ?? BlockedCells(), catalog.Nodes,
                catalog.Items, catalog.Recipes, moveTicks, _config.HarvestTicksPerUnit, _config.TradeWindowTicks,
                UsesAcceleratedMovement?Movement.SpeedDivisor:0, navigation?.Corridor??default, navigation?.Public??default,
                navigation?.Restricted??default, Movement.Version==2?Movement:null, _config.Economy?.VehicleControl);
            // Участки, стройки, стены и проезды проверяются заново до переиспользования карты.
            if (_lastControllerMap is { } prior && SameNavigation(map,prior)) map = prior;
            else _lastControllerMap = map;
            if (_controllerBatchView is not null) _controllerBatchMap = map;
        }
        var result = new ControllerObservation(o.Tick, o.Participant, o.Account,
            o.OwnInventories.Select(i => new ControllerInventory(i.Id, i.Position, i.Capacity,
                i.OccupiedVolume, i.ReservedCapacity, [.. i.Stock])).ToImmutableArray(),
            [.. o.OwnEnterprises], _controllerBatchOffers ?? o.CapitalOffers.ToImmutableArray(), _controllerBatchPlots ?? [.. o.Plots],
            o.OwnBuildings.Select(b => new ControllerBuilding(b.Id, b.TypeId, b.Kind, b.Level,
                b.Position, [.. b.Footprint], b.InputId, b.OutputId)).ToImmutableArray(),
            catalog.Buildings,
            [.. o.OwnEmploymentGroups], [.. o.LaborMarket], o.Population, o.Unemployed, [.. o.OwnEquipment],
            catalog.Equipment,
            map, [.. o.MarketOffers], [.. o.OwnMarketBids], [.. o.OwnMarketAllocations], o.MarketRules, [.. o.BuyOffers], [.. o.OwnSupplyRequests], [.. o.OwnDeliveryContracts], o.DeliveryRules, [.. o.OwnLogistics], o.LogisticsRules, o.CapitalPrices, o.CapitalPriceHistory, o.Elections, o.Support, o.City) { Retail=RetailOf(actor),MunicipalOffice=SupplyProfile!=null && Policy is {Contracts:not ContractAccess.Disabled}?TownHall:null,CityDemand=o.CityDemand,EconomicOpportunities=opportunities,Services=services,PersonalAccount=Billing is null?null:AccountOf(actor),Roads=RoadsOf(actor),Fleet=FleetOf(actor),ProductionContent=ProductionContentOf(actor),Development=DevelopmentOf(actor),Economics=new(Labor,EconomyRules.Handling??new(),EconomyRules.WageAttractionExponent,_config.Economy?.Workshops,EconomyRules.ResourceRights,EconomyRules.IndustrialParcels,OwnStartingIndustry(actor.Value),EconomyRules.EnterpriseSupply,HandcartOf(actor),EconomyRules.StartingSpecializations?.Opening is not null,EconomyRules.Industry)
            { IndustrialOpening=EconomyRules.StartingSpecializations?.IndustrialOpening==true },ProvincialProgram=ProvincialProgramOf(actor),Resources = o.Resources,Negotiations=o.Negotiations,NegotiationRules=o.NegotiationRules,TradingParticipants=o.TradingParticipants };
        ObservationBoundary?.Invoke("extensions", actor.Value);
        return result;
    }
}

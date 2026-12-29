using System.Security.Cryptography;
using System.Text.Json;

namespace Simulation.Core;

internal sealed class GridMap
{
    private readonly int _width;
    private readonly int _height;
    private readonly HashSet<Cell> _blocked;
    public GridMap(ScenarioDefinition scenario):this(scenario.MapWidth,scenario.MapHeight,scenario.BlockedCells) {}
    public GridMap(int width,int height,IEnumerable<Cell> blocked)
    {_width=width;_height=height;_blocked=blocked.ToHashSet();}
    private HashSet<Cell> _buildingWalls = [];
    // Набор заменяется целиком, после публикации не мутирует.
    internal object WallIdentity => _buildingWalls;
    private readonly Dictionary<(Cell,Cell),Cell[]> _paths=[];
    public void SetBuildingWalls(IEnumerable<Cell> walls)
    {
        _buildingWalls=walls.ToHashSet();
        _paths.Clear();
    }
    public bool Walkable(Cell c) => c.X >= 0 && c.Z >= 0 && c.X < _width && c.Z < _height && !_blocked.Contains(c) && !_buildingWalls.Contains(c);
    public Dictionary<Cell,int> DistancesFrom(Cell source)
    {
        if(!Walkable(source))throw new RuleViolation("NoPath");
        var distances = new Dictionary<Cell, int> { [source] = 0 };
        var queue = new Queue<Cell>();
        queue.Enqueue(source);
        while (queue.TryDequeue(out var cell))
        {
            int distance = checked(distances[cell] + 1);
            foreach (var direction in Directions)
            {
                var next = new Cell(cell.X + direction.X, cell.Z + direction.Z);
                if (Walkable(next) && distances.TryAdd(next, distance)) queue.Enqueue(next);
            }
        }
        return distances;
    }

    // Canonical neighbor order is part of rules-v1.
    private static readonly Cell[] Directions = [new(1, 0), new(0, 1), new(-1, 0), new(0, -1)];

    public Cell[] FindPath(Cell source, Cell destination, Func<Cell, bool>? allow = null)
    {
        if (!Walkable(source) || !Walkable(destination) || source != destination && allow is not null && !allow(destination))
            throw new RuleViolation("NoPath");
        // Только статические пути. Направление важно для канонического порядка.
        if (allow is null)
            lock (_paths)
                if (_paths.TryGetValue((source,destination),out var saved)) return saved.ToArray();
        var previous = new Dictionary<Cell, Cell> { [source] = source };
        var queue = new Queue<Cell>();
        queue.Enqueue(source);
        while (queue.TryDequeue(out var cell))
        {
            if (cell == destination)
            {
                var path = new List<Cell> { cell };
                while (cell != source) { cell = previous[cell]; path.Add(cell); }
                path.Reverse();
                if (allow is null && path.Count<=1024)
                {
                    lock (_paths)
                    {
                        if (_paths.Count>=512) _paths.Clear();
                        _paths[(source,destination)]=path.ToArray();
                    }
                }
                return path.ToArray();
            }
            foreach (var direction in Directions)
            {
                var next = new Cell(cell.X + direction.X, cell.Z + direction.Z);
                if (Walkable(next) && !previous.ContainsKey(next) && (allow is null || allow(next)))
                {
                    previous.Add(next, cell);
                    queue.Enqueue(next);
                }
            }
        }
        throw new RuleViolation("NoPath");
    }
}
internal sealed class ActorState(long id, long account, long inventory, Cell position)
{
    public long Id { get; } = id;
    public long Account { get; } = account;
    public long Inventory { get; } = inventory;
    public Cell Position { get; set; } = position;
    public PersonalJob? Job { get; set; }
    public int OffsetX { get; set; } = SimulationEngine.TravelCenter;
    public int OffsetZ { get; set; } = SimulationEngine.TravelCenter;
    public int HeadingX { get; set; }
    public int HeadingZ { get; set; }
    public int FacingX { get; set; }
    public int FacingZ { get; set; } = -1;
}
internal sealed class PersonalJob(long id, string kind, long startTick, long completionTick,
    Cell[] path, string item, long quantity, string capacityHold, string commandId, long equipmentId = 0)
{
    public long Id { get; } = id;
    public string Kind { get; } = kind;
    public long StartTick { get; } = startTick;
    public long CompletionTick { get; set; } = completionTick;
    public Cell[] Path { get; } = path;
    public int PathIndex { get; set; }
    public int SegmentTicks { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long TrafficWaitTime {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long[]? TimedEdges {get;set;}
    public string Item { get; } = item;
    public long Quantity { get; } = quantity;
    public string CapacityHold { get; } = capacityHold;
    public string CommandId { get; } = commandId;
    public long EquipmentId { get; } = equipmentId;
}
internal sealed class BatchState(long id, string hold, long required, string recipeId="", System.Collections.Immutable.ImmutableArray<MaterialCost> inputs=default)
{
    public long Id { get; } = id;
    public string RecipeId {get;}=recipeId;
    public System.Collections.Immutable.ImmutableArray<MaterialCost> Inputs {get;}=inputs.IsDefault?[]:inputs;
    public string Hold { get; } = hold;
    public long WorkRequired { get; } = required;
    public long WorkDone { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WorkshopBatchTerms? Terms {get;set;}
    public long EnergyPaid { get; set; }
}
internal sealed class EnterpriseState(EnterpriseDefinition definition, long input, long output, RecipeDefinition recipe)
{
    public int PayrollRemainder { get; set; }
    public DelegatedWork? Delegation { get; set; }
    public System.Collections.Immutable.ImmutableArray<SupplyPlan> SupplyPlans { get; set; } = [];
    public EnterpriseDefinition Definition { get; set; } = definition;
    public EmploymentGroup Group { get; } = new(definition.Id, definition.OwnerId, definition.Staff, definition.Capacity, definition.WageMinor);
    public long Input { get; } = input;
    public long Output { get; } = output;
    public RecipeDefinition Recipe { get; set; } = recipe;
    public bool Enabled { get; set; } = definition.Enabled;
    public string Reason { get; set; } = definition.Enabled ? "NoInputs" : "UserPaused";
    public BatchState? Batch { get; set; }
    public long Completed { get; set; }
    public long EnergyPaid { get; set; }
}
internal sealed class CapitalOffer(CapitalOfferDefinition definition, string budgetHold)
{
    public CapitalOfferDefinition Definition { get; } = definition;
    public string BudgetHold { get; } = budgetHold;
    public long Remaining { get; set; } = definition.Quantity;
    public long? Cutoff { get; set; }
    public int Window { get; set; } = 1;
    public long CreatedTick { get; set; }
    public long? ExpiresAtTick { get; set; }
    public long ReleasedQuantity { get; set; }
    public Dictionary<long, SupplyRequest> SupplyRequests { get; } = [];
    private CapitalOfferView? _closed;
    internal CapitalOfferView Snapshot()
    {
        // Один снимок закрытой заявки на всё время её публикации.
        bool closed = Remaining == 0 && Cutoff is null && Requests.Count == 0 && SupplyRequests.Count == 0;
        if (closed && _closed is { } cached && cached.Window == Window && cached.ReleasedQuantity == ReleasedQuantity &&
            cached.CreatedTick == CreatedTick && cached.ExpiresAtTick == ExpiresAtTick) return cached;
        Int128 total = 0;
        foreach (var request in Requests.Values) total += request.Quantity;
        foreach (var request in SupplyRequests.Values) total += request.Quantity;
        var result = new CapitalOfferView(Definition.Id,Definition.ItemId,Remaining,Definition.UnitPriceMinor,
            Definition.Position,Cutoff,(long)Int128.Min(long.MaxValue,total),Window,Definition.Quantity,
            CreatedTick,ExpiresAtTick,ReleasedQuantity);
        if (closed) _closed = result;
        return result;
    }
    public Dictionary<long, SaleRequest> Requests { get; } = [];
}
internal record SaleRequest(long ActorId, long InventoryId, long Quantity, string Reservation, string CommandId);
internal sealed class ItemFlow(string id)
{
    public long FinalUse { get; set; }
    public string Id { get; } = id;
    public long Initial { get; set; }
    public long Harvested { get; set; }
    public long RecipeInput { get; set; }
    public long Produced { get; set; }
    public long Exported { get; set; }
    public long ConstructionInput { get; set; }
    public long ConstructionRecovered {get;set;}
    public long Lost {get;set;}
    public long ProvincialSupplied {get;set;}
}

public static partial class ScenarioValidation
{
    public static void Validate(ScenarioDefinition s)
    {
        ArgumentNullException.ThrowIfNull(s);
        s.Economy?.Validate();
        StartingSpecializations.ValidateRoster(s);
        if(s.NewGame is {} setup && (setup.Version!="ordinary-setup-1" || setup.AssignmentVersion is not ("legacy-default" or "startup-rotation-1") ||
            setup.Difficulty is not ("Easy" or "Medium" or "Hard") || s.Participants is null || !s.Participants.Any(p=>p.Id==setup.HumanActorId) ||
            (setup.ResearchPopulation is {} n
                ? s.Participants.Length is not (3 or 5 or 10 or 15) || n!=s.Population || n!=200 && n!=s.Participants.Length*20 ||
                    s.Economy?.Workshops is not {IndustrialPace:>0} || setup.SourceMapId!="long_tract_v3"
                : s.Participants.Length is <4 or >11) || string.IsNullOrWhiteSpace(setup.SourceMapId) || setup.BasePopulation<0 || setup.BaseMaximumPopulation<setup.BasePopulation ||
            setup.BaseTreasuryMinor<0 || setup.BaseDemandBudgetMinor<0 || !System.Text.RegularExpressions.Regex.IsMatch(setup.EconomyProfileSha256??"","\\A[0-9a-f]{64}\\z",System.Text.RegularExpressions.RegexOptions.CultureInvariant)))
            throw new ArgumentException("Invalid new-game provenance");
        if (string.IsNullOrWhiteSpace(s.Id) || s.Id.Length > 80 || s.MapWidth is < 1 or > 128 ||
            s.MapHeight is < 1 or > 128 || s.HarvestTicksPerUnit <= 0 || s.MoveTicksPerCell <= 0 ||
            s.TradeWindowTicks <= 0 || s.MaxCommandsPerActorTick is < 1 or > 64 || s.MaxTicks is < 1 or > 1000000 ||
            s.Population < 0 || s.StartingTreasuryMinor<0 || s.BlockedCells is null || s.Items is null || s.Recipes is null ||
            s.Participants is null || s.Enterprises is null || s.CapitalOffers is null || s.ResourceNodes is null ||
            s.Participants.Length is < 1 or > 64)
            throw new ArgumentException("Invalid scenario settings");
        if (s.Market is { } market && (market.AuctionRoundTicks is < 1 or > 1000 ||
            market.AuctionRounds is < 1 or > 10 || market.MinimumRaiseMinor is < 1 or > 10000 ||
            market.PickupTtlTicks is < 1 or > 1000000 || market.PickupFineBasisPoints is < 0 or > 10000))
            throw new ArgumentException("Invalid market settings");
        if (s.Delivery is { } delivery && (delivery.ContractTtlTicks is < 1 or > 1000000 ||
            delivery.OfferTtlTicks is < 1 or > 1000000 || delivery.FineBasisPoints is < 0 or > 10000))
            throw new ArgumentException("Invalid delivery settings");
        if (s.Logistics is { } logistics && (logistics.PurchasePriceMinor <= 0 || logistics.CargoCapacity <= 0 ||
            logistics.MoveTicksPerCell is < 1 or > 1000 || logistics.MinimumCrew < 1 ||
            logistics.CrewCapacity < logistics.MinimumCrew || logistics.CrewCapacity > 1000 || logistics.WageMinor < 0))
            throw new ArgumentException("Invalid logistics settings");
        if (s.Logistics is { } payroll)
        {
            try { _ = checked(payroll.CrewCapacity * payroll.WageMinor * SimulationEngine.MaximumFreightTicks(s,payroll.CargoCapacity,1)); }
            catch (OverflowException ex) { throw new ArgumentException("Logistics payroll overflow", ex); }
        }
        ValidateResourceSettings(s);
        ValidateLaborSettings(s);
        ValidateElectionSettings(s);
        ValidateSupportSettings(s);
        ValidateEquipmentCatalog(s);
        var map = new GridMap(s);
        bool ValidId(long id) => id is > 0 and < 1000;
        if (s.Items.Length == 0 || s.Items.Select(i => i.Id).Distinct().Count() != s.Items.Length ||
            s.Items.Any(i => string.IsNullOrWhiteSpace(i.Id) || i.Id.Length > 50 || i.UnitVolume <= 0 || i.BasePriceMinor <= 0))
            throw new ArgumentException("Invalid item catalog");
        ValidateLogisticsUpgrade(s);
        var items = s.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
        if (s.Recipes.Any(r=>r is null) || s.Recipes.Select(r => r.Id).Distinct().Count() != s.Recipes.Length || s.Recipes.Any(r =>
            string.IsNullOrWhiteSpace(r.Id) || r.Id.Length>50 || !items.ContainsKey(r.OutputItem) ||
            (r.Inputs.IsDefault ? string.IsNullOrEmpty(r.InputItem) || r.InputQuantity<=0 : r.InputItem!="" || r.InputQuantity!=0) ||
            r.Ingredients.Length is <1 or >8 || r.Ingredients.Any(i=>i is null || i.ItemId is null || !items.ContainsKey(i.ItemId) || i.Quantity<=0) ||
            r.Ingredients.Select(i=>i.ItemId).Distinct(StringComparer.Ordinal).Count()!=r.Ingredients.Length || r.OutputQuantity <= 0 || r.FullStaffTicks <= 0 ||
            r.RequiredStaff <= 0 || r.MinimumStaff < 1 || r.MinimumStaff > r.RequiredStaff || r.EnergyPerBatchMinor < 0))
            throw new ArgumentException("Invalid recipe catalog");
        if (s.Participants.Select(p => p.Id).Distinct().Count() != s.Participants.Length ||
            s.Participants.Any(p => !ValidId(p.Id) || p.CashMinor < 0 || p.PublicPreferenceItem is null || p.PublicPreferenceItem.Length > 50 || (p.PublicPreferenceItem.Length > 0 && !s.Items.Any(i=>i.Id==p.PublicPreferenceItem)) || p.InventoryCapacity <= 0 || !map.Walkable(p.Position)))
            throw new ArgumentException("Invalid participants");
        if (s.ResourceNodes.Any(n => !items.ContainsKey(n.ItemId) || !map.Walkable(n.Position)))
            throw new ArgumentException("Invalid resource nodes");
        try
        {
            foreach(var r in s.Recipes)
            {
                _=r.Ingredients.Aggregate(0L,(sum,i)=>checked(sum+checked(i.Quantity*items[i.ItemId].UnitVolume)));
                _=r.Ingredients.Aggregate(0L,(sum,i)=>checked(sum+checked(i.Quantity*items[i.ItemId].BasePriceMinor)));
            }
        }
        catch(OverflowException ex){throw new ArgumentException("Recipe arithmetic overflow",ex);}
        var actors = s.Participants.Select(x => x.Id).ToHashSet();
        var recipes = s.Recipes.ToDictionary(r => r.Id, StringComparer.Ordinal);
        ValidateLandAndContent(s, map, items, recipes, actors);
        if (s.Enterprises.Select(e => e.Id).Distinct().Count() != s.Enterprises.Length || s.Enterprises.Any(e =>
            !ValidId(e.Id) || !actors.Contains(e.OwnerId) || !map.Walkable(e.Position) || !recipes.ContainsKey(e.RecipeId) ||
            e.InputCapacity <= 0 || (!recipes[e.RecipeId].Inputs.IsDefault && recipes[e.RecipeId].Ingredients.Sum(i=>i.Quantity*items[i.ItemId].UnitVolume)>e.InputCapacity) || e.OutputCapacity <= 0 || e.Staff < 0 || e.Staff > e.Capacity ||
            e.Capacity < recipes[e.RecipeId].RequiredStaff || e.WageMinor < 0 || e.Level != 1 ||
            e.WorkRateMultiplier != 1 || e.BuildingTypeId != ""))
            throw new ArgumentException("Invalid enterprises");
        if (s.CapitalOffers.Select(o => o.Id).Distinct().Count() != s.CapitalOffers.Length ||
            s.CapitalOffers.Any(o => !ValidId(o.Id) || !items.ContainsKey(o.ItemId) || o.Quantity <= 0 ||
                o.UnitPriceMinor <= 0 || !map.Walkable(o.Position)))
            throw new ArgumentException("Invalid capital offers");
        ValidateCapitalDemand(s, map);
        try
        {
            long staff = s.Enterprises.Aggregate(0L, (n, e) => checked(n + e.Staff));
            staff = (s.Buildings ?? []).Aggregate(staff, (n, b) => checked(n + b.Staff));
            if (staff > s.Population) throw new ArgumentException("Employment exceeds population");
            long money = s.Participants.Aggregate(0L, (n, p) => checked(n + p.CashMinor));
            money = s.CapitalOffers.Aggregate(money, (n, o) => checked(n + checked(o.Quantity * o.UnitPriceMinor)));
            _ = money;
            foreach (var r in s.Recipes)
            {
                _ = checked(r.FullStaffTicks * r.RequiredStaff);
                _ = r.Ingredients.Aggregate(0L,(total,i)=>checked(total+checked(i.Quantity*items[i.ItemId].UnitVolume)));
                _ = checked(r.OutputQuantity * items[r.OutputItem].UnitVolume);
            }
            foreach (var e in s.Enterprises) _ = checked(e.Capacity * e.WageMinor + recipes[e.RecipeId].EnergyPerBatchMinor);
        }
        catch (OverflowException ex) { throw new ArgumentException("Scenario arithmetic overflow", ex); }
        ValidateMapLayout(s);ValidateFleetRules(s);ValidateRoadRules(s);ValidateWorkshopContent(s);ValidateDevelopmentContent(s);ValidateProductionContent(s);
    }
    internal static string Hash<T>(T value, JsonSerializerOptions? options = null)
    {
        using var hash=SHA256.Create();
        using var stream=new System.Security.Cryptography.CryptoStream(Stream.Null,hash,System.Security.Cryptography.CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream,value,options ?? SimulationJson.Options);stream.FlushFinalBlock();
        return Convert.ToHexStringLower(hash.Hash!);
    }
}

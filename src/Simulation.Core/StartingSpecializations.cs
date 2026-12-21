using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Simulation.Core;

/// <summary>
/// Стартовые направления. Слот 1 резервирует программу; I6-C8C переводит его в 0 при участии.
/// </summary>
public sealed record StartingDirection(string IndustryId, string RecipeId, string InputItem, string OutputItem)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Advanced { get; init; }
    public bool Legacy { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
}

public sealed record StartingSpecializationRules(int Version, bool Enabled = true,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] OpeningRules? Opening = null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool IndustrialOpening { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool BasicSupport { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Available { get; init; }
    public const int CurrentVersion = 1;
    public bool Applies => Version == CurrentVersion && Enabled;
    public void Validate()
    {
        Opening?.Validate();
        if (BasicSupport && !IndustrialOpening) throw new ArgumentException("Для базовой поддержки нужен промышленный профиль");
        if (Available is {} ids && (!IndustrialOpening || ids.Length==0 || ids.Distinct().Count()!=ids.Length ||
            ids.Any(i=>StartingSpecializations.ForProgram(i)==null)))
            throw new ArgumentException("Неверный список стартовых отраслей");
        if (Version != CurrentVersion) throw new ArgumentException("Starting specialization version is not supported");
    }
}

public sealed record StartingSpecializationAssignment(long ActorId, string IndustryId,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] OpeningDecision? Decision = null);

public sealed record StartingSpecializationState(long ActorId, string IndustryId, int SupportSlotsRemaining);

public static partial class StartingSpecializations
{
    // Состав и порядок прежнего набора сохранены для старых карт, бюджета заявок и XP.
    private static readonly StartingDirection[] Catalog = ReadCatalog();
    public static readonly StartingDirection[] Directions = [..Catalog.Where(d => d.Legacy)];
    private static StartingDirection[] ReadCatalog()
    {
        using var stream=typeof(StartingSpecializations).Assembly.GetManifestResourceStream("Delsk.opening-industries.json")!;
        var rows=System.Text.Json.JsonSerializer.Deserialize<StartingDirection[]>(stream,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        if (rows.Select(r=>r.IndustryId).Distinct().Count()!=rows.Length || rows.Any(r=>r.Name.Length==0))
            throw new InvalidOperationException("Неверный каталог отраслей");
        return rows;
    }
    public static StartingDirection? ForProgram(string? industry) => Catalog.FirstOrDefault(d=>d.IndustryId==industry);
    public static IEnumerable<StartingDirection> Eligible(ScenarioDefinition scenario)
    {
        var rules=scenario.Economy?.StartingSpecializations;
        return rules?.IndustrialOpening==true ?
            Catalog.Where(d=>(!rules.BasicSupport || !d.Advanced) && (rules.Available==null || rules.Available.Contains(d.IndustryId))) : Directions;
    }

    // Снятая стартовая отметка не запрещает последующее производство или торговлю.
    public static bool StarterProduct(string item,bool industrial) =>
        (industrial ? Catalog : Directions).Any(d=>d.OutputItem==item);

    public static bool IsDirection(string? industry) =>
        industry is not null && Directions.Any(d => d.IndustryId == industry);

    public static StartingDirection? Direction(string? industry) =>
        Directions.FirstOrDefault(d => d.IndustryId == industry);

    public static bool ChainReady(ScenarioDefinition scenario, string industry)
    {
        var direction = Eligible(scenario).FirstOrDefault(d=>d.IndustryId==industry);
        var type = scenario.BuildingTypes?.FirstOrDefault(t => t.Id == industry && t.Kind == BuildingKind.Production);
        var level = type?.Levels.FirstOrDefault(l => l.Level == 1);
        if (direction is null || level is null || !level.UnlockedRecipes.Contains(direction.RecipeId, StringComparer.Ordinal)) return false;
        var recipe = scenario.Recipes.FirstOrDefault(r => r.Id == direction.RecipeId);
        if (recipe is null || recipe.OutputItem!=direction.OutputItem || !recipe.Ingredients.Any(i=>i.ItemId==direction.InputItem)) return false;
        if (scenario.Economy?.StartingSpecializations?.IndustrialOpening!=true) return true;
        var rules=scenario.Economy;
        return rules.Development?.Industries.Any(i=>i.Id==industry &&
                i.Products.Any(p=>p.RecipeId==recipe.Id && p.TechnologyLevel==1 && p.ItemId==recipe.OutputItem))==true &&
            rules.ProductionContent?.Versions.Any(v=>v.RecipeId==recipe.Id && v.Version==1)==true &&
            level.StaffCapacity>=recipe.MinimumStaff && scenario.Population>=recipe.MinimumStaff &&
            level.InputCapacity>=recipe.Ingredients.Sum(i=>checked(i.Quantity*scenario.Items.Single(t=>t.Id==i.ItemId).UnitVolume)) &&
            level.OutputCapacity>=checked(recipe.OutputQuantity*scenario.Items.Single(i=>i.Id==recipe.OutputItem).UnitVolume) &&
            recipe.Ingredients.All(i=>scenario.ResourceNodes.Any(n=>n.ItemId==i.ItemId) ||
                rules.ProductionContent.Imports.Any(x=>x.ItemId==i.ItemId && x.Package>=i.Quantity && x.UnitPriceMinor>0));
    }

    public static void ValidateRoster(ScenarioDefinition scenario)
    {
        var rules = scenario.Economy?.StartingSpecializations;
        rules?.Validate();
        var roster = scenario.StartingSpecializationRoster;
        bool on = rules is { Applies: true };
        if (!on)
        {
            if (roster is { Length: > 0 }) throw new ArgumentException("Specializations are disabled");
            return;
        }
        if (roster is null) return;
        if (roster.Length == 0 || roster.Length > scenario.Participants.Length) throw new ArgumentException("Invalid starting specialization roster");
        var seen = new HashSet<long>();
        foreach (var row in roster)
        {
            if (row is null || !seen.Add(row.ActorId) || !scenario.Participants.Any(p => p.Id == row.ActorId) || !ChainReady(scenario, row.IndustryId))
                throw new ArgumentException("Invalid starting specialization");
        }
    }

    /// <summary>
    /// Выбор NPC зависит только от seed, карты, участника и числа клеток сырья.
    /// Порядок коллекции и чужие назначения на результат не влияют.
    /// </summary>
    public static string? ChooseNpc(ScenarioDefinition scenario, long actorId)
    {
        StartingDirection? best = null;
        ulong bestRank = ulong.MaxValue;
        foreach (var direction in Eligible(scenario).OrderBy(d => d.IndustryId, StringComparer.Ordinal))
        {
            int nodes = scenario.ResourceNodes.Count(n => n.ItemId == direction.InputItem);
            if (nodes <= 0 || !ChainReady(scenario, direction.IndustryId)) continue;
            ulong rank = Rank(scenario.Seed, scenario.Id, actorId, direction.IndustryId) / (ulong)nodes;
            if (best is null || rank < bestRank || (rank == bestRank && string.CompareOrdinal(direction.IndustryId, best.IndustryId) < 0))
            {
                best = direction;
                bestRank = rank;
            }
        }
        return best?.IndustryId;
    }

    private static ulong Rank(ulong seed, string mapId, long actorId, string industry)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"starting-specialization-1:{seed}:{mapId}:{actorId}:{industry}")));
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(hash);
    }
}

public sealed partial class SimulationEngine
{
    private readonly Dictionary<long, StartingSpecializationState> _specializations = new();

    public StartingSpecializationState[] SpecializationChoices() =>
        _specializations.Values.OrderBy(s => s.ActorId).ToArray();

    private string? OwnStartingIndustry(long actor) =>
        _specializations.TryGetValue(actor, out var row) ? row.IndustryId : null;

    private StartingSpecializationState[]? CaptureStartingSpecializations() =>
        _specializations.Count == 0 ? null : SpecializationChoices();

    private void ApplyStartingRoster()
    {
        if (_config.StartingSpecializationRoster is not { } roster) return;
        foreach (var row in roster.OrderBy(r => r.ActorId))
        {
            if (!_actors.ContainsKey(row.ActorId) || !StartingSpecializations.ChainReady(_config, row.IndustryId) || !_specializations.TryAdd(row.ActorId, new(row.ActorId, row.IndustryId, 1)))
                throw new ArgumentException("Invalid starting specialization");
        }
    }

    private void RestoreStartingSpecializations(StartingSpecializationState[]? saved)
    {
        _specializations.Clear();
        if (saved is null) return;
        if (EconomyRules.StartingSpecializations is not { Applies: true }) throw new CheckpointException("UnexpectedSpecializations");
        var seen = new HashSet<long>();
        foreach (var row in saved)
        {
            if (row is null) throw new CheckpointException("InvalidSpecialization");
            bool program = _provincial.ContainsKey(row.ActorId);
            bool provincial = EconomyRules.ProvincialSupport is { Applies: true };
            if (!seen.Add(row.ActorId) || !_actors.ContainsKey(row.ActorId) || !StartingSpecializations.ChainReady(_config, row.IndustryId) ||
                (provincial ? row.SupportSlotsRemaining is not (0 or 1) || program != (row.SupportSlotsRemaining == 0) : row.SupportSlotsRemaining != 1 || program) ||
                program && _provincial[row.ActorId].IndustryId != row.IndustryId)
                throw new CheckpointException("InvalidSpecialization");
            _specializations.Add(row.ActorId, row!);
        }
        if (_provincial.Keys.Any(actor => !_specializations.ContainsKey(actor))) throw new CheckpointException("InvalidProvincialSupport");
    }

    private void ChooseStartingSpecialization(ActorState actor, CommandEnvelope c)
    {
        if (EconomyRules.StartingSpecializations is not { Applies: true }) throw new RuleViolation("SpecializationDisabled");
        if (!StartingSpecializations.ChainReady(_config, c.Action.BuildingTypeId)) throw new RuleViolation("UnknownSpecialization");
        if (_specializations.ContainsKey(actor.Id)) throw new RuleViolation("SpecializationAlreadyChosen");
        _specializations.Add(actor.Id, new(actor.Id, c.Action.BuildingTypeId, 1));
        Emit("StartingSpecializationChosen", actor.Id, item: c.Action.BuildingTypeId, reason: "SupportSlotReserved");
    }
}

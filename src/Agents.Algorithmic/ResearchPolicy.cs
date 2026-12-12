using System.Text.Json;
using System.Text.Json.Nodes;
using Simulation.Core;

namespace Agents.Algorithmic;

public sealed record ResearchActor(long ActorId, string Template, JsonElement Settings, string? Industry = null)
{
    public ControllerSettings Resolve(ControllerSettings basis)
    {
        if (basis.ActorId != ActorId || Settings.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Invalid research actor");
        var preset = Template switch
        {
            "Easy" => NpcDifficulty.Easy,
            "Medium" or "Medium+LLM" or "Strategic E3" or "reference-v1" or "custom" => NpcDifficulty.Medium,
            "Hard" => NpcDifficulty.Hard,
            _ => throw new ArgumentException("Unknown research template")
        };
        var settings = basis with
        {
            Difficulty = preset,
            ProductionPolicy = Template is "Strategic E3" or "reference-v1" ? AlgorithmicController.StrategicMediumPolicy : null,
            Reference = Template == "reference-v1" ? new() : null
        };
        var node = JsonSerializer.SerializeToNode(settings, SimulationJson.Options)!.AsObject();
        var seen = new HashSet<string>();
        foreach (var field in Settings.EnumerateObject())
        {
            if (!seen.Add(field.Name) || field.Value.ValueKind == JsonValueKind.Null ||
                field.Name is "actorId" or "humanActorId" or "harvestCoefficient" or "productionCoefficient" or "coherentEconomy" ||
                field.Name == "planning" && preset != NpcDifficulty.Hard ||
                field.Name == "reference" && Template != "reference-v1" ||
                field.Name is "difficulty" or "productionPolicy" && Template != "custom")
                throw new ArgumentException($"NPC {ActorId}: {field.Name}");
            node[field.Name] = JsonNode.Parse(field.Value.GetRawText());
        }
        var result = node.Deserialize<ControllerSettings>(SimulationJson.Options)!;
        if (result.Difficulty == NpcDifficulty.Legacy) throw new ArgumentException("Legacy is not a research template");
        return result;
    }
}

public sealed record ReferenceStrategy(string Target = "economic", long InitialCapitalMinor = 0,
    long InvestmentCapitalMinor = 0, int StableBatches = 1, int MaximumLevel = 5, bool FurtherBusiness = true);

public sealed partial class AlgorithmicController
{
    private int ResearchWeight(string goal) => goal switch
    {
        "BuyExtraction" or "BuyStrategicEquipment" => _state.Settings.EquipmentWeight ?? 100,
        "BuyLogistics" or "BuyStrategicTransport" => _state.Settings.TransportWeight ?? 100,
        "ExpandEnterprise" or "DevelopEnterprise" or "ModernizeWorkshop" => _state.Settings.UpgradeWeight ?? 100,
        "BuildProduction" or "BuildShop" => _state.Settings.ConstructionWeight ?? 100,
        "EarnConstructionReserve" or "SaveForInvestment" or "HarvestForSale" => _state.Settings.SavingWeight ?? 100,
        _ => 100
    };

    private Candidate ResearchScore(Candidate c, ControllerObservation o)
    {
        int weight = ResearchWeight(c.Goal);
        if (_state.Settings.Reference is { } strategy && c.Goal == "BuildProduction" &&
            (o.Enterprises.IsEmpty ? o.Account.AvailableMinor < strategy.InitialCapitalMinor : !strategy.FurtherBusiness))
            weight = 0;
        return weight == 100 ? c : c with { Score = (long)Int128.Clamp((Int128)c.Score * weight / 100, 0, long.MaxValue) };
    }
}

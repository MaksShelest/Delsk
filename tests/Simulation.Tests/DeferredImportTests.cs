using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class DeferredImportTests
{
    // N10. The common planner takes over while the supplier owes a shipment.
    // Keep an importable current input as a positive control for the same decision.
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public void DefersOnlyConstructionImportsWhileAnOrderIsOutstanding(
        bool cityPlanning, bool outstanding, bool expectsGravel)
    {
        var session = new GameSession(new(ProductionD3Tests.Prepared()));
        ProductionD3Tests.Unlock(session);
        var observed = session.Engine.ObserveController(new(1));
        var terminal = observed.ProductionContent!;
        var obligation = new DeliveryContractView(8760, 0, 8563, null, new(1), null, terminal.Terminal,
            "plank", 14, 190, new(1), new(2), new(3), 133, "", observed.Tick - 1, observed.Tick + 2400);
        var view = observed with
        {
            Economics = observed.Economics! with { EnterpriseSupply = new(3000, 50, 3, CityPlanning: cityPlanning) },
            OwnDeliveryContracts = outstanding ? [obligation] : [],
            BuildingTypes = [.. observed.BuildingTypes.Select(b => b.Id != "woodworking" ? b : b with
            {
                Levels = [.. b.Levels.Select(l => l.Level == 2 ? l with { Materials = [new("gravel", 24)] } : l)]
            })],
            ProductionContent = terminal with
            {
                Imports = [new("wood", 48, 360), new("gravel", 48, 360)],
                Rules = terminal.Rules with { Imports = [new("wood", 48, 360, 95), new("gravel", 48, 360, 145)] }
            }
        };
        var candidates = new List<AlgorithmicController.ResearchDecision>();
        var policy = new AlgorithmicController(new(1, "wood", Difficulty: NpcDifficulty.Medium), 42, [1, 2])
            { ResearchObserver = candidates.Add };
        policy.Decide(view, []);
        var imports = candidates.Where(c => c.Goal == "BuyImport" && c.Stage is "Preferred" or "Outranked")
            .Select(c => c.Reason).ToArray();
        Assert.Contains("FiniteSupply:wood", imports);
        Assert.Equal(expectsGravel, imports.Contains("FiniteSupply:gravel"));
    }
}

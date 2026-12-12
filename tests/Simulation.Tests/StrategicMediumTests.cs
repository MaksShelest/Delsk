using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class StrategicMediumTests
{
    private static AlgorithmicController Controller(ScenarioDefinition scenario) => new(
        new(1, "wood", DecisionIntervalTicks: 1, PoliticsEnabled: false, TradeEnabled: false, LogisticsEnabled: false,
            Difficulty: NpcDifficulty.Medium, CoherentEconomy: true, ProductionPolicy: AlgorithmicController.StrategicMediumPolicy,
            FutureContractsEnabled: false), scenario.Seed, scenario.Participants.Select(p => p.Id));

    [Fact]
    public void StartsPaidExpansionFromOwnedEnterpriseAndRestoresItsInvestment()
    {
        // Отдельная фикстура механизма с прибыльным заказом и XP из реального выпуска.
        var scenario = ExpansionD2Tests.Definition() with
        {
            CapitalOffers = [new(220, "plank", 5000, 10000, new(15, 3))]
        };
        var session = ExpansionD2Tests.Initial(definition: scenario);
        ExpansionD2Tests.Unlock(session);
        var building = ExpansionD2Tests.Factory(session);
        ExpansionD2Tests.Materials(session, [new("wood", 1)], building.InputId);
        var controller = Controller(scenario);
        var submitted = Tick(session, controller, null);
        Assert.Equal(5, controller.Capture().Version);
        Assert.Contains("DevelopEnterprise", controller.Capture().StateJson);
        Assert.Contains("investment", controller.Capture().StateJson);
        var restored = CheckpointStore.Decode(CheckpointStore.Encode(session));
        var restoredController = AlgorithmicController.Restore(controller.Capture());
        var restoredSubmitted = submitted;
        var decisions = new List<string>();

        int remaining = 900;
        while (ExpansionD2Tests.Factory(session).Level == 1 && remaining-- > 0)
        {
            submitted = Tick(session, controller, submitted, decisions);
            restoredSubmitted = Tick(restored, restoredController, restoredSubmitted);
        }
        Assert.True(remaining > 0, string.Join(" / ", decisions.TakeLast(12)));
        Assert.Equal(2, ExpansionD2Tests.Factory(session).Level);
        Assert.Single(session.Engine.Ledger(), l => l.Reason == "BuildingUpgrade");
        Assert.Contains(session.Engine.EventsSince(0), e => e.Type == "PlotPurchased");
        Assert.Equal(session.Engine.ComputeStateHash(), restored.Engine.ComputeStateHash());
        Assert.Equal(controller.Capture().StateJson, restoredController.Capture().StateJson);
        Assert.Equal(session.Engine.ComputeStateHash(), GameSession.Replay(scenario, session.CommandTape, session.Engine.Tick).Engine.ComputeStateHash());
        Assert.Empty(session.Engine.ResearchModifications);
    }

    private static string? Tick(GameSession session, AlgorithmicController controller, string? pending, List<string>? trace = null)
    {
        var result = pending is null ? null : session.Engine.Result(pending);
        var decision = controller.Decide(session.Engine.ObserveController(controller.Actor), result is null ? [] : [result]);
        trace?.Add(decision.Goal + ":" + decision.Reason + ":" + result?.ReasonCode);
        if (!decision.Actions.IsEmpty)
        {
            pending = session.Send(controller.Actor, decision.Actions.Single());
            controller.CommandSubmitted(pending);
        }
        else if (result is not null) pending = null;
        session.Step();
        return pending;
    }

    [Fact]
    public void RefusesAnUnprofitableTierAtTheSamePhysicalAndFinancialReadiness()
    {
        var scenario = ExpansionD2Tests.Definition();
        var session = ExpansionD2Tests.Initial(definition: scenario);
        ExpansionD2Tests.Unlock(session);
        ExpansionD2Tests.ReadyExpansion(session);
        var controller = Controller(scenario);
        var observation = session.Engine.ObserveController(new(1));
        string initial = controller.Capture().StateJson;
        controller.AdvisoryOptions(observation);
        Assert.Equal(initial, controller.Capture().StateJson);
        var decision = controller.Decide(observation, []);
        Assert.DoesNotContain(decision.Actions, a => a.Kind == ActionKind.UpgradeBuilding);
        Assert.DoesNotContain(decision.Actions, a => a.Kind == ActionKind.PrepareEnterpriseExpansion);
    }
}

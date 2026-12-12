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
        var fixture = ExpansionD2Tests.Definition();
        var rules = fixture.Economy!.Development!;
        var scenario = fixture with
        {
            CapitalOffers = [new(220, "plank", 5000, 10000, new(15, 3))],
            Economy = fixture.Economy with
            {
                Development = rules with
                {
                    StarterExpansionXp = 200,
                    Industries = [..rules.Industries.Select(i => i.Id == "woodworking"
                        ? i with { Products = [..i.Products.Select(p => p with { XpPerUnit = 200 })] }
                        : i)]
                }
            }
        };
        var session = ExpansionD2Tests.Initial(definition: scenario);
        ExpansionD2Tests.Unlock(session);
        var experience = session.Engine.DevelopmentOf(new(1))!.Experience.Single(x => x.Industry == "woodworking");
        Assert.Equal(200, experience.Total);
        Assert.Equal(1, experience.TechnologyLevel);
        var building = ExpansionD2Tests.Factory(session);
        ExpansionD2Tests.Materials(session, [new("wood", 1)], building.InputId);
        var controller = Controller(scenario);
        string beforePreview = controller.Capture().StateJson;
        Assert.Contains(controller.AdvisoryOptions(session.Engine.ObserveController(controller.Actor)),
            option => option.Goal == "DevelopEnterprise");
        Assert.Equal(beforePreview, controller.Capture().StateJson);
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
    public void DeployedMachineExtractsUsefulStockWhenItCanReplaceManualWork()
    {
        // Отдельная фикстура эксплуатации. Рынок теста изолирует высокую стоимость времени владельца.
        var basis = MobileEquipmentI4Tests.Prepared();
        var scenario = basis with
        {
            HarvestTicksPerUnit = 30,
            CapitalDemand = basis.CapitalDemand! with { OrderTtlTicks = 10000, PriceScaleBasisPoints = 30000 }
        };
        var session = new GameSession(new(scenario));
        var vehicle = MobileEquipmentI4Tests.Buy(session);
        FleetE1Tests.Board(session, vehicle);
        var site = scenario.ResourceNodes.Single(n => n.ItemId == "wood" && n.Rules!.InitialOwner == 1);
        FleetE1Tests.Move(session, site.Position);
        FleetE1Tests.Step(session, new(ActionKind.PlaceEquipment, Equipment: new(vehicle.Id), ItemId: "wood"));
        var controller = Controller(scenario);
        NpcEconomyG1Tests.Drive(session, controller, () => session.Engine.EventsSince(0).Any(e =>
            e.EntityId == vehicle.Id && e.Type is "EquipmentCycleCompleted" or "PersonalEquipmentHarvestCompleted"), 60);
        Assert.True(FleetE1Tests.Stock(session, vehicle.CargoInventory, "wood") > 0);
        Assert.Contains(session.CommandTape, row => row.Command.Action is
            { Kind: ActionKind.SetEquipmentMode, Equipment.Value: var id } && id == vehicle.Id);
        Assert.Single(session.Engine.Ledger(), row => row.Reason == "VehiclePurchase");
        Assert.Empty(session.Engine.ResearchModifications);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(100, 2)]
    public void ReferenceUsesOrdinaryPaidCommandAndRespectsUtility(int weight, int expected)
    {
        var scenario = ExpansionD2Tests.Definition();
        var session = ExpansionD2Tests.Initial(definition: scenario);
        ExpansionD2Tests.Unlock(session);
        ExpansionD2Tests.ReadyExpansion(session);
        var actor = new ResearchActor(1, "reference-v1", System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            upgradeWeight = weight, reference = new { target = "DevelopEnterprise" }
        }));
        var settings = actor.Resolve(new(1, "wood", CoherentEconomy: true));
        var controller = AlgorithmicController.Restore(new AlgorithmicController(settings, scenario.Seed, []).Capture());
        string? pending = null;
        for (int tick = 0; tick < 200 && ExpansionD2Tests.Factory(session).Level == 1; tick++)
            pending = Tick(session, controller, pending);
        Assert.Equal(expected, ExpansionD2Tests.Factory(session).Level);
        Assert.Equal(expected - 1, session.Engine.Ledger().Count(l => l.Reason == "BuildingUpgrade"));
        Assert.Empty(session.Engine.ResearchModifications);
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

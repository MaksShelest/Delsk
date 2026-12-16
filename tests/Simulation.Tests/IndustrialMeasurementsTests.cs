using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class IndustrialMeasurementsTests
{
    private static ScenarioDefinition Fixture(string name)
    {
        using var stream = typeof(IndustrialMeasurementsTests).Assembly.GetManifestResourceStream($"Fixture.{name}.json")!;
        return JsonSerializer.Deserialize<ScenarioDefinition>(stream, SimulationJson.Options)!;
    }

    private static IndustrialHistory Observe(GameSession session, IndustrialHistory? saved = null)
    {
        var meter = new IndustrialMeasurements(session.Engine, session.Engine.Inspect(), saved);
        session.StateSampled += state => meter.Sample(state);
        return meter.History;
    }

    [Fact]
    public void LaborCountsPaymentBeforeReassignmentAndLedgerCountsSettledRevenueOnce()
    {
        var definition = Fixture("logistics-cycle");
        var session = Fixtures.Session(definition);
        var history = Observe(session);
        ScriptedScenarios.LogisticsCycle(session, definition);
        var window = Assert.Single(history.Windows);
        var seller = window.Actors[1];
        Assert.Equal(10, seller.Batches);
        Assert.Equal(10, seller.OutputUnits);
        Assert.Equal(10, seller.AdvancedTicks);
        Assert.Equal(1000, seller.WorkPoints);
        Assert.Equal(500, seller.ProductionPayrollMinor);
        Assert.Equal(20, seller.ProductionWorkingTicks);
        Assert.Equal(36, seller.WorkingTicks);
        Assert.Equal(900, seller.PayrollMinor);
        Assert.Equal(400, seller.LogisticsMinor);
        Assert.Equal(1000, seller.EnergyMinor);
        Assert.Equal(20000, seller.InvestmentMinor);
        Assert.Equal(30000, seller.InternalSalesMinor);
        Assert.Equal(30000, seller.ProductSalesMinor);
        Assert.Equal(10, seller.ProductSalesUnits);
        var counts = seller.Lines[1];
        Assert.Equal(10, counts.ContractAdvancedTicks);
        Assert.InRange(counts.ContractTicks, counts.ContractAdvancedTicks, seller.LineTicks);
        Assert.Equal(0, counts.OpenOrderTicks);
        Assert.Equal(0, seller.ExternalSalesMinor);
        Assert.Equal(108100, seller.CashMinor);
        Assert.Equal(40, seller.OwnerHarvestTicks);
        Assert.Equal(1, seller.Trips);
        Assert.Equal(seller.StaffTicks, seller.RetainedTicks + seller.WorkingTicks);
        Assert.Equal(window.PopulationTicks, window.UnemployedTicks + seller.StaffTicks);
        Assert.True(window.OpenVacancyTicks >= window.FundedVacancyTicks);
        foreach (var p in definition.Participants)
        {
            var row = window.Actors[p.Id];
            Assert.Equal(p.CashMinor + row.IncomeMinor - row.SpendingMinor, row.CashMinor);
            Assert.Equal(row.LineTicks - row.AdvancedTicks, row.IdleReasons.Values.Sum());
            Assert.Equal(row.LineTicks - row.AdvancedTicks, row.IdleCauses.Values.Sum());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EscrowFundingRefundAndFinesAreNotSales(bool capital)
    {
        var definition = Fixture("delivery-lifecycle") with
        {
            CapitalOffers = capital ? [new(1, "wood", 10, 500, new(5, 1))] : []
        };
        var session = Fixtures.Session(definition);
        var history = Observe(session);
        ScriptedScenarios.DeliveryLifecycle(session, definition, capital);
        var actor = Assert.Single(history.Windows).Actors[1];
        Assert.Equal(capital ? 3000 : 0, actor.ExternalSalesMinor);
        Assert.Equal(capital ? 0 : 3000, actor.InternalSalesMinor);
        Assert.Equal(12900, actor.CashMinor);
        Assert.Equal(6, actor.ManualUnits);
        Assert.True(actor.OwnerLoadedTicks > 0);
    }

    [Fact]
    public void PartialWorkshopUsesCappedWorkPointsAndCountsEveryIdleLine()
    {
        var session = WorkshopD1Tests.Equipped(WorkshopD1Tests.Definition(ticks: 2));
        WorkshopD1Tests.Supply(session, wood: 2, grain: 2);
        var history = Observe(session);
        WorkshopD1Tests.StartBoth(session);
        session.AdvanceTo(session.Engine.Tick + 10);
        var row = Assert.Single(history.Windows).Actors[1];
        Assert.Equal(2, row.Batches);
        Assert.Equal(3, row.OutputUnits);
        Assert.Equal(400, row.WorkPoints);
        Assert.Equal(9, row.AdvancedTicks); // 4 × 65% и 5 × 45%, два неполных заключительных такта
        Assert.Equal(26, row.LineTicks);
        Assert.Equal(130, row.FullStaffTicks);
        Assert.Equal(65, row.StaffTicks);
        Assert.Equal(22, row.ProductionWorkingTicks);
        Assert.Equal(2, row.Lines.Count);
        Assert.Equal(row.AdvancedTicks, row.Lines.Values.Sum(v => v.AdvancedTicks));
        Assert.Equal(13, row.StarvedTicks);
        Assert.Equal(row.StarvedTicks, row.IdleCauses["InputUnavailable"]);
        Assert.Equal(row.LineTicks, row.AdvancedTicks + row.IdleReasons.Values.Sum());
    }

    [Fact]
    public void NoStaffAndNoInputsDoNotDuplicateAnIdleEpisodeAcrossWindows()
    {
        var scenario = Fixtures.Cycle(staff: 0) with { MaxTicks = 1200 };
        var session = Fixtures.Session(scenario);
        var history = Observe(session);
        Fixtures.Command(session, new(ActionKind.SetProductionEnabled, Enterprise: new(1), Enabled: true));
        session.AdvanceTo(1007);
        Assert.Equal(2, history.Windows.Count);
        Assert.Equal((0, 1000), (history.Windows[0].StartTick, history.Windows[0].EndTick));
        Assert.Equal((1000, 1007), (history.Windows[1].StartTick, history.Windows[1].EndTick));
        foreach (var w in history.Windows)
        {
            var row = w.Actors[1];
            Assert.Equal(w.EndTick - w.StartTick, row.LineTicks);
            Assert.Equal(row.LineTicks, row.IdleReasons["NoStaff"]);
            Assert.Equal(row.LineTicks, row.IdleCauses["InputUnavailable"]);
            Assert.Equal(row.LineTicks, row.StarvedTicks);
            Assert.Equal(0, row.PayrollMinor);
        }
        var stop = history.Stops[1];
        Assert.Equal(1, stop.LongEpisodes);
        Assert.Equal(1007, stop.LongestTicks);
        Assert.Equal(1, stop.LongestStart);
        Assert.Equal(1007, stop.LongEpisodeTicks);
        Assert.Equal(1007, stop.LongestCauses["InputUnavailable"]);
    }

    [Fact]
    public void OwnerOperatedMachineCountsOneHarvestAndOccupiesBothMachineAndOwner()
    {
        var session = Fixtures.Session(Fixture("equipment-cycle"));
        var history = Observe(session);
        Fixtures.Command(session, new(ActionKind.BuyEquipment, Target: new(0, 0), EquipmentTypeId: "wood-extractor", EquipmentLevel: 1));
        var machine = Assert.Single(session.Engine.Inspect().Equipment);
        Fixtures.Command(session, new(ActionKind.Harvest, Equipment: machine.Id, ItemId: "wood", Quantity: 4));
        Fixtures.UntilIdle(session);
        var row = Assert.Single(history.Windows).Actors[1];
        Assert.Equal(4, row.OwnerHarvestTicks);
        Assert.Equal(4, row.EquipmentWorkTicks);
        Assert.Equal(4, row.MachineUnits);
        Assert.Equal(0, row.ManualUnits);
        Assert.Equal(0, row.PayrollMinor);
    }

    [Fact]
    public void RecoveryDuringLoadedTripPreservesAllCountersAndWorld()
    {
        var definition = Fixture("physical-automation");
        var recording = Fixtures.Session(definition);
        ScriptedScenarios.PhysicalAutomation(recording, definition);
        var run = Fixtures.Session(definition);
        run.ConfigurePlayback(recording.CommandTape, recording.Engine.Tick, "physical-proof");
        var history = Observe(run);
        while (run.Engine.Tick < recording.Engine.Tick &&
            !run.Engine.Inspect().Logistics.Any(l => l.Trip?.Freight?.Cargo > 0)) run.Step();
        Assert.True(run.Engine.Tick < recording.Engine.Tick);
        var resumed = CheckpointStore.Decode(CheckpointStore.Encode(run));
        var serialized = JsonSerializer.Serialize(history, SimulationJson.Options);
        var copy = Observe(resumed, JsonSerializer.Deserialize<IndustrialHistory>(serialized, SimulationJson.Options));
        run.AdvanceTo(recording.Engine.Tick);
        resumed.AdvanceTo(recording.Engine.Tick);
        Assert.Equal(recording.Engine.ComputeStateHash(), resumed.Engine.ComputeStateHash());
        Assert.Equal(JsonSerializer.Serialize(history, SimulationJson.Options), JsonSerializer.Serialize(copy, SimulationJson.Options));
        var actor = Assert.Single(copy.Windows).Actors[1];
        Assert.Equal(8, actor.MachineUnits);
        Assert.Equal(0, actor.ManualUnits);
        Assert.True(actor.Trips >= 2);
        Assert.InRange(actor.EquipmentWorkTicks, 1, actor.EquipmentTicks);
        Assert.Equal(resumed.Engine.Inspect().Accounts.Single(a => a.Kind == "WagesSink").BalanceMinor, actor.PayrollMinor);
    }
}

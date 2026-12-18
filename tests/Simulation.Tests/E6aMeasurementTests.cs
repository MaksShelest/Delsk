using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.WorkshopD1Tests;

namespace Simulation.Tests;

// Контроль единиц и границ наблюдения. Используем только имеющиеся малые фикстуры.
public sealed class E6aMeasurementTests(ITestOutputHelper output)
{
    private static IndustrialHistory Observe(GameSession session)
    {
        var meter = new IndustrialMeasurements(session.Engine, session.Engine.Inspect());
        session.StateSampled += state => meter.Sample(state);
        return meter.History;
    }

    [Fact]
    public void DistinctLineAgesPartialWorkAndRecipeSwitchReconcileWithCore()
    {
        var s = Fixtures.Session(Definition(ticks: 2));
        var h = Observe(s);
        var e = Enterprise(s);
        StorageC1Tests.Harvest(s, "plank", 6);
        StorageC1Tests.Put(s, e.InputId, "plank", 6);
        StorageC1Tests.Harvest(s, "steel", 1);
        StorageC1Tests.Put(s, e.InputId, "steel", 1);
        Step(s, new(ActionKind.OutfitWorkshop, Enterprise: e.Id));
        long ready = Enterprise(s).Installations.Single().EndTick;
        s.AdvanceTo(ready);
        Supply(s, wood: 2, grain: 2);
        // Первая линия работает с тремя из пяти, вторая после смены рецепта с двумя.
        StartBoth(s);
        s.Step();
        long open = s.Engine.Tick;
        var window = Assert.Single(h.Windows);
        var actor = window.Actors[1];
        Assert.Equal(0, actor.OutputUnits);
        Assert.Equal(2 * (65 + 45), actor.WorkPoints);
        Assert.Equal(4, actor.AdvancedTicks);
        Assert.Equal(2, window.Production[e.Id.Value].OpenLabor.Count);
        s.AdvanceTo(open + 3);
        // Потолок за партию 200, остаточный квант меньше скорости цеха.
        Assert.Equal(400, actor.WorkPoints);
        Assert.Equal(9, actor.AdvancedTicks);
        Assert.Equal(10, actor.Lines.Values.Sum(x => x.EnabledTicks));
        Assert.Equal(s.Engine.Tick, actor.Lines[e.Id.Value].LineTicks);
        Assert.Equal(s.Engine.Tick - ready + 1, actor.Lines[Second(s)].LineTicks);
        Assert.Equal(actor.LineTicks, actor.Lines.Values.Sum(x => x.LineTicks));
        Assert.Equal(actor.LineTicks, actor.AdvancedTicks + actor.IdleReasons.Values.Sum());
        Assert.Equal(3, actor.OutputUnits);
        Assert.Equal(2, actor.Batches);
        var plant = window.Production[e.Id.Value];
        Assert.Equal((plant.LineTicks, plant.Advanced, plant.WorkPoints, plant.Output),
            (actor.LineTicks, actor.AdvancedTicks, actor.WorkPoints, actor.OutputUnits));
        Assert.Equal(plant.PeopleTicks, actor.ProductionWorkingTicks);
        Assert.Equal(22, plant.PeopleTicks);
        Assert.Empty(plant.OpenLabor);
        Assert.Equal(s.Engine.Ledger().Where(l => l.Reason == "Wages").Sum(l => l.AmountMinor), actor.PayrollMinor);
        Assert.Equal(s.Engine.Inspect().Flows.Sum(f => f.Produced), actor.OutputUnits);
        output.WriteLine($"ticks={s.Engine.Tick} ready={ready} lineTicks={actor.LineTicks} hash={s.Engine.ComputeStateHash()}");
    }

    [Theory]
    [InlineData(0, 0, 100000, "NoStaff", 1)]
    [InlineData(0, 2, 100000, "NoStaff", 0)]
    [InlineData(2, 0, 100000, "NoInputs", 1)]
    [InlineData(2, 2, 0, "NoMoney", 0)]
    [InlineData(2, 2, 100000, "Working", 0)]
    public void IdleFlagsWithoutOrdersAreNotAdditive(int staff, int input, long cash, string reason, int shortage)
    {
        var s = Fixtures.Session(Fixtures.Cycle(cash, staff) with { CapitalOffers = [] });
        if (input > 0) Fixtures.Supply(s, input);
        var h = Observe(s);
        Fixtures.Command(s, new(ActionKind.SetProductionEnabled, Enterprise: new(1), Enabled: true));
        var row = Assert.Single(h.Windows).Actors[1];
        Assert.Equal(1, row.LineTicks);
        Assert.Equal(0, row.Lines[1].OpenOrderTicks);
        Assert.Equal(reason, Assert.Single(s.Engine.Inspect().Enterprises).ReasonCode);
        Assert.Equal(shortage, row.StarvedTicks);
        Assert.Equal(reason == "Working" ? 1 : 0, row.AdvancedTicks);
        Assert.Equal(1, row.AdvancedTicks + row.IdleReasons.Values.Sum());
        Assert.Equal(1, row.AdvancedTicks + row.IdleCauses.Values.Sum());
        output.WriteLine($"ticks={s.Engine.Tick} hash={s.Engine.ComputeStateHash()}");
    }
}

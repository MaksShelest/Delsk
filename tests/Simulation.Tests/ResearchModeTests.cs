using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class ResearchModeTests
{
    [Fact]
    public void PausedCheckpointAndEveryBoundaryHaveTheSameWorldAndControllerState()
    {
        var profile = RealEconomyV112.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var city = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3), profile,
            new(3, Seed: 42, StartingIndustry: "food"), vnextBalance: MapDesignTests.Balance()).Scenario;
        var reference = new GameSession(new(city));
        var fast = new GameSession(new(city), researchMode: ResearchMode.Fast);
        foreach (var run in new[] { reference, fast })
        {
            var settings = AlgorithmicController.WithEconomy(new(1, "grain", CashReserveMinor: 6000,
                BaseWageMinor: 5, Difficulty: NpcDifficulty.Medium, CoherentEconomy: true), profile.Npc);
            run.AttachControllers([new EntrepreneurController(settings)]);
        }
        Assert.Equal(ResearchMode.Scientific, reference.ResearchMode);
        for (int tick = 1; tick <= 125; tick++)
        {
            reference.Step();
            fast.Step();
            var sample = fast.Samples[^1];
            Assert.Equal(SampleHashStatus.SkippedFast, sample.HashStatus);
            Assert.Null(sample.StateHash);
            Assert.Equal(reference.Samples[^1].StateHash, fast.Engine.ComputeStateHash());
            Assert.Equal(reference.ComputeControllerStateHash(), fast.ComputeControllerStateHash());
            Assert.Equal(reference.Samples[^1] with { StateHash = null, HashStatus = SampleHashStatus.SkippedFast }, sample);
            if (tick != 76) continue;
            fast.SetPaused(true);
            fast = CheckpointStore.Decode(CheckpointStore.Encode(fast));
            Assert.True(fast.Paused);
            Assert.Equal(ResearchMode.Fast, fast.ResearchMode);
            Assert.Equal(reference.Samples[^1], fast.Samples[^1]);
            fast.RestoreControllers(AlgorithmPolicies.Restore);
            fast.Step();
            Assert.Equal(tick, fast.Engine.Tick);
            fast.SetPaused(false);
        }
        Assert.Equal(reference.CommandTape, fast.CommandTape);
        Assert.Equal(reference.Engine.EventsSince(0), fast.Engine.EventsSince(0));
        Assert.Equal(ResearchMode.Scientific, CheckpointStore.Decode(CheckpointStore.Encode(reference)).ResearchMode);
    }
}

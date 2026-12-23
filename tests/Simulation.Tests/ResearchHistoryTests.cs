using System.Text;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class ResearchHistoryTests
{
    [Fact]
    public void SameLengthAndSameArrayDoNotHideOldChanges()
    {
        var engine = Fixtures.Session().Engine;
        var world = engine.Inspect() with
        {
            Plots = [new(new(1), new(1, 2), 17, false, null, null, null, null, null)],
            Settlements = [new(1, 2, new(1), "wood", 7, 5, 333, 2, "paid")]
        };
        string Exact()
        {
            var hash = engine.ComputeStateHash(world);
            Assert.Equal(engine.ComputeStateHash(world, cached: false), hash);
            return hash;
        }
        var original = Exact();
        world.Plots[0] = world.Plots[0] with { ExpansionFor = 7 };
        var changed = Exact();
        Assert.NotEqual(original, changed);
        world.Settlements[0] = world.Settlements[0] with { PaidMinor = 334 };
        Assert.NotEqual(changed, Exact());
        world.Plots[0] = world.Plots[0] with { ExpansionFor = null };
        world.Settlements[0] = world.Settlements[0] with { PaidMinor = 333 };
        Assert.Equal(original, Exact());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(32769)]
    public void ShapeOrderEscapesAndDeepArraySurviveRestore(int size)
    {
        var graph = new ObservationGraph();
        string json = "[" + string.Join(",", Enumerable.Range(0, size).Select(i =>
            i % 2 == 0 ? "{\"a\":2.00,\"b\":null}" : "{\"b\":null,\"a\":2.00}")) + "]";
        int id = graph.AddJson(Encoding.UTF8.GetBytes(json));
        Assert.Equal(id, graph.AddJson(json.Replace("\"a\"", "\"\\u0061\"")));
        var restored = ObservationGraph.Restore([.. graph.Nodes], [.. graph.Shapes]);
        restored.CheckReachability([id]);
        Assert.Equal(json, Encoding.UTF8.GetString(restored.Bytes(id)));
        Assert.Throws<CheckpointException>(() => restored.CheckReachability([id, -1]));
        Assert.Throws<CheckpointException>(() => restored.CheckReachability([]));
    }

    [Fact]
    public async Task FailedPageInstallAndTruncatedEnvelopeLeaveLastRecoveryReadable()
    {
        var dir = Directory.CreateTempSubdirectory("delsk-history-");
        try
        {
            var game = Fixtures.Session();
            game.IndexedHistory = true;
            var slot = Path.Combine(dir.FullName, "recovery");
            game.AdvanceTo(4);
            await CheckpointStore.SaveRecoveryAsync(game, slot);
            var prior = File.ReadAllBytes(slot);
            game.AdvanceTo(9);
            Directory.Move(slot + ".parts", slot + ".aside");
            File.WriteAllText(slot + ".parts", "blocked");
            await Assert.ThrowsAnyAsync<IOException>(() => CheckpointStore.SaveRecoveryAsync(game, slot));
            Assert.Equal(prior, File.ReadAllBytes(slot));
            File.Delete(slot + ".parts");
            Directory.Move(slot + ".aside", slot + ".parts");
            await CheckpointStore.SaveRecoveryAsync(game, slot);
            File.WriteAllBytes(slot, File.ReadAllBytes(slot)[..20]);
            Assert.Throws<CheckpointException>(() => CheckpointStore.Load(slot));
            var backup = CheckpointStore.Load(slot, recoverBackup: true).Session;
            Assert.Equal(4, backup.Engine.Tick);
            backup.AdvanceTo(9);
            Assert.Equal(game.Samples, backup.Samples);
            Assert.Equal(game.Engine.ComputeStateHash(), backup.Engine.ComputeStateHash());
        }
        finally { dir.Delete(true); }
    }
}

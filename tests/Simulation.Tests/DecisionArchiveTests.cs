using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class DecisionArchiveTests
{
    private sealed record Index(int Version, int NodePage, int TurnPage, int Nodes, string Newline,
        string[] Fields, string[][] Shapes, long[][] Rows);
    private sealed record Entry(string Metadata, int[] Roots);

    private static T Read<T>(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        return JsonSerializer.Deserialize<T>(stream, SimulationJson.Options)!;
    }

    private static byte[] Export(ControllerObservationPool pool, bool compact)
    {
        using var output = new MemoryStream();
        pool.WriteIndex(output, compact);
        return output.ToArray();
    }

    private static (Index Header, ObservationNode?[] Nodes, Entry[] Turns) ReadArchive(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var index = Read<Index>(zip, "index.json");
        Assert.Equal(1, index.Version);
        Assert.Equal(2048, index.NodePage);
        Assert.Equal(128, index.TurnPage);
        Assert.Equal(Environment.NewLine, index.Newline);
        T[] Pages<T>(string table, int size, int count) =>
            Enumerable.Range(0, (count + size - 1) / size).SelectMany(page =>
            {
                var rows = Read<T[]>(zip, $"{table}/{page}");
                Assert.Equal(Math.Min(size, count - page * size), rows.Length);
                return rows;
            }).ToArray();
        return (index, Pages<ObservationNode?>("nodes", index.NodePage, index.Nodes),
            Pages<Entry>("turns", index.TurnPage, index.Rows.Length));
    }

    [Fact]
    public void CompactionSkipsOnlyEmptySlotsAndPreservesEarlyAndLateObservationsForEachActor()
    {
        var game = H2StorageTests.Frozen();
        var early = game.EnumerateControllerTurns().Take(2).ToArray();
        Assert.NotEqual(early[0].Actor, early[1].Actor);
        // История цен пересекает границы страниц и содержит сегменты массивов.
        var history = Enumerable.Range(1, 2050).Select(i => new MarketPricePoint("wood", i, i)).ToArray();
        var late = early.Select(turn => turn with
        {
            Tick = 50000, Observation = turn.Observation with { Tick = 50000, CapitalPriceHistory = [.. history] }
        }).ToArray();
        var pool = new ControllerObservationPool();
        foreach (var turn in early) pool.Add(turn);
        var samples = game.ControllerSamples;
        pool.Capture(samples[..16]);
        foreach (var turn in late) pool.Add(turn);
        var saved = pool.Capture(samples);
        string before = JsonSerializer.Serialize(saved, SimulationJson.Options);
        var sparse = ReadArchive(Export(pool, false));
        var dense = ReadArchive(Export(pool, true));
        Assert.Equal(before, JsonSerializer.Serialize(pool.Capture(samples), SimulationJson.Options));
        Assert.Equal(saved.Nodes!.Length, sparse.Header.Nodes);
        Assert.True(dense.Header.Nodes < sparse.Header.Nodes);
        Assert.True(dense.Header.Nodes > dense.Header.NodePage);
        Assert.Equal(sparse.Nodes.Count(node => node is not null), dense.Header.Nodes);
        Assert.DoesNotContain(dense.Nodes, node => node is null);
        Assert.Equal(sparse.Header.Fields, dense.Header.Fields);
        Assert.Equal(sparse.Header.Shapes, dense.Header.Shapes);
        Assert.Equal(sparse.Header.Rows, dense.Header.Rows);
        var ids = new int[sparse.Nodes.Length];
        int next = 0;
        for (int i = 0; i < sparse.Nodes.Length; i++)
        {
            if (sparse.Nodes[i] is not { } old) continue;
            ids[i] = next;
            var current = dense.Nodes[next++]!;
            Assert.Equal(old.Kind, current.Kind);
            Assert.Equal(old.Json, current.Json);
            Assert.Equal(old.Shape, current.Shape);
            Assert.Equal(old.Children?.Select(child => ids[child]).ToArray(), current.Children);
        }
        var graph = ObservationGraph.Restore(dense.Nodes.Select(n => n!).ToArray(), dense.Header.Shapes);
        var turns = early.Concat(late).ToArray();
        Assert.Equal(turns.Length, dense.Turns.Length);
        Assert.Contains(-1, dense.Turns[0].Roots);
        for (int i = 0; i < turns.Length; i++)
        {
            var turn = turns[i];
            var entry = dense.Turns[i];
            Assert.Equal(new[] { turn.Tick, turn.Actor.Value }, dense.Header.Rows[i]);
            Assert.Equal(JsonSerializer.Serialize(turn with { Observation = null! }, SimulationJson.Options), entry.Metadata);
            Assert.Equal(dense.Header.Fields.Length, entry.Roots.Length);
            using var data = new MemoryStream();
            using (var writer = new Utf8JsonWriter(data))
            {
                writer.WriteStartObject();
                for (int j = 0; j < entry.Roots.Length; j++)
                {
                    int root = entry.Roots[j];
                    int oldRoot = sparse.Turns[i].Roots[j];
                    Assert.Equal(oldRoot == -1 ? -1 : ids[oldRoot], root);
                    if (root == -1) continue;
                    writer.WritePropertyName(dense.Header.Fields[j]);
                    graph.Write(writer, root);
                }
                writer.WriteEndObject();
            }
            Assert.Equal(JsonSerializer.Serialize(turn.Observation, SimulationJson.Options), Encoding.UTF8.GetString(data.ToArray()));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingRootAndForwardEdgeAreRejectedBeforeWritingReferences(bool compact)
    {
        var pool = new ControllerObservationPool();
        pool.Add(H2StorageTests.Frozen().EnumerateControllerTurns().First());
        var snapshot = pool.Capture([]);
        var roots = snapshot.Turns[0].Fields;
        int first = roots[0];
        roots[0] = -1;
        Assert.Equal("InvalidObservationReference", Assert.Throws<CheckpointException>(() => Export(pool, compact)).ReasonCode);
        roots[0] = first;
        int branch = roots.First(id => snapshot.Nodes![id].Children is { Length: > 0 });
        snapshot.Nodes![branch].Children![0] = branch;
        Assert.Equal("InvalidObservationReference", Assert.Throws<CheckpointException>(() => Export(pool, compact)).ReasonCode);
    }
}

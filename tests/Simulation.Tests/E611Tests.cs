using System.Reflection;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class E611Tests
{
    private static GameSession City() => new(new SimulationEngine(Fixtures.Cycle() with {
        CapitalOffers = [], Elections = new(PeriodTicks:10),
        CapitalDemand = new(new(0,0),PeriodTicks:20,BootstrapBaseBudgetMinor:500,OrderTtlTicks:60)
    })) { IndexedHistory = true, PipelineHashes = true };

    [Fact]
    public async Task DigestEveryTickMatchesDirectSerializationAcrossBarriers()
    {
        await Task.WhenAll(Enumerable.Range(1,2).Select(actor => Task.Run(() =>
        {
            var game = City();
            var expected = new List<string>();
            for (int i=0;i<145;i++)
            {
                if (i%3 == 0) game.Send(new(actor),new(ActionKind.Harvest,ItemId:i%2==0?"wood":"missing",Quantity:1));
                game.Step();
                var engine = game.Engine;
                engine.ValidateInvariants();
                expected.Add(engine.ComputeStateHash(engine.Inspect(),cached:false));
                if (i == 64)
                {
                    game = CheckpointStore.Decode(CheckpointStore.Encode(game));
                    game.PipelineHashes = true;
                }
            }
            Assert.Equal(expected,game.Samples.Select(s=>s.StateHash));
        })));
    }

    [Fact]
    public void ReplacedBallotResultIsRejectedImmediately()
    {
        var world = City().Engine;
        for (int i=0;i<12;i++) world.Step();
        var rows = (List<ElectionResult>)typeof(SimulationEngine)
            .GetField("_electionResults",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(world)!;
        rows[0] = rows[0] with { TotalWeight = rows[0].TotalWeight+1 };
        Assert.Throws<InvalidOperationException>(world.Step);
        Assert.Throws<InvalidOperationException>(world.ValidateInvariants);
    }

    [Fact]
    public async Task PortableCopyAndIndependentBackupWithMissingOrCorruptPage()
    {
        var game = City();
        var dir = Directory.CreateTempSubdirectory("e611-");
        try
        {
            string path = Path.Combine(dir.FullName,"slot");
            game.AdvanceTo(22);
            await CheckpointStore.SaveRecoveryAsync(game,path);
            game.AdvanceTo(45);
            await CheckpointStore.SaveRecoveryAsync(game,path);
            string copy = Path.Combine(dir.CreateSubdirectory("other").FullName,"copy");
            File.Copy(path,copy);
            Assert.Throws<CheckpointException>(()=>CheckpointStore.Load(copy));
            Directory.CreateDirectory(copy+".parts");
            foreach (var file in Directory.GetFiles(path+".parts"))
                File.Copy(file,Path.Combine(copy+".parts",Path.GetFileName(file)));
            var restored = CheckpointStore.Load(copy).Session;
            game.Step();
            restored.Step();
            Assert.Equal(game.Samples,restored.Samples);
            CheckpointStore.Save(game,copy+".json");
            Assert.Equal(game.Samples,CheckpointStore.Decode(File.ReadAllText(copy+".json")).Samples);
            var current = JsonSerializer.Deserialize<CheckpointEnvelope>(File.ReadAllText(path),SimulationJson.Options)!;
            var backup = JsonSerializer.Deserialize<CheckpointEnvelope>(File.ReadAllText(path+".bak"),SimulationJson.Options)!;
            using var index = JsonDocument.Parse(current.PayloadJson);
            string sha = index.RootElement.EnumerateArray().Select(p=>p.GetProperty("sha256").GetString()!)
                .First(s=>!backup.PayloadJson.Contains(s,StringComparison.Ordinal));
            string part = Path.Combine(path+".parts",sha+".gz");
            var bytes = File.ReadAllBytes(part);
            bytes[20] ^= 1;
            File.WriteAllBytes(part,bytes);
            Assert.Throws<CheckpointException>(()=>CheckpointStore.Load(path));
            Assert.Equal(22,CheckpointStore.Load(path,true).Session.Engine.Tick);
            File.Delete(part);
            Assert.Equal("MissingCheckpointPage",Assert.Throws<CheckpointException>(()=>CheckpointStore.Load(path)).ReasonCode);
            Assert.Equal(22,CheckpointStore.Load(path,true).Session.Engine.Tick);
        }
        finally { dir.Delete(true); }
    }

    [Theory, InlineData("disk"), InlineData("interrupt"), InlineData("access"), InlineData("truncate")]
    public async Task FailedManifestCannotReplaceVerifiedFiles(string mode)
    {
        var game = City();
        var dir = Directory.CreateTempSubdirectory("e611-");
        try
        {
            string path = Path.Combine(dir.FullName,"slot");
            for (int i=0;i<2;i++) { game.Step(); await CheckpointStore.SaveRecoveryAsync(game,path); }
            game.Step();
            var error = Record.Exception(()=>CheckpointStore.TestPublication(game,path,(stream,bytes)=>
            {
                stream.Write(bytes.AsSpan(0,bytes.Length/2));
                if (mode=="disk") throw new IOException("Disk full");
                if (mode=="interrupt") throw new OperationCanceledException();
                if (mode=="access") throw new UnauthorizedAccessException();
            }));
            Assert.Equal(mode switch
            {
                "disk"=>typeof(IOException), "interrupt"=>typeof(OperationCanceledException),
                "access"=>typeof(UnauthorizedAccessException), _=>typeof(CheckpointException)
            },error?.GetType());
            Assert.Equal(2,CheckpointStore.Load(path).Session.Engine.Tick);
            Assert.Equal(1,CheckpointStore.Load(path+".bak").Session.Engine.Tick);
        }
        finally { dir.Delete(true); }
    }
}

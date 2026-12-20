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

    [Theory, InlineData(2_097_153, 1, 1), InlineData(20, 1_048_577, 1),
     InlineData(1_048_576, 20, 129), InlineData(20, 1_048_576, 1025)]
    public void AggregateAndPerPageLimitsPrecedeAnyRead(int bytes,int plain,int count)
    {
        string index = JsonSerializer.Serialize(Enumerable.Repeat(new { sha256=new string('a',64),bytes,plain },count));
        var envelope = new CheckpointEnvelope(4,index,Hash(System.Text.Encoding.UTF8.GetBytes(index)));
        var error = Assert.Throws<CheckpointException>(()=>CheckpointStore.Decode(
            JsonSerializer.Serialize(envelope,SimulationJson.Options)));
        Assert.Equal(count == 1 ? "InvalidCheckpointPages" : "CheckpointTooLarge",error.ReasonCode);
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    [Fact]
    public void ValidDigestCannotHideUndeclaredInflatedBytes()
    {
        using var buffer = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(buffer,System.IO.Compression.CompressionLevel.Fastest,true))
            gzip.Write(new byte[65536]);
        byte[] data = buffer.ToArray();
        string index = JsonSerializer.Serialize(new[]{new{sha256=Hash(data),bytes=data.Length,plain=1}});
        var envelope = new CheckpointEnvelope(4,index,Hash(System.Text.Encoding.UTF8.GetBytes(index))) { Pages=[data] };
        var error = Assert.Throws<CheckpointException>(()=>CheckpointStore.Decode(
            JsonSerializer.Serialize(envelope,SimulationJson.Options)));
        Assert.Equal("InvalidCheckpointPageSize",error.ReasonCode);
    }

    [Fact]
    public async Task RotationKeepsOnlyReferencedPagesAndDoesNotTouchAnotherSlot()
    {
        var dir = Directory.CreateTempSubdirectory("e611-");
        try
        {
            string primary = Path.Combine(dir.FullName,"one");
            string second = Path.Combine(dir.FullName,"two");
            var a = City();
            var b = City();
            for (int i=0;i<4;i++)
            {
                if (i == 3)
                {
                    using var manifest = JsonDocument.Parse(File.ReadAllText(primary));
                    var pretty = JsonSerializer.Serialize(manifest.RootElement,
                        new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(primary,pretty);
                }
                a.Step();
                b.AdvanceTo(5*(i+1));
                await Task.WhenAll(CheckpointStore.SaveRecoveryAsync(a,primary),CheckpointStore.SaveRecoveryAsync(b,second));
            }
            foreach (var (path,tick) in new[]{ (primary,4), (second,20) })
            {
                Assert.Equal(tick,CheckpointStore.Load(path).Session.Engine.Tick);
                Assert.Equal(tick==4 ? 3 : 15,CheckpointStore.Load(path+".bak").Session.Engine.Tick);
                var live = File.ReadAllText(path)+File.ReadAllText(path+".bak");
                Assert.All(Directory.GetFiles(path+".parts"),file=>Assert.Contains(Path.GetFileNameWithoutExtension(file),live));
            }
        }
        finally { dir.Delete(true); }
    }
}

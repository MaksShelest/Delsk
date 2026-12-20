using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class E61CheckpointTests
{
    [Theory, InlineData(1), InlineData(2), InlineData(3)]
    public void ReadAndContinueAllEnvelopes(int version)
    {
        var game=Fixtures.Session();
        Fixtures.Command(game,new(ActionKind.Harvest,ItemId:"wood",Quantity:1));
        string payload = game.CreateSessionJson();
        if (version == 2)
        {
            using var stream=new MemoryStream();
            using (var zip=new GZipStream(stream, CompressionLevel.Fastest, true)) zip.Write(Encoding.UTF8.GetBytes(payload));
            payload=Convert.ToBase64String(stream.ToArray());
        }
        string json=version==3 ? CheckpointStore.Encode(game) : JsonSerializer.Serialize(new CheckpointEnvelope(
            version,payload,Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))), SimulationJson.Options);
        var copy=CheckpointStore.Decode(json);
        Assert.Equal(game.Engine.EventsSince(0),copy.Engine.EventsSince(0));
        Assert.Equal(game.CommandTape,copy.CommandTape);
        game.Step(); copy.Step();
        Assert.Equal(game.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
    }

    [Theory, InlineData("disk"), InlineData("access"), InlineData("interrupt"), InlineData("corrupt")]
    public void PublicationFaultPreservesLastTwoVerifiedFiles(string mode)
    {
        var game=Fixtures.Session();
        var dir=Directory.CreateTempSubdirectory("e61-");
        try
        {
            string path=Path.Combine(dir.FullName,"world");
            CheckpointStore.Save(game,path);
            game.Step();
            CheckpointStore.Save(game,path);
            var prior=File.ReadAllBytes(path);
            var backup=File.ReadAllBytes(path+".bak");
            game.Step();
            var failure=Record.Exception(()=>CheckpointStore.TestPublication(game,path,(file,bytes)=>{
                if (mode=="access") throw new UnauthorizedAccessException();
                file.Write(bytes.AsSpan(0,bytes.Length/2));
                if (mode=="disk") throw new IOException("Disk full");
                if (mode=="interrupt") throw new OperationCanceledException();
                file.WriteByte(0xff);
            }));
            Assert.Equal(mode switch
            {
                "disk"=>typeof(IOException), "access"=>typeof(UnauthorizedAccessException),
                "interrupt"=>typeof(OperationCanceledException), _=>typeof(CheckpointException)
            },failure?.GetType());
            Assert.Equal(prior,File.ReadAllBytes(path));
            Assert.Equal(backup,File.ReadAllBytes(path+".bak"));
            Assert.Empty(dir.GetFiles("*.tmp-*"));
            Assert.Equal(1,CheckpointStore.Load(path).Session.Engine.Tick);
            Assert.Equal(0,CheckpointStore.Load(path+".bak").Session.Engine.Tick);
        }
        finally { dir.Delete(true); }
    }
}

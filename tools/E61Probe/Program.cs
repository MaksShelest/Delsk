using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;

// Изолированная проба для двух ревизий. В игровую сборку не добавляем API для подмены журнала.
var options = SimulationJson.Options;
var session = new GameSession(new SimulationEngine(RunArtifacts.LoadScenario("scenarios/economic-cycle.json")));
var accounts = session.Engine.Inspect().Accounts.Take(2).Select(a => a.Id.Value).ToArray();
const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
static object Field(object obj, string name) => obj.GetType().GetField(name, Hidden)!.GetValue(obj)!;
IList Ledger() => (IList)Field(Field(session.Engine,"_economy"),"_ledger");
var rowType = Ledger().GetType().GetGenericArguments()[0];
void Pair(string reason, int extra=0)
{
    // Две противоположные проводки не меняют балансы. После загрузки индексы строит сам Core.
    var list = Ledger();
    for (int i=0; i<2; i++)
        list.Add(Activator.CreateInstance(rowType, 0L, accounts[i], accounts[1-i], 1L, i==1 && extra==1 ? reason+"z" : reason));
}
int Width(string reason) => JsonSerializer.SerializeToUtf8Bytes(
    new LedgerRecord(0,new(accounts[0]),new(accounts[1]),1,reason),options).Length + 1;
if (args is ["restore",var saved])
{
    long before = GC.GetTotalAllocatedBytes(true);
    var watch = Stopwatch.StartNew();
    var restored = CheckpointStore.Load(saved).Session;
    double ms = watch.Elapsed.TotalMilliseconds;
    long allocated = GC.GetTotalAllocatedBytes(true)-before;
    Console.WriteLine(JsonSerializer.Serialize(new{tick=restored.Engine.Tick,ms,allocated,
        stateHash=restored.Engine.ComputeStateHash(),controllerStateHash=restored.ComputeControllerStateHash()}));
    return 0;
}
if (args is ["pages",var folder,var fixture])
{
    Directory.CreateDirectory(folder);
    if (fixture == "synthetic")
    {
        var random = new Random(42);
        byte[] buffer = new byte[1536];
        for (int i = 0; i < 46000; i++)
        {
            random.NextBytes(buffer);
            Pair(Convert.ToBase64String(buffer));
        }
        try { CheckpointStore.Encode(session); throw new Exception("Legacy limit not reached"); }
        catch (CheckpointException ex) when (ex.ReasonCode == "CheckpointTooLarge") { }
    }
    else session = CheckpointStore.Load(fixture).Session;
    typeof(GameSession).GetProperty("IndexedHistory", Hidden)!.SetValue(session,true);
    string hash = session.Engine.ComputeStateHash();
    var clock = Stopwatch.StartNew();
    string file = Path.Combine(folder,"recovery.json");
    int bytes = await CheckpointStore.SaveRecoveryAsync(session,file);
    double saveMs = clock.Elapsed.TotalMilliseconds;
    clock.Restart();
    var copy = CheckpointStore.Load(file).Session;
    double loadMs = clock.Elapsed.TotalMilliseconds;
    if (copy.Engine.ComputeStateHash() != hash || copy.ComputeControllerStateHash()!=session.ComputeControllerStateHash())
        throw new Exception("Recovery hash");
    long? portable = null;
    string point = Path.Combine(folder,"inspection.json");
    CheckpointStore.Save(session,point);
    portable = new FileInfo(point).Length;
    if (fixture == "synthetic")
    {
        if (bytes <= CheckpointStore.MaximumBytes || portable <= CheckpointStore.MaximumBytes)
            throw new Exception("File too small");
        session.Step(); copy.Step();
        if (copy.Engine.ComputeStateHash()!=session.Engine.ComputeStateHash()) throw new Exception("Continuation");
    }
    Console.WriteLine(JsonSerializer.Serialize(new{tick=session.Engine.Tick,hash,bytes,portable,saveMs,loadMs}));
    return 0;
}
if (args is ["extract",var path,var destination])
{
    var copy=CheckpointStore.Load(path).Session;
    string world=copy.Engine.CreateCheckpointJson();
    using (var file = new StreamWriter(new FileStream(destination,FileMode.CreateNew))) file.Write(world);
    Console.WriteLine(JsonSerializer.Serialize(new{tick=copy.Engine.Tick, length=world.Length, bytes=new FileInfo(path).Length}));
    return 0;
}
if (args is ["world",var source])
{
    // Один и тот же декодированный мир можно подать обеим ревизиям.
    var engine=SimulationEngine.FromCheckpointJson(File.ReadAllText(source));
    var postings=engine.Ledger();
    int rows=postings.Length;
    int bytes=JsonSerializer.SerializeToUtf8Bytes(postings,options).Length;
    var probe=typeof(SimulationEngine).GetMethod("ComputeStateHash",Hidden)!;
    string reference=(string)probe.Invoke(engine,[engine.Inspect(),null,false])!;
    if (engine.ComputeStateHash()!=reference) throw new Exception("Hash");
    var prefix=Field(engine,"_ledgerHash");
    int cached=(int)prefix.GetType().GetProperty("Count")!.GetValue(prefix)!;
    const int repeat=8;
    var gc=Enumerable.Range(0,3).Select(GC.CollectionCount).ToArray();
    long initial=GC.GetAllocatedBytesForCurrentThread();
    var timer=Stopwatch.StartNew();
    for (int i=0;i<repeat;i++) if (engine.ComputeStateHash()!=reference) throw new Exception("Repeat");
    timer.Stop();
    long allocated=GC.GetAllocatedBytesForCurrentThread()-initial;
    int fallback=rows>cached ? repeat : 0;
    Console.WriteLine(JsonSerializer.Serialize(new {tick=engine.Tick,rows,bytes,cached,repeat,fallback,arrays=fallback,
        firstUncachedTick=cached<rows ? postings[cached].Tick : (long?)null,
        reserialized=rows*fallback,allocated,ms=timer.Elapsed.TotalMilliseconds,
        gc=gc.Select((n,i)=>GC.CollectionCount(i)-n),reference}));
    return 0;
}
if (args is ["isolate",var checkpoint])
{
    // Только запись. Передаём старому хосту реальный мир без истории контроллеров,
    // измерителей и Runner, чтобы локализовать большое поле.
    string json = File.ReadAllText(checkpoint);
    var engine = SimulationEngine.FromCheckpointJson(json);
    if (!string.Equals(json,engine.CreateCheckpointJson(),StringComparison.Ordinal))
        throw new Exception("World");
    try
    {
        int bytes = CheckpointStore.Encode(new GameSession(engine)).Length;
        Console.WriteLine(JsonSerializer.Serialize(new {tick=engine.Tick,json.Length,bytes}));
    }
    catch (ArgumentException ex)
    {
        Console.WriteLine(JsonSerializer.Serialize(new {tick=engine.Tick,json.Length,ex.Message,
            stack=new StackTrace(ex,false).ToString()}));
        return 2;
    }
    return 0;
}
if (args is ["large"])
{
    const int size = 167576414;
    string pad = new('x', 2048);
    int left = size - session.Engine.CreateCheckpointJson().Length + (Ledger().Count == 0 ? 1 : 0);
    int width = Width(pad);
    while (left >= 4 * width) { Pair(pad); left -= 2 * width; }
    Pair(new('y',(left-2*Width(""))/2),left%2);
    int actual = session.Engine.CreateCheckpointJson().Length;
    if (actual != size) throw new Exception("Size");
    try
    {
        string encoded = CheckpointStore.Encode(session);
        var copy = CheckpointStore.Decode(encoded);
        if (copy.Engine.ComputeStateHash() != session.Engine.ComputeStateHash()) throw new Exception("Hash");
        Console.WriteLine(JsonSerializer.Serialize(new { actual, bytes=encoded.Length, restored=true }));
    }
    catch (ArgumentException ex)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { actual, ex.Message, stack = new StackTrace(ex,false).ToString() }));
        return 2;
    }
    return 0;
}
var compute = typeof(SimulationEngine).GetMethod("ComputeStateHash", Hidden)!;
int count = Ledger().Count;
const int limit = 8*1024*1024;
int pair = Width("Probe")*2;
int until = (limit-1)/pair;
foreach (int target in new[]{100,until-1,until,until+1,until+2,until*2,until*2+1,until*2+2})
{
    while (Ledger().Count < count+target*2) Pair("Probe");
    var engine = session.Engine;
    string reference = (string)compute.Invoke(engine, [engine.Inspect(),null,false])!;
    if (engine.ComputeStateHash()!=reference) throw new Exception("Hash");
    var prefix = Field(engine,"_ledgerHash");
    var cached = (int)prefix.GetType().GetProperty("Count")!.GetValue(prefix)!;
    int rows = Ledger().Count;
    int bytes = JsonSerializer.SerializeToUtf8Bytes(engine.Ledger(),options).Length;
    const int repeat = 8;
    var gc = Enumerable.Range(0,3).Select(GC.CollectionCount).ToArray();
    long initial = GC.GetAllocatedBytesForCurrentThread();
    var timer = Stopwatch.StartNew();
    for (int i=0;i<repeat;i++) if (engine.ComputeStateHash()!=reference) throw new Exception("Repeat");
    timer.Stop();
    long allocated = GC.GetAllocatedBytesForCurrentThread() - initial;
    int fallback = rows > cached ? repeat : 0;
    Console.WriteLine(JsonSerializer.Serialize(new { rows, bytes, cached, repeat, fallback, arrays=fallback,
        reserialized=rows*fallback, allocated, ms=timer.Elapsed.TotalMilliseconds,
        gc=gc.Select((n,i)=>GC.CollectionCount(i)-n), reference }));
    if (target == until+2 || target == until*2)
    {
        session=CheckpointStore.Decode(CheckpointStore.Encode(session));
        if (session.Engine.ComputeStateHash()!=reference) throw new Exception("Restore");
    }
}
return 0;

#:property PublishAot=false
// Изолированное измерение реальных строк. Никаких изменений или шагов мира.
// dotnet build History.cs -c Release -o <out>
// dotnet <out>/History.dll <каталог Runner> <каталог run> <число строк>
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var home = Path.GetFullPath(args[0]);
var core = Assembly.LoadFrom(Path.Combine(home, "Simulation.Core.dll"));
var hosting = Assembly.LoadFrom(Path.Combine(home, "Simulation.Hosting.dll"));
if (args[2] == "load")
{
    var store = hosting.GetType("Simulation.Hosting.CheckpointStore")!;
    var loaded = store.GetMethod("Load", BindingFlags.Public | BindingFlags.Static)!
        .Invoke(null, [args[1], false, null])!;
    var session = loaded.GetType().GetProperty("Session")!.GetValue(loaded)!;
    var world = session.GetType().GetProperty("Engine")!.GetValue(session)!;
    var hash = world.GetType().GetMethod("ComputeStateHash", Type.EmptyTypes)!.Invoke(world, []);
    Console.WriteLine($"{Environment.ProcessId} {hash}");
    Console.ReadLine();
    GC.KeepAlive(loaded);
    return;
}

int n = int.Parse(args[2]);
var options = (JsonSerializerOptions)core.GetType("Simulation.Core.SimulationJson")!.GetProperty("Options")!.GetValue(null)!;
var sorted = core.GetType("Simulation.Core.SimulationEngine+OrderedRows`1")!.MakeGenericType(typeof(JsonElement));
var graph = hosting.GetType("Simulation.Hosting.ObservationGraph")!;
var add = graph.GetMethod("AddJson", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!;
string[] Lines(string name) => File.ReadLines(Path.Combine(args[1],name+".jsonl")).Take(n).ToArray();
var lines = Lines("events");
var ledger = Lines("ledger");
var records = Lines("commands").Select(s=>JsonSerializer.Deserialize<JsonElement>(s).GetProperty("command")).ToArray();
var rows = new Dictionary<string,JsonElement>(StringComparer.Ordinal);
for (int i=0; i<n; i++)
{
    // Для длинных таблиц независимые копии одного журнала с номером источника в ключе.
    var item = records[i%records.Length];
    rows.Add($"{i/records.Length}/{item.GetProperty("commandId").GetString()}",item);
}
byte[] expected = JsonSerializer.SerializeToUtf8Bytes(rows.OrderBy(k=>k.Key,StringComparer.Ordinal).ToArray(),options);
byte[] journal = Encoding.UTF8.GetBytes("["+string.Join(',',ledger)+"]");
var goal = SHA256.HashData(expected);
if (ledger.Length!=n || lines.Length!=n) throw new InvalidDataException();
var command = sorted.GetMethod("Snapshot")!;

for (int pass=0;pass<6;pass++)
{
    Measure("commands",expected.Length,()=>command.Invoke(Activator.CreateInstance(sorted),[rows])!,
        array=>{
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            array.GetType().GetMethod("WriteTo")!.Invoke(array,[sha]);
            if(!goal.AsSpan().SequenceEqual(sha.GetHashAndReset())) throw new InvalidDataException();
        });
    Measure("graph",lines.Sum(s=>s.Length),()=>{
        var result=Activator.CreateInstance(graph, nonPublic:true)!;
        var append=add.CreateDelegate<Func<string,int>>(result);
        foreach (var line in lines) append(line);
        return result;
    });
    Measure("ledgerDigest",journal.Length,()=>{
        byte[] value=[];
        for (int i=0;i<16;i++) value=SHA256.HashData(journal);
        return value;
    },repeat:16);

    void Measure(string name, int bytes, Func<object> build, Action<object>? check=null, int repeat=1)
    {
        // Принудительный сбор только в отдельном стенде вне измеряемого отрезка.
        long live=GC.GetTotalMemory(true);
        long allocation=GC.GetAllocatedBytesForCurrentThread();
        var mark=Stopwatch.GetTimestamp();
        var value=build();
        var elapsed=Stopwatch.GetElapsedTime(mark).TotalMilliseconds/repeat;
        long allocated=(GC.GetAllocatedBytesForCurrentThread()-allocation)/repeat;
        long retained=GC.GetTotalMemory(true)-live;
        check?.Invoke(value);
        if(pass!=0)Console.WriteLine($"{Path.GetFileName(home)},{name},{n},{bytes},{pass},{elapsed:F5},{allocated},{retained}");
        GC.KeepAlive(value);
    }
}

using System.Diagnostics;
using System.Runtime;
using System.Text.Json;
using Simulation.Hosting;

// Только для копии Runner. Счётчики накопительные, на границах интервалов.
static class Window
{
    static readonly Process Self = Process.GetCurrentProcess();
    static readonly Dictionary<string,object> Marks = [];
    public static void At(string key, SessionMeasurements? profile=null)
    {
        Self.Refresh();
        Marks.Add(key,new {
            utc=DateTime.UtcNow, ms=Stopwatch.GetTimestamp()*1000.0/Stopwatch.Frequency,
            cpu=Self.TotalProcessorTime.TotalMilliseconds, allocated=GC.GetTotalAllocatedBytes(true),
            heap=GC.GetTotalMemory(false), rss=Self.WorkingSet64, peak=Self.PeakWorkingSet64,
            pause=GC.GetTotalPauseDuration().TotalMilliseconds,
            collections=Enumerable.Range(0,3).Select(GC.CollectionCount).ToArray(),
            phases=profile?.Capture()
        });
    }
    public static void Finish(double export)
    {
        At("end");
        File.WriteAllText(Environment.GetEnvironmentVariable("E44_STATS")!,JsonSerializer.Serialize(new {
            Marks,export,GCSettings.IsServerGC,GCSettings.LatencyMode,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,Environment.ProcessorCount,
            runtime=Environment.Version.ToString()
        }));
    }
}

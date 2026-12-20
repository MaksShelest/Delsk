using System.Diagnostics;
namespace Simulation.Hosting;

/// <summary>Opt-in host measurements; absent from world state, controller inputs and checkpoints.</summary>
public sealed class SessionMeasurements
{
    public bool Detailed { get; init; }
    internal readonly Dictionary<string,long> Counters = [];
    internal void Count(string name, long value)
    {
        lock (Counters) Counters[name] = Counters.GetValueOrDefault(name) + value;
    }
    public sealed record Metric(long Calls,double Milliseconds,long AllocatedBytes);
    private readonly Dictionary<string,Metric> _metrics=[];
    public readonly record struct Mark(long Timestamp,long Allocated);
    public Mark Start()=>new(Stopwatch.GetTimestamp(),GC.GetTotalAllocatedBytes(false));
    internal void AddElapsed(string phase, TimeSpan duration)
    {
        lock (_metrics)
        {
            var previous=_metrics.GetValueOrDefault(phase)??new(0,0,0);
            _metrics[phase]=new(previous.Calls+1,previous.Milliseconds+duration.TotalMilliseconds,previous.AllocatedBytes);
        }
    }
    public void End(string phase,Mark mark)
    {
        lock (_metrics)
        {
            var previous=_metrics.GetValueOrDefault(phase)??new(0,0,0);
            _metrics[phase]=new(previous.Calls+1,previous.Milliseconds+Stopwatch.GetElapsedTime(mark.Timestamp).TotalMilliseconds,
                previous.AllocatedBytes+Math.Max(0,GC.GetTotalAllocatedBytes(false)-mark.Allocated));
        }
    }
    public IReadOnlyDictionary<string,Metric> Capture() { lock (_metrics) return new Dictionary<string,Metric>(_metrics); }
}

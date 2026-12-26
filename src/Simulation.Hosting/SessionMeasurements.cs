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
    private readonly System.Threading.Lock _gate=new();
    private readonly Dictionary<string,Metric> _metrics=[];
    private readonly Dictionary<string,List<double>> _samples=[];
    public object[] Distribution()
    {
        lock (_gate) return _samples.Select(p=>
        {
            var a=p.Value.Order().ToArray();
            double At(int percent)=>Math.Round(a[(a.Length*percent+99)/100-1],3);
            return (object)new { Phase=p.Key, Count=a.Length, P50Us=At(50), P95Us=At(95), P99Us=At(99), MaxUs=a[^1] };
        }).ToArray();
    }
    public readonly record struct Mark(long Timestamp,long Allocated);
    public Mark Start()=>new(Stopwatch.GetTimestamp(),GC.GetTotalAllocatedBytes(false));
    internal void AddElapsed(string phase, TimeSpan duration)
    {
        lock (_gate)
        {
            var previous=_metrics.GetValueOrDefault(phase)??new(0,0,0);
            _metrics[phase]=new(previous.Calls+1,previous.Milliseconds+duration.TotalMilliseconds,previous.AllocatedBytes);
        }
    }
    public void End(string phase,Mark mark)
    {
        lock (_gate)
        {
            var previous=_metrics.GetValueOrDefault(phase)??new(0,0,0);
            var elapsed=Stopwatch.GetElapsedTime(mark.Timestamp);
            if (Detailed && phase is "policy" or "v2-operations" or "v2-conflict" or "decision-barrier" or "v2-strategy" or "v2-investment" or "observations")
            {
                if (!_samples.TryGetValue(phase,out var list)) _samples[phase]=list=[];
                if (list.Count<65536) list.Add(elapsed.TotalMicroseconds);
            }
            _metrics[phase]=new(previous.Calls+1,previous.Milliseconds+elapsed.TotalMilliseconds,
                previous.AllocatedBytes+Math.Max(0,GC.GetTotalAllocatedBytes(false)-mark.Allocated));
        }
    }
    public IReadOnlyDictionary<string,Metric> Capture() { lock (_gate) return new Dictionary<string,Metric>(_metrics); }
}

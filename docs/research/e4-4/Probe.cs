using System.Diagnostics;
using System.Text.Json;
namespace Simulation.Core;

// Только для однопоточного диагностического Runner.
public static class Probe
{
    static readonly Dictionary<string,long[]> Costs = [];
    static readonly Dictionary<string,long> Counts = [];
    static WorldView? previous;
    static long any, commands;
    public static bool Command(bool result) { commands++; return result; }
    static int lastEvents,lastLedger,lastPeriods;
    public static void Delta(int events,int ledger,int periods)
    {
        Count("addedEvents",events-lastEvents);
        Count("addedLedger",ledger-lastLedger);
        Count("addedPeriods",periods-lastPeriods);
        (lastEvents,lastLedger,lastPeriods)=(events,ledger,periods);
    }
    public static bool Match(bool result) { any++; return result; }
    public static void Count(string key, long value) => Counts[key]=Counts.GetValueOrDefault(key)+value;
    public static void Begin() { Costs.Clear(); Counts.Clear(); any=commands=0; }
    public static void Finish()
    {
        Counts["allocationPredicates"]=any; Counts["commandPredicates"]=commands;
        File.WriteAllText(Environment.GetEnvironmentVariable("E44_PROBE")!,
            JsonSerializer.Serialize(new { Costs, Counts, Stopwatch.Frequency }));
    }
    public readonly struct Span(string name) : IDisposable
    {
        readonly long start=Stopwatch.GetTimestamp(), bytes=GC.GetAllocatedBytesForCurrentThread();
        public void Dispose()
        {
            long elapsed=Stopwatch.GetTimestamp()-start, allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;
            if(!Costs.TryGetValue(name,out var v)) Costs.Add(name,v=new long[3]);
            v[0]++; v[1]+=elapsed; v[2]+=allocated;
        }
    }
    public static T Time<T>(string name,Func<T> read)
    {
        using var s=new Span(name);
        return read();
    }
    public static void World(WorldView current)
    {
        Count("batches",1);
        Count("accounts",current.Accounts.Length);
        Count("capital",current.CapitalOffers.Length);
        Count("positive",current.CapitalOffers.LongCount(o=>o.RemainingQuantity>0));
        Count("contracts",current.DeliveryContracts.Length);
        Count("openContracts",current.DeliveryContracts.LongCount(d=>d.ClosedTick is null));
        Count("market",current.MarketOffers.Length);
        Count("notClosed",current.MarketOffers.LongCount(o=>o.Status!=MarketOfferStatus.Closed));
        Count("allocations",current.MarketAllocations.Length);
        Count("pending",current.MarketAllocations.LongCount(a=>a.RemainingQuantity>0));
        if(previous is {} old)
        {
            Changed("capital",old.CapitalOffers,current.CapitalOffers);
            Changed("contracts",old.DeliveryContracts,current.DeliveryContracts);
            Changed("market",old.MarketOffers,current.MarketOffers);
            Changed("allocations",old.MarketAllocations,current.MarketAllocations);
        }
        previous=current;
    }
    static void Changed<T>(string name,T[] a,T[] b)
    {
        long changes=Math.Abs(a.Length-b.Length);
        for(int i=0;i<Math.Min(a.Length,b.Length);i++)
            if(!EqualityComparer<T>.Default.Equals(a[i],b[i])) changes++;
        Count(name+"ChangedPositions",changes);
    }
}

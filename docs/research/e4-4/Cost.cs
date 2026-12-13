using Simulation.Core;
using Simulation.Hosting;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

var session=CheckpointStore.Load(args[0]).Session;
var engine=session.Engine;
var type=typeof(SimulationEngine);
const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
Action Bind(string name)=>type.GetMethod(name,flags)!.CreateDelegate<Action>(engine);
var kit=type.GetMethod("VehicleKitInvestment",flags)!.CreateDelegate<Func<long,long>>(engine);
var logistics=Bind("ValidateLogisticsInvariants");
var delivery=Bind("ValidateDeliveryInvariants");
var vehicles=engine.InspectFleet()!.Vehicles;
var world=engine.Inspect();
var events=engine.EventsSince(0);
var keys=new[]{"LogisticsTripPrepared","FreightBudgetExtended","FreightUnitsReceived","LogisticsCargoReturned","LogisticsCargoLoaded","LogisticsWagesPaid"};
var trips=world.Logistics.Where(l=>l.Trip!=null).Select(l=>l.Trip!.Id).ToArray();
object Measure(Action run,int times)
{
    for(int i=0;i<8;i++)run();
    var samples=new List<double>();
    long bytes=0;
    for(int r=0;r<5;r++)
    {
        long before=GC.GetAllocatedBytesForCurrentThread(), t=Stopwatch.GetTimestamp();
        for(int i=0;i<times;i++)run();
        double us=Stopwatch.GetElapsedTime(t).TotalMicroseconds/times;
        bytes+=GC.GetAllocatedBytesForCurrentThread()-before;
        samples.Add(Math.Round(us,3));
    }
    return new{us=samples,bytes=bytes/(5*times)};
}
object Index(string reset,string refresh)
{
    var clear=Bind(reset);
    var fill=Bind(refresh);
    clear();fill();clear();
    var empty=GC.GetTotalMemory(true);
    fill();
    long delta=GC.GetTotalMemory(true)-empty;
    return new{delta,refresh=Measure(fill,1000),rebuild=Measure(()=>{clear();fill();},1)};
}
long equipment=0;
void Fleet()
{
    long value=0;
    foreach(var v in vehicles)value=checked(value+kit(v.Id));
    equipment=value;
}
var output=new {
    engine.Tick, rows=events.Length, postings=engine.HistoryCounts.Postings, vehicles=vehicles.Length, trips,
    kitRows=events.Count(e=>e.Type=="VehicleKitStarted"), materials=events.Count(e=>e.Type=="ConstructionMaterialConsumed"),
    tripRows=events.Count(e=>keys.Contains(e.Type)&&trips.Contains(e.EntityId)),
    preparedPositions=trips.Select(id=>Array.FindIndex(events,e=>e.Type=="LogisticsTripPrepared"&&e.EntityId==id)+1).ToArray(),
    fleet=Measure(Fleet,10),equipment,logistics=Measure(logistics,10),delivery=Measure(delivery,10),
    eventIndex=Index("ResetEventIndex","IndexEvents"),
    ledgerIndex=type.GetMethod("Refresh44",flags)==null?null:Index("Reset44","Refresh44"),
    state=engine.ComputeStateHash()
};
File.WriteAllText(args[1],JsonSerializer.Serialize(output));
GC.KeepAlive(session);

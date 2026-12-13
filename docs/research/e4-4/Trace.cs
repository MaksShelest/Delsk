using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using System.Text.Json;

var marks=JsonDocument.Parse(File.ReadAllText(args[1])).RootElement.GetProperty("runs")[0].GetProperty("Marks");
var start=marks.GetProperty("warm").GetProperty("utc").GetDateTime();
var end=marks.GetProperty("steady").GetProperty("utc").GetDateTime();
using var log=new TraceLog(TraceLog.CreateFromEventPipeDataFile(args[0]));
var cpu=new Dictionary<string,long>();
var allocation=new Dictionary<string,long>();
var events=new Dictionary<string,long>();
var threads=new Dictionary<int,int>();
foreach(var e in log.Events)
{
    var t=e.TimeStamp.ToUniversalTime();
    if(t<start||t>=end)continue;
    events[e.EventName]=events.GetValueOrDefault(e.EventName)+1;
    if(e is GCAllocationTickTraceData a)
    {
        var type=a.TypeName??"?";
        allocation[type]=allocation.GetValueOrDefault(type)+a.AllocationAmount64;
    }
    if(!e.ProviderName.Contains("SampleProfiler"))continue;
    var seen=new HashSet<string>();
    for(var stack=e.CallStack();stack!=null;stack=stack.Caller)
    {
        string name=stack.CodeAddress.FullMethodName??"";
        if(name.Contains("Simulation.")||name.Contains("Agents.Algorithmic"))
            seen.Add(name.Split('(')[0]);
    }
    if(seen.Count>0)threads[e.ThreadID]=threads.GetValueOrDefault(e.ThreadID)+1;
    foreach(var key in seen)cpu[key]=cpu.GetValueOrDefault(key)+1;
}
object Top(Dictionary<string,long> d)=>d.OrderByDescending(x=>x.Value).Take(35).ToDictionary();
File.WriteAllText(args[2],JsonSerializer.Serialize(new{start,end,threads,cpu=Top(cpu),allocation=Top(allocation),events=Top(events)}));

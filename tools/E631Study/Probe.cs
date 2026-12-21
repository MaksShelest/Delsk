using System.Security.Cryptography;
using System.Text.Json;
using Simulation.Core;

namespace Agents.Algorithmic;

// Подмена доступна только в этом исполняемом файле. Первая подходящая пара до выдачи команды.
internal sealed record Prediction(long Actor,long Tick,string Observation,string Key,string Goal,
    long SaleScore,long SupplyScore,bool F,bool Flow,bool Planner,PlanComparison Comparison);
internal sealed partial class Options
{
    internal static Action<Prediction>? Record;
    internal static bool SupplyFirst;
    internal static bool Recovery;
    partial void Study(Business business,ref Choice[] ranked)
    {
        if (Record==null || ranked.Length==0 || ranked[0].Plan.Goal!="HaulOutput") return;
        var b=business;
        var sale=ranked[0];
        var haul=sale.Plan;
        var supply=choices.Where(x=>OrderPlanner.IsSupply(x.Plan,haul))
            .OrderByDescending(x=>x.Score).ThenBy(x=>x.Plan.Key,StringComparer.Ordinal).FirstOrDefault();
        if (supply==null) return;
        var l=b.Lines.FirstOrDefault(x=>x.Id==haul.Details.Plant && x.Product==haul.Details.Item);
        if (l==null) return;
        long q=Business.Free(l.Output,l.Product)+l.Recipe.OutputQuantity;
        bool f=b.Bag.OccupiedVolume==0 && !l.Full && b.Cash>=b.Reserve+l.BatchCost && !b.Preparing(l)
            && q<=b.Room(b.Bag,l.Product) && l.Buyers>=q && b.Room(l.Output,l.Product)>=l.Recipe.OutputQuantity;
        var need=Flow.Needs(b,b.Lines.Where(x=>x.Input.Id==l.Input.Id).ToArray())
            .FirstOrDefault(n=>n.Item==supply.Plan.Details.Item);
        bool due=need.Batch>0 && need.Deadline<need.Lead+haul.Details.Duration;
        var result=Recovery ? DispatchChoice.Compare(b,l,haul,supply.Plan) : OrderPlanner.Compare(b,haul,supply.Plan,false);
        if (Recovery) due=DispatchChoice.Physical(result);
        var hash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(b.O,SimulationJson.Options)));
        Record(new(b.Actor,b.Tick,hash,supply.Plan.Key,supply.Plan.Goal,sale.Score,supply.Score,f,due,
            result.Selected=="P2",result));
        Record=null;
        if (SupplyFirst) ranked=[supply,..ranked.Where(x=>x!=supply).Take(3)];
    }
}

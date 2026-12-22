using Simulation.Core;

namespace Agents.Algorithmic;

internal sealed record OperationEvent(long Tick,string Event,string Item,long Quantity,long Age,string Detail);
internal sealed record Stall(long Tick,long Duration,string Reason,string Goal,string Item,long Free,long Room,
    int Obligations,int Alternatives,string[] Rejected,string Choice);
internal sealed record SupplyForecast(long Tick,long Line,string Item,long Stock,long Kits,long Cycle,
    long RunsOut,long Lead,long Incoming,long Elsewhere,long Room,long OutputIn,long Target);

internal sealed class EnterpriseStats
{
    public long Idle {get;set;}
    public long Longest {get;set;}
    public long Episodes {get;set;}
    public long Blocked {get;set;}
    public long Reviews {get;set;}
    public long Waiting {get;set;}
    public long Recovered {get;set;}
    public long Repeated {get;set;}
    public long Navigation {get;set;}
    public long Pending {get;set;}
    public long PendingUnits {get;set;}
    public long Oldest {get;set;}
    public long MaxAge {get;set;}
    public long Collected {get;set;}
    public long OwnLoads {get;set;}
    public long Early {get;set;}
    public long Constrained {get;set;}
    public long AvoidedRepeat {get;set;}
    public long ChangedPrice {get;set;}
    public long NewEvidence {get;set;}
    public long Retested {get;set;}
    public long Unchanged {get;set;}
    public long Promoted {get;set;}
    public long Rotations {get;set;}
    public long JointLots {get;set;}
    public long Delayed {get;set;}
}

internal sealed class EnterpriseMemory
{
    public EnterpriseStats Stats {get;init;}=new();
    public List<OperationEvent> Examples {get;init;}=[];
    public List<Stall> Stalls {get;init;}=[];
    public List<SupplyForecast> Supply {get;init;}=[];
    public List<MarketEvidence> Evidence {get;init;}=[];
    public long ProgressAt {get;set;}=-1;
    public long CheckAt {get;set;}
    public long Since {get;set;}
    public long LastTick {get;set;}=-1;
    public long LastDecision {get;set;}
    public long LastRetail {get;set;}
    public string Reason {get;set;}="";
    public string Goal {get;set;}="";
    public string PickupDelay {get;set;}="";
    public bool Reviewing {get;set;}
    public bool Trying {get;set;}
    public bool Valid() => Examples.Count<=24 && Stalls.Count<=8 && Stalls.All(x=>x.Rejected.Length<=6) &&
        Evidence.Count<=32 && Evidence.All(x=>x.Valid()) && Evidence.DistinctBy(x=>x.Item).Count()==Evidence.Count &&
        Supply.Count<=24 && Supply.All(x=>x.Kits>=0 && x.Lead>=0 && x.Cycle>0) &&
        ProgressAt>=-1 && LastTick>=-1 && CheckAt>=0 && Since>=0 && Stats.Recovered<=Stats.Episodes;

    internal void Note(long tick,string name,string item,long quantity,long age,string detail="")
    {
        if (Examples.Count(x=>x.Event==name)<3)
            BusinessMemory.Keep(Examples,new(tick,name,item,quantity,age,detail),24);
    }

    // Движение и повторное предложение сами по себе не являются прогрессом.
    // Момент получения следует из исчезновения оплаченных единиц на выдаче.
    internal void Observe(ControllerObservation o,BusinessMemory memory)
    {
        if (LastTick>=o.Tick) return;
        LastTick=o.Tick;
        if (!o.Participant.Busy) Stats.Idle++;
        long pending=0,units=0,age=0;
        if (o.Retail is {} m)
            foreach (var r in m.Waiting)
            {
                if (r.Buyer!=o.Participant.Id.Value || r.Remaining<=0) continue;
                pending++;
                age=Math.Max(age,o.Tick-r.Tick);
                units+=r.Remaining;
            }
        long collected=Math.Max(0,Stats.PendingUnits-units);
        if (collected>0)
        {
            Stats.Collected+=collected;
            Note(o.Tick,"Collected","",collected,Stats.Oldest);
        }
        Stats.Pending=pending;
        Stats.PendingUnits=units;
        Stats.Oldest=age;
        Stats.MaxAge=Math.Max(Stats.MaxAge,age);
        if (pending==0) PickupDelay="";
        else if (o.Participant.Busy) PickupDelay="InTransitOrBusy";
        if (ProgressAt<0 || o.Enterprises.Length==0 || collected>0 ||
            o.Economics is {Receipts.IsDefaultOrEmpty:false} ||
            Changed(memory,o.Tick))
        {
            if (Trying)
            {
                Stats.Recovered++;
                Note(o.Tick,"Progress",Goal,1,o.Tick-ProgressAt,Reason);
            }
            ProgressAt=o.Tick;
            Trying=false;
            Reviewing=false;
            CheckAt=0;
            Since=0;
            return;
        }
        Since=o.Tick-ProgressAt;
        Stats.Longest=Math.Max(Stats.Longest,Since);
    }

    private static bool Changed(BusinessMemory memory,long tick)
    {
        foreach (var row in memory.History)
            if (row.LastDelivery==tick || row.LastReceipt==tick) return true;
        foreach (var p in memory.Processes)
            if (p.Changed==tick && p.Key.StartsWith("line:",StringComparison.Ordinal)) return true;
        return false;
    }

    internal void Begin(Business b)
    {
        Reviewing=false;
        if (b.Lines.Length==0 || b.Tick<CheckAt) return;
        long horizon=Math.Max(b.CrisisTicks,b.Lines.Max(l=>Flow.Remaining(l)+Flow.Cycle(l)));
        if (Since<horizon) return;
        if (CheckAt==0) Stats.Episodes++;
        Stats.Reviews++;
        Reviewing=true;
        CheckAt=b.Tick+horizon;
        b.Memory.StrategyAt=0;
        b.Memory.Trade!.NextRestock=0;
        // Не сбрасываем запрет маршрута, подписанные договоры или отрицательный опыт.
        if (b.Recovery?.Deferred is {} old && old.Due<b.Tick) b.Recovery.Deferred=null;
    }

    internal void Record(Business b,Intent plan,int candidates,IEnumerable<string> refusals)
    {
        LastDecision=b.Tick;
        var d=plan.Details;
        Goal=plan.Goal;
        bool idle=plan.Steps.Length==0;
        Reason=idle && b.O.OwnDeliveryContracts.Any(x=>x.ClosedTick==null)?"ContractPending":
            idle && Stats.Pending>0?PickupDelay:idle && b.Memory.Failures.Any(x=>x.Until>b.Tick)?"RetryLater":d.Constraint;
        if (!Reviewing || b.Lines.MaxBy(x=>x.Stalled) is not {} line) return;
        Reviewing=false;
        if (idle) Stats.Waiting++;
        if (Stats.Pending>0 || line.Full && line.Buyers>0 || Reason is "RetryLater" or "BlockedPlan") Stats.Blocked++;
        Trying|=!idle;
        BusinessMemory.Keep(Stalls,new(b.Tick,Since,Reason,line.Blocker,line.Product,
            Business.Free(line.Output,line.Product),b.Room(line.Output,line.Product),
            b.O.OwnDeliveryContracts.Count(x=>x.ClosedTick==null)+(int)Stats.Pending,
            candidates,[..refusals.Take(6)],plan.Goal),8);
    }

    internal void Forecast(Business b,Line l,string item,long stock,long deadline,long lead,long incoming,long target)
    {
        long kits=l.Recipe.Ingredients.Min(x=>Business.Free(l.Input,x.ItemId)/x.Quantity);
        long other=b.O.Inventories.Where(i=>i.Id!=l.Input.Id).Sum(i=>Business.Free(i,item));
        long output=Flow.Remaining(l)+Flow.Cycle(l)*Math.Max(0,b.Room(l.Output,l.Product)/l.Recipe.OutputQuantity);
        Supply.RemoveAll(x=>x.Line==l.Workshop.Id && x.Item==item);
        BusinessMemory.Keep(Supply,new(b.Tick,l.Workshop.Id,item,stock,kits,Flow.Cycle(l),deadline,lead,incoming,
            other,b.Room(l.Input,item),output,target),24);
    }
}

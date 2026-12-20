using Simulation.Core;

namespace Agents.Algorithmic;

internal sealed record Outstanding(long Tick,long Due,string Product,long Expected,long Observed=0);
internal sealed record Outcome(long Tick,long At,long Expected,long Actual,long Error);
internal sealed record FirstAction(long Plant,long Workshop,string Product,string Goal,long Started,long ETA,
    long OriginalCash,int Vehicles,bool Supply);

internal sealed class PlannerStats
{
    public long Calls { get; set; }
    public long Conflicts { get; set; }
    public long Switched { get; set; }
    public long Continued { get; set; }
    public long Completed { get; set; }
    public long Cancelled { get; set; }
    public long Late { get; set; }
    public long FailedSupply { get; set; }
    public long Forecasts { get; set; }
    public long Errors { get; set; }
    public long AbsoluteError { get; set; }
    public Dictionary<string,long> Fallbacks { get; init; } = [];
    public Dictionary<string,long> Failures { get; init; } = [];
    public List<Outstanding> Pending { get; init; } = [];
    public List<Outcome> Outcomes { get; init; } = [];
    public FirstAction? Active { get; set; }
    public bool Accepted { get; set; }
    public PlanComparison? Last { get; set; }
    public long Dropped { get; set; }
    internal bool Valid() => Pending is {Count:<=16} && Outcomes is {Count:<=8} &&
        Fallbacks is {Count:<=32} && Failures is {Count:<=32} && Pending.All(x=>x!=null && x.Due>x.Tick) &&
        Switched<=Conflicts && Conflicts<=Calls && Completed+Cancelled<=Conflicts && (!Accepted || Active!=null);

    internal static void Count(Dictionary<string,long> values,string reason)
    {
        if (values.Count>=31 && !values.ContainsKey(reason)) reason="Other";
        values[reason]=values.GetValueOrDefault(reason)+1;
    }

    internal void Record(Business b,PlanComparison result)
    {
        Last=result;
        Conflicts++;
        if (result.Selected=="P0") { Count(Fallbacks,result.Reason); return; }
        bool supply=result.Selected=="P2";
        if (supply || result.Selected=="P3") Switched++;
        Active=new(result.Plant,result.Workshop,result.Item,result.Selected,b.Tick,
            supply?result.ExpectedArrival:result.Selected=="P3"?Flow.Remaining(b.Lines.First(x=>x.Workshop.Id==result.Workshop))
                :result.First.FirstArrival,b.Cash,b.O.Fleet?.Vehicles.Length??0,supply);
        Accepted=result.Selected=="P3";
        if (Pending.Count==16) Dropped++;
        BusinessMemory.Keep(Pending,new(b.Tick,b.Tick+result.Horizon,result.Item,result.Chosen.Gross),16);
    }

    internal void Observe(ControllerObservation o)
    {
        for (int i=Pending.Count-1;i>=0;i--)
        {
            var p=Pending[i];
            if (o.Economics is {Receipts.IsDefaultOrEmpty:false} money)
                foreach (var payment in money.Receipts)
                    if (payment.Item==p.Product) p=p with {Observed=p.Observed+payment.Minor};
            if (o.Tick<p.Due) { Pending[i]=p; continue; }
            long error=p.Observed-p.Expected;
            Forecasts++;
            if (error!=0) Errors++;
            AbsoluteError+=Math.Abs(error);
            BusinessMemory.Keep(Outcomes,new(p.Tick,o.Tick,p.Expected,p.Observed,error),8);
            Pending.RemoveAt(i);
        }
    }

    internal bool ValidStep(ControllerObservation o,GameAction step,long reserve)
    {
        if (Active is not {} a) return true;
        if (o.Account.AvailableMinor<Math.Min(a.OriginalCash,reserve) ||
            a.Vehicles!=(o.Fleet?.Vehicles.Length??0) || !o.Enterprises.Any(x=>x.Id.Value==a.Plant)) return false;
        if (!o.CapitalOffers.Any(x=>x.ItemId==a.Product && x.RemainingQuantity>0 &&
            (x.ExpiresAtTick==null || x.ExpiresAtTick>o.Tick) && (x.CutoffTick==null || x.CutoffTick>o.Tick))) return false;
        return step.Kind!=ActionKind.MoveTo || !a.Supply ||
            o.Resources.All(x=>x.Position!=step.Target || x.Stock>x.Reserved);
    }

    internal void Finish(long tick,string? reason=null)
    {
        if (Active is not {} active) return;
        if (reason==null)
        {
            Completed++;
            if (tick-active.Started>active.ETA) Late++;
        }
        else
        {
            Count(Failures,reason);
            Cancelled++;
            if (active.Supply) FailedSupply++;
        }
        Active=null;
        Accepted=false;
    }
}

using Simulation.Core;

namespace Agents.Algorithmic;

internal sealed record SupplyHistory(long Plant,string Item,long Started,long Forecast,long MeanTicks=0,
    long Delivered=0,long LastError=0,long Trips=0);
internal sealed record LineHistory(long Workshop,long Plant,long Changed,string Reason,long Input=0,
    long LastReceipt=0,long LastDelivery=0,long LastSale=0,long Attempts=0,long Recoveries=0,long Batches=0);

// Обновление по собственным наблюдениям. Платёж известен по товару, а не по цеху.
internal sealed partial class BusinessMemory
{
    public List<SupplyHistory> Supplies { get; init; } = [];
    public List<LineHistory> History { get; init; } = [];

    internal void Started(Intent choice,long tick)
    {
        if (choice.Goal is not ("Harvest" or "OwnSupply" or "CollectPaid" or "DeliverInput")) return;
        var d=choice.Details;
        int index=Supplies.FindIndex(x=>x.Plant==d.Plant && x.Item==d.Item);
        if (index<0) Keep(Supplies,new(d.Plant,d.Item,tick,d.Duration),Limit);
        else Supplies[index]=Supplies[index] with { Started=tick, Forecast=d.Duration };
    }

    private void ObserveLine(ControllerObservation o,EnterpriseView e,WorkshopView w)
    {
        int i=History.FindIndex(h=>h.Workshop==w.Id);
        long volume=o.Inventories.First(x=>x.Id==e.InputId).OccupiedVolume;
        if (i<0)
        {
            Keep(History,new(w.Id,e.Id.Value,o.Tick,w.ReasonCode,volume,Batches:w.CompletedBatches),Limit);
            return;
        }
        var h=History[i];
        bool completion=w.CompletedBatches>h.Batches;
        bool receipt=volume>h.Input;
        bool changed=w.ReasonCode!=h.Reason;
        bool sale=o.Economics is {Receipts.IsDefaultOrEmpty:false} money &&
            money.Receipts.Any(p=>p.Item==o.Map.Recipes.First(r=>r.Id==w.RecipeId).OutputItem);
        if (!completion && !changed && !sale && volume==h.Input) return;
        History[i]=h with {
            Changed=changed?o.Tick:h.Changed, Reason=w.ReasonCode, Input=volume,
            LastReceipt=receipt?o.Tick:h.LastReceipt, LastSale=sale?o.Tick:h.LastSale,
            Batches=w.CompletedBatches, Attempts=completion?0:h.Attempts,
            Recoveries=h.Recoveries+(completion && h.Attempts>0 ? 1:0) };
    }

    internal void Attempt(long workshop)
    {
        int i=History.FindIndex(x=>x.Workshop==workshop);
        if (i>=0) History[i]=History[i] with {Attempts=History[i].Attempts+1};
    }

    internal void Arrived(Intent plan,long tick)
    {
        if (plan.Steps[^1] is not {Kind:ActionKind.Transfer} step ||
            plan.Goal is not ("Harvest" or "OwnSupply" or "CollectPaid" or "DeliverInput")) return;
        int index=Supplies.FindIndex(x=>x.Plant==plan.Details.Plant && x.Item==step.ItemId);
        if (index<0) return;
        var h=Supplies[index];
        long elapsed=tick-h.Started;
        Supplies[index]=h with { Delivered=tick, Trips=h.Trips+1, LastError=elapsed-h.Forecast,
            MeanTicks=h.Trips==0 ? elapsed : (3*h.MeanTicks+elapsed)/4 };
    }
}

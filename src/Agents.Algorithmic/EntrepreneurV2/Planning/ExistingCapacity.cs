using Simulation.Core;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

internal sealed partial class PortfolioMemory
{
    // Оценка относится к цеху, а не только к рецепту, включённому на этом тике.
    // Мощность за 1000 тиков сопоставляем со спросом за тот же интервал.
    internal static string CapacityReason(long samples,long running,long starved,long full,bool same,
        bool profitable,long demand,long capacity,bool repeated)
    {
        if (samples<20) return "Commissioning";
        if (starved*2>=samples) return "SupplyFirst";
        if (full*2>=samples) return "SellFirst";
        if (!repeated) return "NoRepeat";
        if (!same && profitable && running*2>=samples) return "Parallel";
        if (running*2<samples || demand<=capacity) return "ReuseCapacity";
        return "Shortage";
    }

    private bool CapacityBlocked(Business b,RecipeDefinition target,long demand,long own)
    {
        long capacity=0;
        bool blocked=false;
        var outlook=b.Outlook(target.OutputItem);
        bool repeated=own>0 || b.Memory.Trade!.Find(target.OutputItem)?.Proven==true ||
            b.Forecast!.Windows.Any(x=>x.Item==target.OutputItem && x.Evidence>=2) ||
            b.Plan!.Observations.Count(x=>x.Item==target.OutputItem && (x.Bids>0 || x.PublicNeed>0))>=2;
        foreach (var l in b.Lines)
        {
            var building=b.O.Buildings.First(x=>x.Id.Value==l.Id);
            var type=b.O.BuildingTypes.First(x=>x.Id==building.TypeId);
            var recipes=type.Levels.Where(x=>x.Level<=building.Level).SelectMany(x=>x.UnlockedRecipes);
            if (!recipes.Contains(target.Id)) continue;
            var h=History.Find(x=>x.Id==l.Workshop.Id);
            bool same=l.Product==target.OutputItem;
            long margin=l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
            bool profitable=l.Paid>0 && margin>0;
            long ticks=GrowthMemory.AtLevel(b,target,building.Level).FullStaffTicks;
            long rate=1000*target.OutputQuantity/Math.Max(1,ticks);
            long lost=same ? 0 : Math.Max(0,margin)*Math.Min(l.Paid/l.Recipe.OutputQuantity,1000/Flow.Cycle(l));
            string reason=CapacityReason(h?.Samples??0,h?.Running??0,h?.Starved??0,h?.Full??0,
                same,profitable,demand,capacity+rate,repeated);
            if (reason!="Parallel") capacity+=rate;
            if (reason is not ("Parallel" or "Shortage") || same && l.Held>l.Paid+target.OutputQuantity) blocked=true;
            Report?.Invoke(new(b.Tick,b.Actor,"Capacity",blocked?"declined":"candidate",reason,l.Id,target.OutputItem,
                new {Current=l.Product,Target=target.Id,Capacity=capacity,Demand=demand,Own=own,Outside=outlook.Business,
                    Lost=lost,Same=same,Profitable=profitable,Repeated=repeated,History=h?.Reading()},true));
        }
        return blocked;
    }

    internal void FollowUp(Business b)
    {
        foreach (var line in b.Lines.DistinctBy(x=>x.Id))
        {
            var h=History.Find(x=>x.Id==line.Workshop.Id);
            bool consumed=b.Lines.Any(other=>other.Id!=line.Id && other.Recipe.Uses(line.Product) &&
                other.Workshop.CompletedBatches>0);
            string reason=line.Workshop.CompletedBatches==0 ?
                h is {Samples:>=20} ? "NoOutput" : "Commissioning" :
                line.Paid>0 ? "Paid" : consumed ? "InternalChain" :
                !line.Workshop.Enabled ? "Paused" : h is {Samples:>=20,Completed:0} ? "Dormant" : "NoReceipt";
            Report?.Invoke(new(b.Tick,b.Actor,"FollowUp","measured",reason,line.Id,line.Product,
                new {line.Workshop.CompletedBatches,line.Paid,line.Held,line.Blocker,
                    Automated=line.Plant.Delegation!=null,History=h?.Reading(),Cost=line.BatchCost,
                    Inputs=line.Input.OccupiedVolume,Service=line.Workshop.ServicePaidMinor},true));
        }
    }
}

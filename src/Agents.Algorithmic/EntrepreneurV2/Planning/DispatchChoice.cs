using Simulation.Core;

namespace Agents.Algorithmic;

internal static class DispatchChoice
{
    // Тот же допуск, что у F из E6.A2. Конкретный источник уже выбран из MissingInput.
    internal static bool Rule(Business b,Line l)
    {
        long q=Business.Free(l.Output,l.Product)+l.Recipe.OutputQuantity;
        return b.Bag.OccupiedVolume==0 && !l.Full && b.Cash>=b.Reserve+l.BatchCost && !b.Preparing(l)
            && q<=b.Room(b.Bag,l.Product) && l.Buyers>=q && b.Room(l.Output,l.Product)>=l.Recipe.OutputQuantity;
    }

    internal static bool Physical(PlanComparison plan) => plan is { First.Excluded:null,Second.Excluded:null }
        && plan.Second.Idle<plan.First.Idle && plan.Second.OwnerTicks<plan.First.OwnerTicks;

    internal static PlanComparison Compare(Business b,Line l,Intent haul,Intent input)
    {
        var c=OrderPlanner.Compare(b,haul,input,false,calibrated:true);
        if (c.Selected=="P0") return c;
        bool rule=Rule(b,l);
        // F применим, если доставка ускоряет запуск и не ставит видимую оплату под угрозу.
        bool safe=Physical(c) && c.Second.Contested==0 && c.Second.Minimum>=b.Reserve &&
            c.Second.Gross>=c.First.Gross && c.Second.Unsettled<=c.First.Unsettled;
        if (rule && safe) return c with {Selected="P2",Reason="SupplyAndSell"};
        if (!safe || c.Second.Downside<=c.First.Downside)
            return c with { Selected="P1",Reason=rule?"PaymentAtRisk":"KeepSale" };
        return c with {Selected="P2",Reason="HigherCoveredFlow"};
    }
}

internal sealed partial class Options
{
    private Choice[] Dispatch(Choice[] ranked,RecoveryState state)
    {
        if (state.Mode=="V2E6311") return ranked;
        var stats=b.Memory.Economy!.Stats;
        stats.Calls++;
        if (ranked.Length==0 || ranked[0].Plan is not {Goal:"HaulOutput"} haul) return ranked;
        var supply=choices.Where(x=>OrderPlanner.IsSupply(x.Plan,haul))
            .OrderByDescending(x=>x.Score).ThenBy(x=>x.Plan.Key,StringComparer.Ordinal).FirstOrDefault();
        var l=b.Lines.FirstOrDefault(x=>x.Id==haul.Details.Plant && x.Product==haul.Details.Item);
        if (supply==null || l==null) return ranked;
        if (state.Mode=="V2F6311")
        {
            stats.Conflicts++;
            if (!DispatchChoice.Rule(b,l)) return ranked;
            stats.Switched++;
        }
        else
        {
            Measure?.Invoke("conflict",true);
            var comparison=DispatchChoice.Compare(b,l,haul,supply.Plan);
            stats.Record(b,comparison);
            Measure?.Invoke("conflict",false);
            if (comparison.Selected!="P2") return ranked;
        }
        return [supply,..ranked.Where(x=>x!=supply).Take(3)];
    }
}

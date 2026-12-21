namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Один обеспеченный запрос на владельца. Старые сигналы и автозаказы не занимают этот резерв.
    private const string NeedHold="retail-request";
    private const int MaxNeedAge=600;

    private void FundedDemand(ActorState actor, GameAction a)
    {
        if (a.Quantity==0)
        {
            if (_needs.GetValueOrDefault((actor.Id,a.ItemId)) is {UntilTick:>0} n)
                ReleaseDemand(n,"DemandCancelled");
            return;
        }
        if (a.Enabled || a.StockTarget!=null || a.NeedUntilTick<=Tick || a.NeedUntilTick-Tick>MaxNeedAge ||
            _needs.ContainsKey((actor.Id,a.ItemId)) || _economy.Accounts[actor.Account].Holds.ContainsKey(NeedHold) ||
            _enterprises.Values.Any(e=>e.Definition.OwnerId==actor.Id && e.SupplyPlans.Any(x=>x.ItemId==a.ItemId)))
            throw new RuleViolation("InvalidFundedDemand");

        var need=new Need(actor.Id,a.ItemId,a.Quantity,a.MaximumPriceMinor,a.WageMinor,false);
        var quote=CurrentNeed(need);
        if (quote.Quantity==0 || quote.Funded<quote.Quantity) throw new RuleViolation("UnfundedDemand");
        long amount=quote.Quantity*need.Ceiling;
        var tx=_economy.Begin(Tick);
        tx.HoldMoney(actor.Account,NeedHold,amount);
        tx.Commit();
        _needs.Add((actor.Id,need.Item),need with {UntilTick=a.NeedUntilTick,ReservedUnits=quote.Quantity});
        Emit("DemandChanged",actor.Id,item:need.Item,quantity:quote.Quantity,money:need.Ceiling);
        Emit("DemandFunded",actor.Id,item:need.Item,quantity:quote.Quantity,money:amount);
    }

    private void ReleaseDemand(Need n,string reason)
    {
        var tx=_economy.Begin(Tick);
        tx.ReleaseMoney(_actors[n.Buyer].Account,NeedHold);
        tx.Commit();
        _needs.Remove((n.Buyer,n.Item));
        Emit(reason,n.Buyer,item:n.Item,quantity:n.ReservedUnits,money:n.ReservedUnits*n.Ceiling);
    }

    private void ReviewFundedDemand()
    {
        if (!_needs.Values.Any(n=>n.UntilTick>0)) return;
        foreach (var n in SortedNeeds().Where(n=>n.UntilTick>0).ToArray())
            if (Tick>=n.UntilTick) ReleaseDemand(n,"DemandExpired");
            else if (Tick%10==0 && (CurrentNeed(n).Quantity==0 ||
                _enterprises.Values.Any(e=>e.Definition.OwnerId==n.Buyer && e.SupplyPlans.Any(x=>x.ItemId==n.Item))))
                ReleaseDemand(n,"DemandCancelled");
    }
}

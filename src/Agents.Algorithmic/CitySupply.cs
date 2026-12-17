using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    internal static long CityBuffer(ContinuousSupplyRules rules,long delay,long cycle,long parallel)
    {
        if (rules.TargetBatches > 0) return rules.TargetBatches;
        long speed = Math.Max(1,cycle);
        return Math.Clamp((delay*parallel + speed-1)/speed + rules.SafetyBatches,2,12);
    }

    // Сопоставляем цену сырья с работой владельца и с выручкой от выпуска.
    // Зарплата, обслуживание линии и резерв на следующий рейс важнее покупки.
    internal static long ReorderCeiling(long units,long gross,long processing,long ownerRate,long personalUnit,long ceiling)
    {
        if (units <= 0 || gross <= processing || ownerRate <= 0 || ceiling <= 0) return 0;
        long net = (gross-processing)/units;
        long margin = Math.Max(ownerRate,net/5);
        return Math.Clamp(Math.Min(personalUnit,net-margin),0,ceiling);
    }

    private Candidate? LocalStandingOrder(ControllerObservation o, EnterpriseView e, RecipeDefinition recipe,
        long manualUnit,long cost,long demand,long funds,ContinuousSupplyRules rules)
    {
        if (!_state.Settings.TradeEnabled || o.Retail == null && !_state.Settings.FutureContractsEnabled || !rules.LocalOrders ||
            recipe.Ingredients.Length != 1 || e.CompletedBatches < 3 || !e.Enabled || e.RecipeId != recipe.Id ||
            !o.TradingParticipants.Contains(Actor) || e.SupplyPlans.IsDefault) return null;
        var raw = recipe.Ingredients[0];
        var old = e.SupplyPlans.FirstOrDefault(p => p.ItemId == raw.ItemId);
        bool assigned = o.OwnLogistics.Any(l => l.EnterpriseId == e.Id && l.InboundEnabled && l.CompletedTrips > 0 &&
            l.Queue.Any(j => j.Enabled && j.Destination == e.InputId && j.ItemId == raw.ItemId));
        bool paused = assigned || o.TradingParticipants.Length < 2 || demand <= Free(Inventory(o,e.OutputId),recipe.OutputItem)
            || _state.Business?.Goal == "Expansion" && funds >= _state.Business.Saving;
        if (old is not null)
        {
            if (paused)
                return One("StopReorder",raw.ItemId,1,new(ActionKind.SetSupplyPolicy,Enterprise:e.Id,ItemId:raw.ItemId,Enabled:false));
            return null;
        }
        if (paused || _state.Business is not { Trips:>=2 } || funds < 2*cost || o.Unemployed == o.Population) return null;
        long price = o.CapitalOffers.Where(a => a.ItemId == recipe.OutputItem && a.RemainingQuantity>0)
            .Select(a => a.UnitPriceMinor).DefaultIfEmpty(0).Max();
        long proceeds = Math.Min(price,BasePrice(o,recipe.OutputItem))*recipe.OutputQuantity;
        // Когда есть покупатели ещё хотя бы на две партии, привезённое
        // параллельно сырьё позволяет дополнительно загрузить стоящую линию.
        // Личная добыча при этом продолжается. Иначе сравниваем со своим рейсом.
        long saved = manualUnit;
        if (demand >= recipe.OutputQuantity*2 && Free(Inventory(o,e.InputId),raw.ItemId) < raw.Quantity)
            saved = Math.Max(saved,(proceeds-cost)/raw.Quantity);
        long ceiling = ReorderCeiling(raw.Quantity,proceeds,cost,_state.Settings.BaseWageMinor,saved,BuyLimit(o,raw.ItemId));
        if (ceiling < BasePrice(o,raw.ItemId) || funds < cost + raw.Quantity*ceiling ||
            o.BuyOffers.Any(b => b.Buyer == Actor && b.Status == "Open" && b.DestinationInventory == e.InputId &&
                b.ItemId == raw.ItemId)) return null;
        if (o.OwnDeliveryContracts.Any(c => c.Buyer == Actor && c.ItemId == raw.ItemId && c.UnfulfilledQuantity > 0 &&
            c.ClosedTick is { } closed && o.Tick - closed < o.DeliveryRules.ContractTtlTicks)) return null;
        return One("AutomaticSupply",raw.ItemId,1,new(ActionKind.SetSupplyPolicy,Enterprise:e.Id,ItemId:raw.ItemId,
            Enabled:true,Supply:new(rules.TargetBatches,ceiling,OperatingReserve(o))));
    }

    private Candidate? SupplyNeighbour(ControllerObservation o, EnterpriseView e, RecipeDefinition recipe, long funds)
    {
        if (!_state.Settings.TradeEnabled || !_state.Settings.FutureContractsEnabled || !o.TradingParticipants.Contains(Actor)
            || e.CompletedBatches < 2 || funds <= 0 || HasObligations(o) || Carrier(o).OccupiedVolume > 0) return null;
        var input = Inventory(o,e.InputId);
        var output = Inventory(o,e.OutputId);
        if (Free(output,recipe.OutputItem) >= Carrier(o).Capacity / Volume(o,recipe.OutputItem)) return null;
        foreach (var bid in o.BuyOffers.Where(b => b.Status == "Open" && b.Buyer != Actor && CanTradeWith(o,b.Buyer) &&
            b.ItemId != recipe.OutputItem && b.RemainingQuantity > 0 && b.ExpiresAtTick > o.Tick &&
            b.UnitPriceMinor >= BasePrice(o,b.ItemId)).OrderBy(b => b.ExpiresAtTick).ThenBy(b => b.Id))
        {
            // Не изымаем запас, купленный под расширение или активную линию.
            if (recipe.Uses(bid.ItemId) || !o.Resources.Any(site => site.ItemId == bid.ItemId && site.Stock > site.Reserved)
                || Free(input,bid.ItemId) > 0) continue;
            long q = Math.Min(bid.RemainingQuantity,Carrier(o).Capacity/Volume(o,bid.ItemId));
            if (q <= 0 || q*bid.UnitPriceMinor*o.DeliveryRules.FineBasisPoints/10000 > funds) continue;
            var plan = Fetch(o,bid.ItemId,q,out var end);
            if (plan is null || Distance(o.Map,end,bid.Position) < 0) continue;
            Move(plan,end,bid.Position);
            long time = PlanTicks(o,plan) + o.Map.TradeWindowTicks + 2*HandlingTicks(o,q*Volume(o,bid.ItemId));
            if (time >= o.DeliveryRules.ContractTtlTicks) continue;
            long alternative = _state.Settings.BaseWageMinor;
            if (_state.Business is { Trips:>0, OwnerTicks:>0 } history &&
                recipe.Ingredients.Any(p => Free(input,p.ItemId) < p.Quantity))
            {
                long gross = BasePrice(o,recipe.OutputItem)*recipe.OutputQuantity;
                long operating = gross - recipe.EnergyPerBatchMinor - WorkshopRules.Payroll(o.Economics?.Workshops,alternative,recipe.RequiredStaff*recipe.FullStaffTicks);
                alternative = Math.Max(alternative,operating*history.Trips/history.OwnerTicks);
            }
            if (q*bid.UnitPriceMinor <= time*alternative) continue;
            return One("AcceptDelivery",bid.ItemId,1,new(ActionKind.AcceptDeliveryQuantity,
                BuyOfferId:bid.Id,OfferWindow:bid.Window,Quantity:q));
        }
        return null;
    }
}

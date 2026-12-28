namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private ContinuousSupplyRules? ContinuousSupply => EconomyRules.EnterpriseSupply?.Continuous;

    private void SetSupplyPolicy(ActorState actor, CommandEnvelope command)
    {
        var action = command.Action;
        if (action.Mandate is {} mandate)
        {
            SetDelegation(actor, command, mandate);
            return;
        }
        if (ContinuousSupply is not { LocalOrders: true } ||
            !_enterprises.TryGetValue(action.Enterprise.Value, out var enterprise) ||
            enterprise.Definition.OwnerId != actor.Id || Demolished(action.Enterprise.Value))
            throw new RuleViolation("NotAvailable");
        var old = enterprise.SupplyPlans.FirstOrDefault(p => p.ItemId == action.ItemId);
        if (action.Enabled)
        {
            RequireUncommitted(actor.Id,action.ItemId);
            RequireTradingAccess(actor.Id);
            if (DemolitionInventory(enterprise.Input)) throw new RuleViolation("PreparingDemolition");
            if (!ProductionUses(enterprise, action.ItemId)) throw new RuleViolation("IncompatibleRecipe");
            if (action.Supply?.ValidFor(ForecastSupply)!=true) throw new RuleViolation("InvalidSupplyPolicy");
            if (old?.Policy == action.Supply) return;
        }
        else if (old is null) throw new RuleViolation("NotAvailable");
        if (old is not null)
        {
            WithdrawUnassigned(old);
            enterprise.SupplyPlans = enterprise.SupplyPlans.Remove(old);
        }
        if (action.Enabled && _needs.GetValueOrDefault((actor.Id,action.ItemId)) is {UntilTick:>0} request)
            ReleaseDemand(request,"DemandCancelled");
        if (action.Enabled)
            enterprise.SupplyPlans = [.. enterprise.SupplyPlans.Add(new(action.ItemId, action.Supply!))
                .OrderBy(p => p.ItemId, StringComparer.Ordinal)];
        Emit("SupplyPolicySet", actor.Id, action.Enterprise.Value, action.ItemId,
            reason: action.Enabled ? "Enabled" : "UserPaused", command: command.CommandId);
    }

    // Договоры остаются обязательными. Снимаем только остаток заявки и нераспределённые залоги.
    private void WithdrawUnassigned(SupplyPlan plan)
    {
        if (plan.OfferId == 0 || _buyOffers[plan.OfferId] is not { View.Status: "Open" } offer) return;
        CloseBuyOffer(offer, "Cancelled");
        Emit("BuyOfferCancelled", offer.View.Buyer.Value, offer.View.Id);
    }

    private void StopCancelledPlan(BuyOfferView offer)
    {
        if (ContinuousSupply is null) return;
        var enterprise = _enterprises.Values.FirstOrDefault(e => e.Input == offer.DestinationInventory.Value);
        if (enterprise?.SupplyPlans.FirstOrDefault(p => p.OfferId == offer.Id) is not { } plan) return;
        enterprise.SupplyPlans = enterprise.SupplyPlans.Remove(plan);
        Emit("SupplyPolicySet", offer.Buyer.Value, enterprise.Definition.Id, plan.ItemId, reason: "UserPaused");
    }

    private void ValidateSupplyPlans()
    {
        foreach (var e in _enterprises.Values)
        {
            if (e.Delegation is {} work) ValidateDelegation(e, work);
            if (e.SupplyPlans.IsEmpty) continue;
            if (ContinuousSupply is not { LocalOrders: true } || Demolished(e.Definition.Id))
                throw new InvalidOperationException("Unexpected supply plan");
            string? last = null;
            foreach (var plan in e.SupplyPlans)
            {
                if (plan.Policy?.ValidFor(ForecastSupply)!=true || !ProductionUses(e, plan.ItemId) ||
                    string.CompareOrdinal(last, plan.ItemId) >= 0 ||
                    plan.OfferId != 0 && (!_buyOffers.TryGetValue(plan.OfferId, out var offer) ||
                        offer.View.Buyer.Value != e.Definition.OwnerId || offer.View.DestinationInventory.Value != e.Input ||
                        offer.View.ItemId != plan.ItemId || offer.View.UnitPriceMinor != plan.Policy.CeilingMinor))
                    throw new InvalidOperationException("Invalid supply plan");
                last = plan.ItemId;
            }
        }
    }

    private void AdvanceSupplyPlans()
    {
        if (ContinuousSupply is not { LocalOrders: true } rules) return;
        // Порядок важен, когда один остаток денег обеспечивает несколько цехов.
        foreach (var e in _enterprises.Values.Where(e => !e.SupplyPlans.IsEmpty).OrderBy(e => e.Definition.Id))
        {
            var owner = _actors[e.Definition.OwnerId];
            bool closed = DemolitionInventory(e.Input) || !HasTradingAccess(new(owner.Id));
            bool raise = ProductionUnits().Any(u => u.Definition.OwnerId == owner.Id && u.Group.PendingWage > u.Group.Wage);
            foreach (var plan in e.SupplyPlans)
            {
                bool removed = closed || !ProductionUses(e, plan.ItemId);
                if (removed || !UnitsFor(e.Definition.Id).Any(u => u.Enabled && u.Recipe.Uses(plan.ItemId)) ||
                    PreparingDevelopment(e.Definition.Id) || Storage is not null && HasOverflow(e.Input))
                {
                    WithdrawUnassigned(plan);
                    if (removed)
                    {
                        e.SupplyPlans = e.SupplyPlans.Remove(plan);
                        Emit("SupplyPolicySet", owner.Id, e.Definition.Id, plan.ItemId, reason: "NotAvailable");
                    }
                    else if (plan.OfferId != 0) e.SupplyPlans = e.SupplyPlans.Replace(plan, plan with { OfferId = 0 });
                    continue;
                }
                if (Tick % rules.ReviewTicks != 0 && !(raise && plan.OfferId != 0)) continue;
                if (EconomyRules.FreeTrade)
                {
                    if (ShopDemand(owner,e,plan,rules) is {} demand) PurchaseFor(demand);
                }
                else PublishReplenishment(owner, e, plan, rules, raise);
            }
        }
    }

    private void PublishReplenishment(ActorState actor, EnterpriseState e, SupplyPlan plan,
        ContinuousSupplyRules rules, bool raise)
    {
        var policy = plan.Policy;
        var item = plan.ItemId;
        // Срок предыдущего выполненного договора известен покупателю. До первой сделки
        // оставляем запас на один интервал проверки, без предсказания решения продавца.
        var last = _deliveryContracts.LastOrDefault(d => d.DestinationInventory?.Value == e.Input &&
            d.ItemId == item && d.Status == "Fulfilled");
        long lead = last?.ClosedTick is { } finished ? finished - last.CreatedTick : rules.ReviewTicks;
        var stock = EstimateSupply(e, item, policy.TargetBatches, lead, rules, plan.OfferId);
        long floor = Math.Max(policy.ReserveMinor, ProductionReserve(actor.Id));
        if (plan.OfferId != 0)
        {
            var offer = _buyOffers[plan.OfferId];
            if (offer.View.Status == "Open")
            {
                // Уже поданные ответы поставщиков обрабатывает общее окно распределения.
                if (offer.Requests.Count != 0 || stock.Deficit >= offer.View.RemainingQuantity &&
                    (!raise || _economy.Accounts[actor.Account].Available >= floor)) return;
                WithdrawUnassigned(plan);
            }
            e.SupplyPlans = e.SupplyPlans.Replace(plan, plan with { OfferId = 0 });
            plan = plan with { OfferId = 0 };
        }
        if (!stock.Reorder || stock.Deficit <= 0) return;
        // Закрытие старой заявки заменяет запись счёта при освобождении резерва.
        long spendable = Math.Max(0, _economy.Accounts[actor.Account].Available - floor);
        long quantity = Math.Min(stock.Deficit, spendable / policy.CeilingMinor);
        if (quantity <= 0) return;
        var action = new GameAction(ActionKind.CreateBuyOffer, ItemId: item, Quantity: quantity,
            Destination: new(e.Input), UnitPriceMinor: policy.CeilingMinor);
        long offerId = PublishBuyOffer(actor, action, null);
        e.SupplyPlans = e.SupplyPlans.Replace(plan, plan with { OfferId = offerId });
        Emit("SupplyReordered", actor.Id, offerId, item, quantity, checked(quantity * policy.CeilingMinor));
    }

    // Все цеха владельца платят с одного счёта. Оставляем стоимость одной штатной партии
    // на каждую включённую линию, включая объявленные повышения и обещанные ставки.
    private long ProductionReserve(long owner)
    {
        Int128 cost = 0;
        foreach (var unit in ProductionUnits())
        {
            if (unit.Definition.OwnerId != owner || !unit.Enabled && unit.Batch is null) continue;
            var recipe = unit.Recipe;
            long wage = Math.Max(unit.Batch?.Terms?.WageMinor ?? unit.Group.Wage,
                unit.Group.PendingWage ?? unit.Group.Wage);
            if (EconomyRules.Workshops?.CyclePercent is not null)
            {
                cost += ((Int128)recipe.RequiredStaff * EconomyRules.Workshops.Rate100(wage) * EconomyRules.Workshops.BatchTicks(recipe, unit.Definition.Level, unit.Completed) + 99) / 100
                    + recipe.EnergyPerBatchMinor;
                continue;
            }
            cost += ((Int128)recipe.RequiredStaff * wage + EconomyRules.Workshops!.ServiceMinorPerFullTick)
                * recipe.FullStaffTicks;
        }
        return (long)Int128.Min(long.MaxValue, cost);
    }

    private readonly record struct SupplyEstimate(bool Reorder, long Deficit, long CoverageTicks, long Batch);

    // Свободные единицы и уже направленный товар считаются по одному разу, в том числе
    // при частичной приёмке. Место для других компонентов и зарплату нельзя потратить дважды.
    private StockForecast ForecastFor(EnterpriseState e, EnterpriseState line, long ticks, long lead,
        ContinuousSupplyRules rules, int target, EnterpriseMandate? mandate)
    {
        var r=line.Recipe;
        var output=_economy.Inventories[e.Output];
        long room=(output.Capacity-output.Occupied(_items)-output.Incoming)/_items[r.OutputItem].UnitVolume/r.OutputQuantity;
        var input=_economy.Inventories[e.Input];
        room=Math.Min(room,input.Capacity/r.Ingredients.Sum(i=>i.Quantity*_items[i.ItemId].UnitVolume));
        if (room<=0 || line.Reason=="NoMoney" || (line.Group.PendingWage??line.Group.Wage)<=0) return default;
        if (target>0) return new(0,room,Math.Min(target,1+(lead+rules.ReviewTicks-1)/ticks+rules.SafetyBatches),Math.Min(target,room));
        if (mandate?.Target is {} goal && goal.Recipe==r.Id && goal.Until>Tick)
            return new(goal.Until-Tick,room,Math.Min(room,goal.Reorder),Math.Min(room,goal.Batches));

        long owner=e.Definition.OwnerId;
        long unsold=output.Free(r.OutputItem);
        long ordered=_deliveryContracts.Where(c=>c.Supplier.Value==owner && c.ItemId==r.OutputItem &&
            c.ClosedTick==null && c.DeadlineTick>Tick+ticks).Sum(c=>Math.Min(c.UnprovidedQuantity,
                (c.DeadlineTick-Tick)/ticks*r.OutputQuantity));
        long sales=0;
        foreach (var shelf in _shelves.Values)
        {
            var b=_buildings[shelf.Shop];
            if (b.Owner!=owner || shelf.Item!=r.OutputItem) continue;
            unsold+=_economy.Inventories[b.Input].Free(r.OutputItem);
            var paid=_sold.GetValueOrDefault((b.Id,r.OutputItem));
            if (shelf.Open) sales+=paid.Units*250/Math.Max(120,Tick+1-paid.Since);
        }
        // При отсутствии прогноза владельца ориентируемся на оборот полок
        // и срок подвоза. Само предложение опта не является обязательством.
        long due=Math.Max(0,ordered-unsold);
        long demand=Math.Max(0,Math.Max(sales,((lead+rules.ReviewTicks)/ticks+1)*r.OutputQuantity)-unsold);
        long evidence=mandate is {Planned:true} ? (demand+r.OutputQuantity-1)/r.OutputQuantity : room;
        return StockForecast.Calculate(ticks,lead,rules.ReviewTicks,mandate?.Stock??StockMode.Standard,
            evidence,room,long.MaxValue,(due+r.OutputQuantity-1)/r.OutputQuantity,safety:rules.SafetyBatches);
    }

    private SupplyEstimate EstimateSupply(EnterpriseState e, string item, int target, long lead,
        ContinuousSupplyRules rules, long ignoreOffer = 0, StockTarget? stockTarget = null, EnterpriseMandate? mandate = null)
    {
        var inventory = _economy.Inventories[e.Input];
        long available = inventory.Free(item);
        Int128 inbound = IncomingIngredient(e.Input, item), plannedVolume = 0;
        foreach (var transfer in _transfers.Values)
            if (transfer.Destination == e.Input && transfer.ItemId == item && transfer.Kind != "Delivery")
                inbound += transfer.Remaining;
        foreach (var d in _deliveryContracts)
            if (d.ClosedTick is null && d.DestinationInventory?.Value == e.Input)
            {
                if (d.ItemId == item) inbound += d.RemainingQuantity;
                if (d.CapacityForecast) plannedVolume += (Int128)d.RemainingQuantity * _items[d.ItemId].UnitVolume;
            }
        foreach (var o in _serviceOrders.Values)
        {
            var terms = o.Quote.Terms;
            if (!o.Active || terms.ContractId != 0 || terms.Destination.Value != e.Input) continue;
            long left = SourceRemaining(o) + (_serviceRuns.GetValueOrDefault(o.Id)?.Cargo ?? 0);
            if (terms.ItemId == item) inbound += left;
            plannedVolume += (Int128)left * _items[terms.ItemId].UnitVolume;
        }
        foreach (var order in _buyOffers.Values)
        {
            var o = order.View;
            if (o.Id == ignoreOffer || o.Status != "Open" || o.DestinationInventory.Value != e.Input) continue;
            if (o.ItemId == item) inbound += o.RemainingQuantity;
            plannedVolume += (Int128)o.RemainingQuantity * _items[o.ItemId].UnitVolume;
        }

        Int128 desired = 0, trigger = 0, batch = 0;
        long shortest = long.MaxValue;
        foreach (var unit in UnitsFor(e.Definition.Id))
        {
            if (!unit.Enabled || !unit.Recipe.Uses(item)) continue;
            var recipe = unit.Recipe;
            long units = recipe.Ingredients.Single(i => i.ItemId == item).Quantity;
            int rate = EconomyRules.Workshops!.Productivity(unit.Group.Headcount, recipe);
            // При отсутствии бригады ориентируемся на штатную, а не на нулевую скорость.
            long ticks = (long)Int128.Min(long.MaxValue, ((Int128)EconomyRules.Workshops.BatchTicks(recipe, unit.Definition.Level, unit.Completed) * 100 - 1) / (rate > 0 ? rate : 100) + 1);
            long duringTransit = (lead + rules.ReviewTicks - 1) / ticks + 1;
            if (PlansSeries(mandate))
            {
                var forecast=ForecastFor(e,unit,ticks,lead,rules,target,mandate);
                desired+=(Int128)forecast.Target*units;
                trigger+=(Int128)forecast.Reorder*units;
                batch+=units;
                shortest=Math.Min(shortest,ticks);
                continue;
            }
            long limit = ForecastSupply ? long.MaxValue : 12;
            long threshold = Math.Min(limit, duringTransit + rules.SafetyBatches);
            long batches = target == 0 ? Math.Min(limit, threshold + 1) : target;
            desired += (Int128)batches * units;
            trigger += (Int128)Math.Min(batches, threshold) * units;
            batch += units;
            shortest = Math.Min(shortest, ticks);
        }
        if (batch == 0) return default;
        if (stockTarget is { } manual)
        {
            desired = manual.Units;
            trigger = manual.ReorderAt + 1;
        }
        long free = (long)Int128.Max(0, inventory.Capacity - inventory.Occupied(_items) - inventory.Incoming - plannedVolume);
        long room = ProductionInputRoom(e.Input, item, free) / _items[item].UnitVolume;
        long deficit = (long)Int128.Clamp(desired - available - inbound, 0, room);
        return new(available + inbound < trigger, deficit,
            (long)Int128.Min(long.MaxValue, (Int128)available * shortest / batch), (long)Int128.Min(long.MaxValue, batch));
    }

    // План не изменяет мир. На этом же пути проверяются вакансия, зарплата и фактический выезд.
    private (LogisticsPlanData Plan, bool Urgent, long Slack) BufferedRoute(LogisticsState system, LogisticsJobView job,
        LogisticsPlanData plan, EnterpriseState receiver, ContinuousSupplyRules rules)
    {
        if (DemolitionInventory(receiver.Input) || PreparingDevelopment(receiver.Definition.Id))
            throw new RuleViolation("UserPaused");
        if (!UnitsFor(receiver.Definition.Id).Any(u => u.Enabled && u.Recipe.Uses(plan.ItemId)))
        {
            // До первого запуска сохраняем одну явную начальную загрузку, как в ручной доставке.
            if (job.LastServed == 0 && EconomyRules.Workshops?.CyclePercent is null) return (plan, false, long.MaxValue);
            throw new RuleViolation("UserPaused");
        }
        long volume = _items[plan.ItemId].UnitVolume;
        long handling = (plan.Quantity * volume - 1) / (MinimumFreightHandling(system) * system.MinimumCrew) + 1;
        var pickup = plan.Path[0];
        if (job.InboundSource.Value != 0) pickup = plan.Path[^1];
        var at = _economy.Inventories[system.VehicleId == 0 ? system.Source : system.Cargo].Position;
        long empty = FreightTravelTicks(system, _map.FindPath(at, pickup));
        long lead = checked(empty + plan.LegTicks + 2 * handling);
        int target = receiver.SupplyPlans.FirstOrDefault(p => p.ItemId == plan.ItemId)?.Policy.TargetBatches
            ?? rules.TargetBatches;
        var stock = EstimateSupply(receiver, plan.ItemId, target, lead, rules, stockTarget: job.StockTarget);
        if (!stock.Reorder || stock.Deficit <= 0) throw new RuleViolation("SupplyCovered");
        long quantity = Math.Min(plan.Quantity, stock.Deficit);
        bool urgent = stock.CoverageTicks <= lead;
        // Не задерживаем остатки простаивающей машины. У действующей копим груз до
        // порога, при угрозе остановки достаточно одной партии или свободного места.
        if (rules.DispatchLoadPercent > 0 && _equipment.Values.Any(m =>
            m.Storage == plan.GoodsSource && m is { Mode: EquipmentMode.Automatic, Batch: not null } &&
            m.Group.Headcount >= m.Characteristics.MinimumCrew && !EquipmentFull(m)))
        {
            long capacity = system.CargoCapacity / volume;
            long minimum = (long)(((Int128)capacity * rules.DispatchLoadPercent + 99) / 100);
            if (urgent) minimum = Math.Min(minimum, stock.Batch);
            if (quantity < Math.Min(stock.Deficit, minimum)) throw new RuleViolation("GroupingCargo");
        }
        var selected = plan with { Quantity = quantity };
        if (EconomyRules.Workshops?.CyclePercent is null) return (selected, urgent, long.MaxValue);
        // Один и тот же бюджет проверяется при найме и выезде. Если материал
        // критичен, сохраняем хотя бы средства на следующий шаг работы цеха.
        long reserve = urgent ? UnitsFor(receiver.Definition.Id).Where(u => u.Enabled)
            .Sum(u => NextWorkCost(u, Math.Max(ProductionMinimum(u), u.Group.Headcount))) : ProductionReserve(system.Owner);
        if (FreightCost(system, selected) > _economy.Accounts[_actors[system.Owner].Account].Available - reserve)
            throw new RuleViolation("NoMoney");
        return (selected, urgent, stock.CoverageTicks - lead);
    }
}

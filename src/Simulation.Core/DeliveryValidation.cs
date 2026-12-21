namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private readonly Dictionary<long,long> _capitalAllocations = [];

    private void ValidateDeliveryInvariants()
    {
        ValidateSupplyPlans();
        // Для сверки квот нужна сумма, без списков и повторного обхода для каждого заказа.
        var capitalSettled = _capitalAllocations;
        capitalSettled.Clear();
        var buyerContracts = new Dictionary<long,long>();
        foreach (var s in _settlements)
            capitalSettled[s.OfferId] = checked(capitalSettled.GetValueOrDefault(s.OfferId) + s.Accepted);
        foreach (var d in _deliveryContracts)
        {
            if (d.CapitalOfferId != 0)
                capitalSettled[d.CapitalOfferId] = checked(capitalSettled.GetValueOrDefault(d.CapitalOfferId) + d.Quantity);
            if (d.BuyOfferId != 0)
                buyerContracts[d.BuyOfferId] = checked(buyerContracts.GetValueOrDefault(d.BuyOfferId) + d.Quantity);
        }
        foreach (var state in _buyOffers.Values)
        {
            var o = state.View;
            if (o.Id < 1000 || !_actors.ContainsKey(o.Buyer.Value) || !_items.ContainsKey(o.ItemId) ||
                !_economy.Inventories.TryGetValue(o.DestinationInventory.Value, out var inventory) ||
                inventory.Owner != o.Buyer.Value || inventory.Position != o.Position ||
                !_buildings.Values.Any(b => b.Input == inventory.Id && b.Owner == o.Buyer.Value) ||
                o.Quantity <= 0 || o.UnitPriceMinor <= 0 || o.CreatedTick < 1 || o.CreatedTick > Tick ||
                o.ExpiresAtTick != checked(o.CreatedTick + Delivery.OfferTtlTicks) || o.Window < 1 ||
                o.RemainingQuantity < 0 || o.AllocatedQuantity < 0 || o.ReleasedQuantity < 0 ||
                checked(o.RemainingQuantity + o.AllocatedQuantity + o.ReleasedQuantity) != o.Quantity ||
                buyerContracts.GetValueOrDefault(o.Id) != o.AllocatedQuantity ||
                (o.Status == "Open" ? o.RemainingQuantity == 0 || o.ExpiresAtTick <= Tick || o.ReleasedQuantity != 0 :
                    o.Status is not ("Exhausted" or "Cancelled" or "Expired") || o.RemainingQuantity != 0 ||
                    state.Requests.Count > 0 || o.CutoffTick is not null ||
                    (o.Status == "Exhausted" ? o.AllocatedQuantity != o.Quantity : o.ReleasedQuantity == 0) ||
                    (o.Status == "Expired" && o.ExpiresAtTick > Tick)) ||
                (o.CutoffTick is { } cutoff && (cutoff <= Tick || cutoff > o.ExpiresAtTick || cutoff <= o.CreatedTick)) ||
                (state.Requests.Count > 0 && o.CutoffTick is null) ||
                _economy.Accounts[_actors[o.Buyer.Value].Account].Holds.GetValueOrDefault(state.BudgetHold) !=
                    checked(o.RemainingQuantity * o.UnitPriceMinor))
                throw new InvalidOperationException("Invalid buy offer");
            foreach (var pair in state.Requests)
                ValidateSupplyRequest(pair.Key, pair.Value, o.Id, 0, o.UnitPriceMinor, o.Buyer.Value);
        }
        foreach (var o in _offers.Values)
        {
            if (o.Window < 1 || (o.SupplyRequests.Count > 0 && o.Cutoff is null) ||
                o.Definition.Quantity != checked(o.Remaining + o.ReleasedQuantity + capitalSettled.GetValueOrDefault(o.Definition.Id)))
                throw new InvalidOperationException("Capital delivery quota mismatch");
            if (o.SupplyRequests.Count == 0) continue;
            foreach (var pair in o.SupplyRequests)
            {
                if (o.Requests.ContainsKey(pair.Key)) throw new InvalidOperationException("Duplicate capital supplier");
                ValidateSupplyRequest(pair.Key, pair.Value, 0, o.Definition.Id, o.Definition.UnitPriceMinor, 0);
            }
        }
        if (_deliveryContracts.Any(d => d.Buyer is null) ? _capitalCompensation == 0 ||
                !_economy.Accounts.TryGetValue(_capitalCompensation, out var compensation) || compensation.Kind != "CapitalCompensation" || compensation.Holds.Count != 0 :
                _capitalCompensation != 0)
            throw new InvalidOperationException("Invalid capital compensation account");
        if (_deliveryContracts.Count == 0) return;
        var ids = new HashSet<long>(); var accounts = new HashSet<long>();
        foreach (var d in _deliveryContracts)
        {
            if (!ids.Add(d.Id) || d.Id < 1000 || !_actors.ContainsKey(d.Supplier.Value) || !_items.ContainsKey(d.ItemId) ||
                d.PreparedQuantity < 0 || d.InTransitQuantity < 0 || d.UnprovidedQuantity < 0 ||
                d.Quantity <= 0 || d.UnitPriceMinor <= 0 || d.CreatedTick < 1 || d.CreatedTick >= Tick + 1 ||
                (d.NegotiationId==0 ? d.DeadlineTick != checked(d.CreatedTick + Delivery.ContractTtlTicks) : !NegotiatedDeliveryOrigin(d)) ||
                d.CapacityHold != $"delivery:{d.Id}" || d.DeliveredQuantity < 0 || d.DeliveredQuantity > d.Quantity ||
                d.BondMinor != DeliveryFine(checked(d.Quantity * d.UnitPriceMinor), Delivery.FineBasisPoints) ||
                d.PaidMinor != checked(d.DeliveredQuantity * d.UnitPriceMinor) ||
                !accounts.Add(d.EscrowAccount.Value) || !accounts.Add(d.BondAccount.Value) ||
                !_economy.Accounts.TryGetValue(d.EscrowAccount.Value, out var escrow) || escrow.Kind != "ContractEscrow" || escrow.Holds.Count != 0 ||
                !_economy.Accounts.TryGetValue(d.BondAccount.Value, out var bond) || bond.Kind != "SupplierBond" || bond.Holds.Count != 0 ||
                escrow.Balance != checked(d.RemainingQuantity * d.UnitPriceMinor) || bond.Balance != (d.ClosedTick is null ? d.BondMinor : 0))
                throw new InvalidOperationException("Invalid delivery contract");
            if(d.NegotiationId!=0)
            {if(!NegotiatedDeliveryOrigin(d))throw new InvalidOperationException("Negotiated delivery reference mismatch");}
            else if (d.Buyer is { } buyer)
            {
                if (!_buyOffers.TryGetValue(d.BuyOfferId, out var offer) || d.CapitalOfferId != 0 ||
                    buyer != offer.View.Buyer || buyer == d.Supplier || d.BuyerAccount.Value != _actors[buyer.Value].Account ||
                    d.DestinationInventory != offer.View.DestinationInventory || d.Position != offer.View.Position ||
                    d.ItemId != offer.View.ItemId || d.UnitPriceMinor != offer.View.UnitPriceMinor)
                    throw new InvalidOperationException("Delivery buyer reference mismatch");
            }
            else if (d.BuyOfferId != 0 || !_offers.TryGetValue(d.CapitalOfferId, out var capital) ||
                d.DestinationInventory is not null || d.BuyerAccount.Value != _capital || d.Position != capital.Definition.Position ||
                d.ItemId != capital.Definition.ItemId || d.UnitPriceMinor != capital.Definition.UnitPriceMinor)
                throw new InvalidOperationException("Delivery capital reference mismatch");
            bool active = d.ClosedTick is null;
            long unfulfilled = active ? 0 : d.Quantity - d.DeliveredQuantity;
            if(d.CapacityForecast&&(Storage is null||d.DestinationInventory is null))throw new InvalidOperationException("Invalid delivery forecast");
            if (d.UnfulfilledQuantity != unfulfilled || d.RefundedMinor != checked(unfulfilled * d.UnitPriceMinor) ||
                d.FineMinor != DeliveryFine(d.RefundedMinor, Delivery.FineBasisPoints) ||
                d.BondReturnedMinor != (active ? 0 : d.BondMinor - d.FineMinor) ||
                (active ? d.DeadlineTick <= Tick || d.RemainingQuantity <= 0 ||
                    d.Status != (d.DeliveredQuantity == 0 ? "Active" : "PartiallyDelivered") :
                    d.ClosedTick <= d.CreatedTick || d.ClosedTick > Tick || d.ClosedTick > d.DeadlineTick ||
                    (unfulfilled == 0 ? d.Status != "Fulfilled" : d.Status != "Expired" || d.ClosedTick != d.DeadlineTick)))
                throw new InvalidOperationException("Invalid delivery lifecycle");
            if (d.DestinationInventory is { } inventory)
            {
                long held = _economy.Inventories[inventory.Value].CapacityHolds.GetValueOrDefault(d.CapacityHold);
                if (held != (d.CapacityForecast?0:checked(d.RemainingQuantity * _items[d.ItemId].UnitVolume)))
                    throw new InvalidOperationException("Delivery capacity reservation mismatch");
            }
            // По закрытому обязательству доли должны быть нулевыми. Груз может
            // ещё возвращаться домой, он уже не покрывает этот договор.
            if (d.Packed<0 || d.Packed>0 && (!LiveMarket || !active || d.NegotiationId==0 ||
                _economy.Inventories[_actors[d.Supplier.Value].Inventory].Reservations.GetValueOrDefault(Parcel(d.Id))
                    !=new StockReservation(d.ItemId,d.Packed))) throw new InvalidOperationException("Invalid parcel");
            long prepared = 0, transit = 0;
            if (active)
            {
                prepared = checked(d.Packed + _serviceOrders.Values.Where(o => o.Active && o.Quote.Terms.ContractId == d.Id).Sum(SourceRemaining)
                    + _logistics.Values.Where(l => l.Trip?.ContractId == d.Id).Sum(l => FreightRemainingSource(l.Trip!))
                    + _transfers.Values.Where(t => t.Kind == "Delivery" && t.Contract == d.Id).Sum(t => t.Remaining));
                transit = checked(_serviceRuns.Values.Where(r => _serviceOrders[r.Order].Active && _serviceOrders[r.Order].Quote.Terms.ContractId == d.Id).Sum(r => r.Cargo)
                    + _logistics.Values.Where(l => l.Trip?.ContractId == d.Id).Sum(l => l.Trip!.Freight!.Cargo));
            }
            if (d.PreparedQuantity != prepared || d.InTransitQuantity != transit)
                throw new InvalidOperationException("Delivery trip quota mismatch");
            ValidateDeliveryLedger(d);
        }
    }
    private void ValidateSupplyRequest(long key, SupplyRequest r, long buy, long capital, long price, long buyer)
    {
        if (key != r.Supplier.Value || !_actors.ContainsKey(key) || key == buyer || r.BuyOfferId != buy ||
            r.CapitalOfferId != capital || r.Quantity <= 0 || r.SubmittedTick < 1 || r.SubmittedTick > Tick ||
            r.BondHold != $"supply:{buy}:{capital}:{key}" || r.BondMinor != DeliveryFine(checked(r.Quantity * price), Delivery.FineBasisPoints) ||
            _economy.Accounts[_actors[key].Account].Holds.GetValueOrDefault(r.BondHold) != r.BondMinor)
            throw new InvalidOperationException("Invalid supplier bond request");
    }
    private void ValidateDeliveryLedger(DeliveryContractView d)
    {
        long supplier = _actors[d.Supplier.Value].Account;
        // StatementOf дополняет индекс в порядке проводок, в том числе после загрузки.
        // Сверяем обе стороны каждого счёта, включая проводки с неизвестной причиной.
        var escrow = _economy.StatementOf(d.EscrowAccount.Value).Rows;
        var bond = _economy.StatementOf(d.BondAccount.Value).Rows;
        // Обе выписки короткие, но закрытых договоров за партию могут быть
        // сотни. Один проход без промежуточных массивов и повторных выборок.
        static void Require(bool ok)
        {
            if (!ok) throw new InvalidOperationException("Delivery ledger mismatch");
        }
        int funding = 0, collateral = 0;
        long paid = 0, refunded = 0, fines = 0, returned = 0;
        foreach (var row in escrow)
        {
            if (row.CreditAccount == d.EscrowAccount.Value)
                Require(++funding == 1 && row.Reason == "DeliveryFunding" && row.DebitAccount == d.BuyerAccount.Value
                    && row.Tick == d.CreatedTick && row.AmountMinor == checked(d.Quantity * d.UnitPriceMinor));
            if (row.DebitAccount != d.EscrowAccount.Value) continue;
            Require(row.Tick > d.CreatedTick && row.Tick <= d.DeadlineTick);
            if (row.Reason == "DeliveryPayment")
            {
                Require(row.CreditAccount == supplier);
                paid = checked(paid + row.AmountMinor);
            }
            else
            {
                Require(row.Reason == "DeliveryRefund" && row.CreditAccount == d.BuyerAccount.Value && row.Tick == d.DeadlineTick);
                refunded = checked(refunded + row.AmountMinor);
            }
        }
        foreach (var row in bond)
        {
            if (row.CreditAccount == d.BondAccount.Value)
                Require(++collateral == 1 && row.Reason == "DeliveryBond" && row.DebitAccount == supplier
                    && row.AmountMinor == d.BondMinor && row.Tick == d.CreatedTick);
            if (row.DebitAccount != d.BondAccount.Value) continue;
            Require(row.Tick > d.CreatedTick && row.Tick == d.ClosedTick);
            if (row.Reason == "DeliveryBondReturn")
            {
                Require(row.CreditAccount == supplier);
                returned = checked(returned + row.AmountMinor);
            }
            else
            {
                Require(row.Reason == "DeliveryFine" && row.CreditAccount == (d.Buyer is null ? _capitalCompensation : d.BuyerAccount.Value));
                fines = checked(fines + row.AmountMinor);
            }
        }
        Require(funding == 1 && collateral == (d.BondMinor > 0 ? 1 : 0) && paid == d.PaidMinor
            && refunded == d.RefundedMinor && fines == d.FineMinor && returned == d.BondReturnedMinor);
    }
    private void AddExpectedDeliveryHolds(Dictionary<(long Inventory, string Hold), long> capacity,
        Dictionary<(long Account, string Hold), long> money)
    {
        foreach (var o in _buyOffers.Values.Where(o => o.View.RemainingQuantity > 0))
            money.Add((_actors[o.View.Buyer.Value].Account, o.BudgetHold), checked(o.View.RemainingQuantity * o.View.UnitPriceMinor));
        foreach (var r in SupplyRequestViews().Where(r => r.BondMinor > 0))
            money.Add((_actors[r.Supplier.Value].Account, r.BondHold), r.BondMinor);
        foreach (var d in _deliveryContracts.Where(d => d.ClosedTick is null && d.DestinationInventory is not null&&!d.CapacityForecast))
            capacity.Add((d.DestinationInventory!.Value.Value, d.CapacityHold), d.CapacityForecast?0:checked(d.RemainingQuantity * _items[d.ItemId].UnitVolume));
    }
}

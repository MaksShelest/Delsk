namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private void PublishNeed(ActorState actor, GameAction a)
    {
        if (!_items.ContainsKey(a.ItemId) || a.Quantity is < 0 or > 1000000 || a.WageMinor < 0 ||
            a.Quantity > 0 && a.MaximumPriceMinor is <= 0 or > 1000000000) throw new RuleViolation("InvalidQuantity");
        if (a.Quantity == 0) _needs.Remove((actor.Id,a.ItemId));
        else _needs[(actor.Id,a.ItemId)] = new(actor.Id,a.ItemId,a.Quantity,a.MaximumPriceMinor,a.WageMinor,a.Enabled);
        Emit("DemandChanged",actor.Id,item:a.ItemId,quantity:a.Quantity,money:a.MaximumPriceMinor);
    }

    private Need CurrentNeed(Need n)
    {
        var actor = _actors[n.Buyer];
        long owned = _economy.Inventories.Values.Where(i => i.Owner == n.Buyer).Sum(i => i.Count(n.Item));
        long available = Math.Max(0,_economy.Accounts[actor.Account].Available - Math.Max(n.Reserve,ProductionReserve(actor.Id)));
        long deficit = Math.Max(0,n.Quantity - owned);
        return n with { Quantity = deficit, Funded = Math.Min(deficit,available / n.Ceiling) };
    }

    private Need? ShopDemand(ActorState actor, EnterpriseState e, SupplyPlan plan, ContinuousSupplyRules rules)
    {
        string item = plan.ItemId;
        var policy = plan.Policy;
        var estimate = EstimateSupply(e,item,policy.TargetBatches,rules.ReviewTicks,rules);
        if (!estimate.Reorder) return null;
        long other = _economy.Inventories.Values.Where(i => i.Owner == actor.Id && i.Id != e.Input).Sum(i => i.Count(item));
        long reserve = Math.Max(policy.ReserveMinor,ProductionReserve(actor.Id));
        long funds = Math.Max(0,_economy.Accounts[actor.Account].Available - reserve);
        long units = Math.Min(estimate.Deficit - other,funds / policy.CeilingMinor);
        return units > 0 ? new(actor.Id,item,estimate.Deficit-other,policy.CeilingMinor,reserve,true,units) : null;
    }

    private IEnumerable<Need> VisibleDemand()
    {
        // Если для того же сырья действует автозаказ предприятия, у покупателя
        // остаётся один публичный сигнал спроса на уже учтённый объём.
        foreach (var n in SortedNeeds())
            if (_town==null&&n.Automatic || !_enterprises.Values.Any(e => e.Definition.OwnerId == n.Buyer &&
                e.SupplyPlans.Any(p => p.ItemId == n.Item))) yield return CurrentNeed(n);
        if (ContinuousSupply is not { LocalOrders:true } rules) yield break;
        foreach (var e in _enterprises.Values.Where(e => !e.SupplyPlans.IsEmpty).OrderBy(e => e.Definition.Id))
            foreach (var p in e.SupplyPlans)
                if (UnitsFor(e.Definition.Id).Any(x => x.Enabled && x.Recipe.Uses(p.ItemId)) &&
                    ShopDemand(_actors[e.Definition.OwnerId],e,p,rules) is {} demand) yield return demand;
    }

    private void PurchaseFor(Need n)
    {
        if (!n.Automatic || n.Funded == 0) return;
        var best = _shelves.Values.Where(s => s.Item == n.Item && s.Open && s.Price <= n.Ceiling)
            .Select(s => ListingFor(s,n.Buyer)).Where(x => x.CanOrder > 0)
            .OrderBy(x => x.Shelf.Price).ThenBy(x => x.Shelf.Shop).FirstOrDefault();
        if (best is null) return;
        long units = Math.Min(best.CanOrder,n.Funded);
        BuyGoods(_actors[n.Buyer],new(ActionKind.BuyGoods,Building:new(best.Shelf.Shop),ItemId:n.Item,
            Quantity:units,UnitPriceMinor:best.Shelf.Price),null);
        Emit("SupplyReordered",n.Buyer,best.Shelf.Shop,n.Item,units,units * best.Shelf.Price);
    }

    private void AdvanceRetail()
    {
        if (!EconomyRules.FreeTrade) return;
        if (Tick % 20 == 0)
            foreach (var n in SortedNeeds())
                if(_town==null||!_enterprises.Values.Any(e=>e.Definition.OwnerId==n.Buyer&&e.SupplyPlans.Any(x=>x.ItemId==n.Item)))
                    PurchaseFor(CurrentNeed(n));
        if (Tick % 120 == 0)
        {
            foreach (var s in SortedShelves().Where(s => s.Open && s.Pricing != null).ToArray())
            {
                var inv = _economy.Inventories[_buildings[s.Shop].Input];
                long volume = inv.Free(s.Item) * _items[s.Item].UnitVolume;
                int change = volume == 0 ? 1 : volume * 3 > inv.Capacity * 2 ? -1 : 0;
                long price = Math.Clamp(s.Price + change * Math.Max(1,s.Price / 20),s.Pricing!.Minimum,s.Pricing.Maximum);
                _shelves[(s.Shop,s.Item)] = s with { Price = price };
            }
        }
        if(_town!=null){ShopForCity(_town);return;}
        if (_basket is null || EconomyRules.CityDemand is not { } rules) return;
        foreach (var s in _shelves.Values.Where(s => s.Open && CityItems.Contains(s.Item)).OrderBy(s => s.Price).ThenBy(s => s.Shop).ThenBy(s => s.Item,StringComparer.Ordinal))
        {
            var b = _buildings[s.Shop];
            if (CityQuote(s.Item,false,_basket,rules) is not { } order || s.Price > order.UnitPriceMinor) continue;
            long q = Math.Min(order.Quantity,ListingFor(s,0).Units);
            if (q <= 0) continue;
            SellCityGoods(_actors[b.Owner],new($"residents-{Tick}-{b.Id}-{s.Item}",new(b.Owner),0,Tick,Tick,Tick,
                new(ActionKind.SellCityGoods,ItemId:s.Item,Quantity:q,UnitPriceMinor:s.Price,OfferId:1)),b.Input);
            ShelfSale(s,q,q*s.Price);
        }
    }
}

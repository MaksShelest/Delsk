using System.Collections.Immutable;

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private void SetLogisticsInbound(ActorState actor, CommandEnvelope c)
    {
        if (!_logistics.TryGetValue(c.Action.Logistics.Value, out var l) || l.Owner != actor.Id ||
            !IsOwnLogisticsStorage(actor.Id, c.Action.Source.Value)) throw new RuleViolation("NotAvailable");
        if (c.Action.Quantity != 0) throw new RuleViolation("QuantityFromCapacity");
        if (c.Action.ItemId != "" || c.Action.ContractId != 0 || c.Action.Destination.Value != 0)
            throw new RuleViolation("ItemFromProduction");
        if (l.Trip is { } t && t.InboundSource.Value != 0 && t.InboundSource.Value != c.Action.Source.Value)
            throw new RuleViolation("LogisticsBusy");
        if (l.InboundSource != 0 && l.InboundSource != c.Action.Source.Value)
            l.Queue.RemoveAll(j => j.Key == JobKey(0, 0, l.InboundSource));
        UpsertLogisticsJob(l, 0, 0, c.Action.Source.Value, c.Action.Enabled);
        l.InboundSource = c.Action.Source.Value; l.InboundEnabled = c.Action.Enabled;
        Emit("LogisticsInboundSet", actor.Id, l.Id, reason: c.Action.Enabled ? "Waiting" : "UserPaused", command: c.CommandId);
    }
    // Keep one feasible complete kit in a shared input, including all already admitted cargo.
    private long ProductionInputRoom(long input,string item,long free,bool accepted=false)
    {
        var e=_enterprises.Values.SingleOrDefault(e=>e.Input==input);
        if(e is null)return free;
        if(SupplyProfile!=null && (Parts.Contains(item) || accepted) && !ProductionUses(e,item))
        {
            var store=_economy.Inventories[input];
            long needed=ProductionRecipes(e).SelectMany(r=>r.Ingredients).GroupBy(m=>m.ItemId)
                .Sum(g=>Math.Max(0,g.Max(m=>m.Quantity)-store.Free(g.Key)-IncomingIngredient(input,g.Key))*_items[g.Key].UnitVolume);
            return Math.Max(0,free-needed);
        }
        if(ParallelWorkshops)
        {
            var kits=ProductionRecipes(e).Where(r=>r.Uses(item)).Select(r=>r.Ingredients.Where(i=>i.ItemId!=item).Sum(i=>checked(Math.Max(0,i.Quantity-_economy.Inventories[input].Free(i.ItemId)-IncomingIngredient(input,i.ItemId))*_items[i.ItemId].UnitVolume))).ToArray();
            return kits.Length==0?0:Math.Max(0,free-kits.Min());
        }
        var ingredients=e.Recipe.Ingredients;
        if(ingredients.Length==1)return free;
        var destination=_economy.Inventories[input];
        long missing=ingredients.Where(i=>i.ItemId!=item).Sum(i=>checked(Math.Max(0,i.Quantity-destination.Free(i.ItemId)-IncomingIngredient(input,i.ItemId))*_items[i.ItemId].UnitVolume));
        return Math.Max(0,free-missing);
    }
    private long IncomingIngredient(long destination,string item)=>_logistics.Values.Where(l=>l.Trip is {} t && t.ItemId==item &&
        (t.Freight?.Destination.Value??t.OwnDestination.Value)==destination).Sum(l=>Math.Max(0,l.Trip!.Quantity-(l.Trip.Freight?.Received??0)-(l.Trip.Freight?.Cancelled??0)));
    private LogisticsPlanData InboundLogisticsPlan(LogisticsState l, long origin)
    {
        var e = _enterprises[l.Enterprise]; var source = _economy.Inventories[origin];
        var destination = _economy.Inventories[e.Input];
        // Serve the least supplied component first. Ratio uses current + incoming stock and no PRNG.
        var requirements=ParallelWorkshops ? ProductionRecipes(e).SelectMany(r=>r.Ingredients).GroupBy(i=>i.ItemId,StringComparer.Ordinal).Select(g=>new MaterialCost(g.Key,g.Max(i=>i.Quantity))).OrderBy(i=>i.ItemId,StringComparer.Ordinal).ToArray() : e.Recipe.Ingredients.ToArray();
        bool regular = EconomyRules.Workshops?.CyclePercent is not null;
        var available=requirements.Where(i=>source.Free(i.ItemId)>0 && (!regular ||
            UnitsFor(l.Enterprise).Any(u=>u.Enabled && u.Recipe.Uses(i.ItemId)))).ToArray();
        if(available.Length==0)throw new RuleViolation("NoStock");
        var ingredient=available.Aggregate((a,b)=>
            (Int128)(destination.Free(a.ItemId)+IncomingIngredient(e.Input,a.ItemId))*b.Quantity<=
            (Int128)(destination.Free(b.ItemId)+IncomingIngredient(e.Input,b.ItemId))*a.Quantity?a:b);
        string item=ingredient.ItemId;
        long volume = _items[item].UnitVolume;
        if (l.CargoCapacity < volume) throw new RuleViolation("NoCargoSpace");
        long free = checked(destination.Capacity - destination.Occupied(_items) - destination.Incoming);
        if (free < volume) throw new RuleViolation("NoDestinationSpace");
        long quantity=source.Fits(item,source.Free(item),volume,Math.Min(l.CargoCapacity,ProductionInputRoom(e.Input,item,free)));
        // Mixed recipes still reserve room for other components and arrive in single-batch lots.
        // Workshops that all use the same ingredient can fill the vehicle and the receiving buffer.
        if (!regular && ParallelWorkshops && (requirements.Length != 1 || EconomyRules.Workshops is not { FillSingleIngredientInboundCargo: true }))
            quantity = Math.Min(quantity, ingredient.Quantity);
        if (quantity <= 0) throw new RuleViolation("NoStock");
        var path = _map.FindPath(_economy.Inventories[l.Source].Position, source.Position);
        long leg = Math.Max(1, UsesAcceleratedMovement?FreightTravelTicks(l,path):checked((path.Length - 1L) * Logistics.MoveTicksPerCell));
        return new(-1, item, path, quantity, leg, origin, e.Input, origin);
    }
}

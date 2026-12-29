namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private static string TransportKey(long source,long destination,string item)=>$"transport:{source}:{destination}:{item}";
    private bool TransportSource(long owner,long inventory) => _economy.Inventories.TryGetValue(inventory,out var i) && i.Owner==owner &&
        (Living!=null && _counters.ContainsKey(inventory) || _buildings.Values.Any(b=>b.Input==inventory || b.Output==inventory) || _equipment.Values.Any(e=>e.Storage==inventory) ||
            ContinuousSupply is not null && _importPickups.GetValueOrDefault(owner).Value == inventory);
    private bool TransportDestination(long owner,long inventory,string item) => _buildings.Values.Any(b=>b.Owner==owner && b.Input==inventory &&
        (b.Type.Kind!=BuildingKind.Production || Living!=null && Parts.Contains(item) || ProductionUses(_enterprises[b.Id],item)));
    private void SetTransportRoute(ActorState actor,CommandEnvelope c)
    {
        if(!_logistics.TryGetValue(c.Action.Logistics.Value,out var l)||l.Owner!=actor.Id ||
            !TransportSource(actor.Id,c.Action.Source.Value) ||
            (c.Action.Enabled ? !TransportDestination(actor.Id,c.Action.Destination.Value,c.Action.ItemId) :
                !_buildings.Values.Any(b=>b.Owner==actor.Id && b.Input==c.Action.Destination.Value)))throw new RuleViolation("NotAvailable");
        if(!_items.ContainsKey(c.Action.ItemId)||c.Action.Quantity!=0||c.Action.Source==c.Action.Destination)throw new RuleViolation("InvalidRoute");
        bool regular = EconomyRules.Workshops?.CyclePercent is not null;
        // У склада одна постоянная очередь подвоза. Торговые контракты,
        // передача владельцем и разовая доставка работают независимо от неё.
        if (regular && Living==null && c.Action.Enabled && _logistics.Values.Any(other => other.Id != l.Id &&
            other.Owner == l.Owner && other.Queue.Any(job => job.Enabled && job.Source.Value != 0 &&
                job.Destination == c.Action.Destination)))
            throw new RuleViolation("VehicleBusy");
        if (c.Action.StockTarget is { } target && (!regular || !target.Valid ||
            c.Action.Destination.Value != _enterprises[l.Enterprise].Input ||
            target.Units > _economy.Inventories[c.Action.Destination.Value].Capacity / _items[c.Action.ItemId].UnitVolume))
            throw new RuleViolation("InvalidSupplyPolicy");
        string key=TransportKey(c.Action.Source.Value,c.Action.Destination.Value,c.Action.ItemId);
        int existing=l.Queue.FindIndex(j=>j.Key==key);
        // По одной точке отбора на пару склад/товар. Другие компоненты
        // обслуживает та же машина. Начатый рейс всегда сохраняет ссылку на задачу.
        if (regular && !c.Action.Enabled && existing < 0) throw new RuleViolation("NotAvailable");
        bool Replace(LogisticsJobView job) => job.Source.Value != 0 && job.Key != key &&
            (!regular || c.Action.Enabled && job.Destination == c.Action.Destination && job.ItemId == c.Action.ItemId);
        if(existing<0 && l.Queue.Count>=64 && !l.Queue.Any(j=>Replace(j) && l.Trip?.JobKey!=j.Key))
            throw new RuleViolation("LogisticsQueueFull");
        for(int i=l.Queue.Count-1;i>=0;--i)
            if(Replace(l.Queue[i]))
            {if(l.Trip?.JobKey==l.Queue[i].Key)l.Queue[i]=l.Queue[i] with {Enabled=false};else l.Queue.RemoveAt(i);}
        existing=l.Queue.FindIndex(j=>j.Key==key);
        var job=new LogisticsJobView(key,0,default,default,c.Action.Enabled,existing>=0?l.Queue[existing].LastServed:0,c.Action.Source,c.Action.Destination,c.Action.ItemId,c.Action.StockTarget);
        if(existing>=0)l.Queue[existing]=job;else l.Queue.Add(job);
        if(c.Action.Enabled)
        {if(c.Action.Destination.Value==_enterprises[l.Enterprise].Input)l.InboundEnabled=true;else l.Enabled=true;}
        Emit("TransportRouteSet",actor.Id,l.Id,reason:c.Action.Enabled?"Enabled":"UserPaused",command:c.CommandId);
    }
    private LogisticsPlanData TransportPlan(LogisticsState l,LogisticsJobView job)
    {
        if(!TransportSource(l.Owner,job.Source.Value) || !TransportDestination(l.Owner,job.Destination.Value,job.ItemId))throw new RuleViolation("NotAvailable");
        // Маршрут можно оставить в очереди. Закрепляем точку выдачи только после выхода
        // водителя, даже если бункер в этот тик ещё не покинул прежнюю клетку.
        if (_equipment.Values.Any(e => e.Storage == job.Source.Value &&
            (e.Motion is not null || MobileMachine(e.Id) && _vehicles[e.Id].Driver != 0)))
            throw new RuleViolation("EquipmentBusy");
        var source=_economy.Inventories[job.Source.Value];var destination=_economy.Inventories[job.Destination.Value];long volume=_items[job.ItemId].UnitVolume;
        long free=checked(destination.Capacity-destination.Occupied(_items)-destination.Incoming);
        // Если часть товара надо оставить, придётся вскрыть коробку. Меньшая партия может занять больше места.
        long limit=source.Free(job.ItemId);
        if(job.Delegated)
            limit=DelegatedQuantity(l,job,source,destination,limit);
        long quantity=source.Fits(job.ItemId,limit,volume,Math.Min(l.CargoCapacity,ProductionInputRoom(destination.Id,job.ItemId,free)));
        if(quantity<=0)throw new RuleViolation(free<volume?"NoDestinationSpace":"NoStock");
        var path=_map.FindPath(FreightPickup(l,source,destination.Position),destination.Position);
        return new(-1,job.ItemId,path,quantity,Math.Max(1,UsesAcceleratedMovement?FreightTravelTicks(l,path):(path.Length-1L)*Logistics.MoveTicksPerCell),
            InboundSource:destination.Id==_enterprises[l.Enterprise].Input?source.Id:0,
            OwnDestination:destination.Id,GoodsSource:source.Id,JobKey:job.Key);
    }
}

using Simulation.Core;

namespace Agents.Algorithmic;

// Каждое действие привязано к физической остановке. Пропуск необязательной
// группы не оставляет в очереди MoveTo от уже отменённой загрузки.
internal sealed record Stop(Cell At,GameAction Action,int Group=0,long Order=0,bool Restock=false);
internal sealed class Tour(string purpose,Stop[] stops,long until)
{
    public string Purpose { get; init; }=purpose;
    public Stop[] Stops { get; init; }=stops;
    public long Until { get; init; }=until;
    public int Position { get; set; }
    public int Skipped { get; set; }
    public bool Travelling { get; set; }
    public bool Submitted { get; set; }
    public bool Valid() => Stops.Length is >0 and <=12 && Position>=0 && Position<=Stops.Length &&
        Until>=0 && Skipped is >=0 and <16 && Stops.All(x=>x.Group is >=0 and <4 && x.Order>=0 &&
            x.Action.Kind is ActionKind.Transfer or ActionKind.Harvest or ActionKind.BuyGoods or
            ActionKind.SetShelf or ActionKind.PackDelivery or ActionKind.DeliverContract or
            ActionKind.SellAvailableToCapital or ActionKind.SellCityGoods);

    private void Fail(ControllerObservation o,BusinessMemory memory,ControllerSettings settings,string reason,bool path)
    {
        var trade=memory.Trade!;
        var stop=Stops[Position];
        if (path) memory.Reject(Options.PathKey(stop.At),reason,o.Tick,settings.BlockedRetryTicks);
        Travelling=false;
        if (stop.Group>0)
        {
            Skipped|=1<<stop.Group;
            trade.Stats.Skipped++;
            Position++;
        }
        else
        {
            trade.Stats.Replanned++;
            trade.NextDispatch=o.Tick+Math.Max(1,settings.DecisionIntervalTicks);
            trade.Route=null;
            memory.Cancelled++;
            memory.Economy?.Stats.Finish(o.Tick,reason);
            memory.Reject(Purpose,reason,o.Tick,settings.BlockedRetryTicks);
        }
    }

    internal void Feedback(ControllerObservation o,BusinessMemory memory,GameAction action,CommandResult result,
        ControllerSettings settings)
    {
        if (!Submitted) return;
        Submitted=false;
        if (result.Status==ResultStatus.Rejected)
        {
            memory.Rejected++;
            Fail(o,memory,settings,result.ReasonCode,action.Kind==ActionKind.MoveTo);
            return;
        }
        if (action.Kind==ActionKind.MoveTo) { Travelling=true; return; }
        var stop=Stops[Position++];
        if (action.Kind==ActionKind.Transfer && action.Source==o.Participant.InventoryId &&
            o.Enterprises.FirstOrDefault(e=>e.InputId==action.Destination) is {} plant &&
            memory.Supplies.Find(x=>x.Plant==plant.Id.Value && x.Item==action.ItemId && x.Started>x.Delivered) is {} history)
            memory.PendingDelivery=new(history.Plant,history.Item,Math.Max(0,history.Initial-action.Quantity));
        if (stop.Restock)
            memory.Trade!.Track(action.ItemId,o.Tick).Refilled=o.Tick;
        if (stop.Group>0 && !Stops.Skip(Position).Any(s=>s.Group==stop.Group))
            memory.Trade!.Stats.ExtraDone++;
    }

    private static bool Available(ControllerObservation o,ControllerSettings settings,Stop s)
    {
        var a=s.Action;
        var bag=o.Inventories.First(x=>x.Id==o.Participant.InventoryId);
        if (s.Order!=0 && !o.OwnDeliveryContracts.Any(d=>d.Id==s.Order && d.Supplier==o.Participant.Id &&
            d.ClosedTick==null && d.DeadlineTick>o.Tick)) return false;
        if (a.Kind is ActionKind.BuyGoods or ActionKind.Harvest)
        {
            if (bag.Capacity-bag.OccupiedVolume-bag.ReservedCapacity<
                a.Quantity*o.Map.Items.First(x=>x.Id==a.ItemId).UnitVolume) return false;
            if (a.Kind==ActionKind.BuyGoods)
                return !Broker.Pending(o,a.ItemId) && o.Account.AvailableMinor-settings.CashReserveMinor>=a.Quantity*a.UnitPriceMinor &&
                    o.Retail!.Offers.Any(x=>x.Shelf.Shop==a.Building.Value && x.Shelf.Item==a.ItemId &&
                        x.Shelf.Price==a.UnitPriceMinor && x.CanOrder>=a.Quantity && x.Position==s.At);
            return o.Resources.Any(x=>x.Position==s.At && x.ItemId==a.ItemId && x.Stock-x.Reserved>=a.Quantity &&
                Execution.Manual(o,x));
        }
        if (a.Kind==ActionKind.PackDelivery)
            return o.OwnDeliveryContracts.Any(d=>d.Id==a.ContractId && d.UnprovidedQuantity>=a.Quantity &&
                d.Packed==0 && Business.Free(bag,d.ItemId)>=a.Quantity);
        if (a.Kind==ActionKind.DeliverContract)
            return o.OwnDeliveryContracts.Any(d=>d.Id==a.ContractId && d.Packed==a.Quantity);
        if (s.Restock && !o.Retail!.Offers.Any(x=>x.Seller==o.Participant.Id.Value &&
                x.Shelf.Item==a.ItemId && x.Shelf.Open)) return false;
        return Execution.Valid(o,a);
    }

    internal GameAction? Next(ControllerObservation o,BusinessMemory memory,ControllerSettings settings)
    {
        if (o.Participant.Busy || Submitted) return null;
        while (Position<Stops.Length)
        {
            var s=Stops[Position];
            if ((Skipped & (1<<s.Group))!=0) { Position++; continue; }
            bool move=o.Participant.Position!=s.At;
            bool interrupted=Travelling && move;
            Travelling=false;
            bool blocked=move && memory.Avoid(Options.PathKey(s.At),o.Tick);
            if (memory.Enterprise!=null && move && !blocked &&
                memory.Failures.Any(x=>x.Key==Options.PathKey(s.At)) &&
                (o.Fleet?.Vehicles.Any(v=>v.Position==s.At && v.Vehicle.Driver!=o.Participant.Id.Value)==true ||
                    MovementTiming.TryPersonalTicks(o,o.Participant.Position,s.At)==null))
            {
                memory.Reject(Options.PathKey(s.At),"NoPath",o.Tick,settings.BlockedRetryTicks);
                blocked=true;
            }
            if (interrupted || blocked || o.Tick>=Until || !Available(o,settings,s))
            {
                Fail(o,memory,settings,interrupted?"InterruptedTravel":"ChangedConditions",interrupted);
                if (memory.Trade!.Route==null) return null;
                continue;
            }
            Submitted=true;
            return move?new(ActionKind.MoveTo,Target:s.At):s.Action;
        }
        memory.Trade!.Route=null;
        memory.Completed++;
        memory.Economy?.Stats.Finish(o.Tick,null);
        return null;
    }
}

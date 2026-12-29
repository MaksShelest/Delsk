using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simulation.Core;

public sealed record WholesaleTerms(long Buyer,long Minimum,int Duration,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long Keep=0);
public sealed record WholesalePickup(long Tick,long Units,long Vehicle);
public sealed record WholesaleOrder(long Id,long Seller,long Buyer,long Plant,Cell Position,string Item,
    long Price,long Limit,long Minimum,long Start,long End,long Remaining,string Status,ImmutableArray<WholesalePickup> History,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long Keep=0);
public sealed record WholesaleView(WholesaleOrder Order,long Available);

public sealed partial class SimulationEngine
{
    private readonly SortedDictionary<long,WholesaleOrder> _wholesale=[];

    private ImmutableArray<WholesaleView> WholesaleFor(long actor) => SupplyProfile==null ? default :
        [.._wholesale.Values.Where(w=>w.Buyer==actor || w.Seller==actor || w.Buyer==0 && w.Status=="Active")
            .Select(w=>new WholesaleView(w.Buyer==0 && w.Seller!=actor ? w with {History=[],Keep=0} : w,AvailableLot(w)))];

    private long AvailableLot(WholesaleOrder w)
    {
        if(w.Status!="Active"||Tick>=w.End||Demolished(w.Plant)||PreparingDemolition(w.Plant))return 0;
        var source=_economy.Inventories[_buildings[w.Plant].Output!.Value];
        long limit=ProvincialSellable(w.Seller,w.Item,Math.Min(w.Remaining,Math.Max(0,source.Free(w.Item)-w.Keep)));
        return limit<Math.Min(w.Minimum,w.Remaining)?0:limit;
    }

    private void AdvanceWholesale()
    {
        foreach(var w in _wholesale.Values.Where(x=>x.Status is "Offered" or "Active").ToArray())
        {
            if(Tick<w.End&&!Demolished(w.Plant)&&!PreparingDemolition(w.Plant))continue;
            _wholesale[w.Id]=w with {Status="Expired"};
            Emit("WholesaleExpired",w.Seller,w.Id,w.Item,w.Remaining);
        }
        // После срока хранения сделка остаётся окончательной. У покупателя
        // сохраняется право на остаток по прежнему адресу, возврата денег нет.
        foreach(var r in _waiting.Values)
            if(r.Tick+SupplyProfile!.ReceiptTicks==Tick)
                Emit("PickupOverdue",r.Buyer,r.Id,r.Item,r.Remaining);
    }

    private void HandleWholesale(ActorState actor,CommandEnvelope command)
    {
        var a=command.Action;
        if(a.Kind==ActionKind.OfferWholesale)
        {
            // Публикация цены не меняет станки. Останавливать работающие линии,
            // как перед перестройкой здания, для выдачи свободной продукции не нужно.
            if(!_buildings.TryGetValue(a.Building.Value,out var plant) || plant.Owner!=actor.Id || Demolished(plant.Id))
                throw new RuleViolation("NotAvailable");
            if(a.Wholesale is not {} terms || !_actors.ContainsKey(terms.Buyer) && !(Living!=null && terms.Buyer==0) ||
                terms.Keep is <0 or >1000000 || terms.Keep!=0 && Living==null || terms.Buyer==actor.Id||
                plant.Type.Kind!=BuildingKind.Production||plant.Output==null||PreparingDemolition(plant.Id)||
                !_items.ContainsKey(a.ItemId)||!Development!.Industries.Single(i=>i.Id==plant.Type.Id)
                    .Products.Any(x=>x.ItemId==a.ItemId)||
                a.Quantity is <=0 or >1000000||terms.Minimum<1||terms.Minimum>a.Quantity||
                terms.Duration<2||terms.Duration>SupplyProfile!.MaxTerm||a.UnitPriceMinor is <=0 or >1000000000)
                throw new RuleViolation("InvalidWholesale");
            long id=_nextId++;
            _wholesale.Add(id,new(id,actor.Id,terms.Buyer,plant.Id,plant.Position,a.ItemId,a.UnitPriceMinor,
                a.Quantity,terms.Minimum,Tick,Tick+terms.Duration,a.Quantity,terms.Buyer==0?"Active":"Offered",[],terms.Keep));
            Emit("WholesaleOffered",actor.Id,id,a.ItemId,a.Quantity,a.UnitPriceMinor,command:command.CommandId);
            return;
        }
        if(!_wholesale.TryGetValue(a.ContractId,out var w)||actor.Id!=w.Buyer&&actor.Id!=w.Seller &&
            !(w.Buyer==0 && a.Kind==ActionKind.CollectWholesale)||
            w.Status is not ("Offered" or "Active")||Tick>=w.End)
            throw new RuleViolation("NotAvailable");
        if(a.Kind==ActionKind.EndWholesale)
        {
            _wholesale[w.Id]=w with {Status="Cancelled"};
            Emit("WholesaleCancelled",actor.Id,w.Id,command:command.CommandId);
            return;
        }
        if(actor.Id==w.Seller || actor.Id!=w.Buyer && w.Buyer!=0)throw new RuleViolation("NotAvailable");
        if(a.Kind==ActionKind.AcceptWholesale)
        {
            if(w.Status!="Offered")throw new RuleViolation("NotAvailable");
            _wholesale[w.Id]=w with {Status="Active"};
            Emit("WholesaleAccepted",actor.Id,w.Id,command:command.CommandId);
            return;
        }
        if (Living!=null && a.Enabled)
        {
            PayAndHold(w,actor.Id,a.Quantity,command.CommandId);
            return;
        }
        RequireIdle(actor);
        TakeLot(w,actor.Id,actor.Inventory,a.Quantity,0,command.CommandId);
    }

    // Оплата и выделение товара в одной транзакции. Выдача физически у продавца.
    private long PayAndHold(WholesaleOrder order,long buyer,long quantity,string command)
    {
        var plant=_buildings[order.Plant];
        var output=_economy.Inventories[plant.Output!.Value];
        if (quantity<=0 || quantity>AvailableLot(order)) throw new RuleViolation("LotUnavailable");
        if (output.Shipment(order.Item,quantity,_items[order.Item].UnitVolume)>PickupSpace(plant,buyer,out _))
            throw new RuleViolation("PickupFull");
        long receipt=_nextId;
        var counter=_counters.Values.FirstOrDefault(c=>c.Shop==plant.Id && c.Buyer==buyer);
        long inventory=counter?.Inventory??receipt+1;
        TakeLot(order,buyer,inventory,quantity,0,command,counter==null);
        _nextId++;
        if (counter==null)
        {
            _nextId++;
            _counters.Add(inventory,new(plant.Id,buyer,inventory));
        }
        _waiting.Add(receipt,new(receipt,buyer,plant.Id,plant.Owner,inventory,plant.Position,order.Item,
            quantity,quantity,order.Price,Tick));
        Emit("WholesaleReserved",buyer,receipt,order.Item,quantity,reason:order.Id.ToString(),command:command);
        return inventory;
    }

    private void TakeLot(WholesaleOrder w,long buyer,long destination,long units,long vehicle,string? command,bool create=false)
    {
        var dest=create ? null : _economy.Inventories[destination];
        if(w.Seller==buyer || buyer!=w.Buyer && w.Buyer!=0 || dest!=null && (dest.Owner!=buyer||dest.Position!=w.Position))throw new RuleViolation("NotAvailable");
        if(units<Math.Min(w.Minimum,w.Remaining)||units>AvailableLot(w))throw new RuleViolation("LotUnavailable");
        long amount=checked(units*w.Price);
        var tx=_economy.Begin(Tick);
        if (create) tx.CreateInventory(destination,buyer,w.Position,TradeRules.Pickup(4));
        tx.MoveStock(_buildings[w.Plant].Output!.Value,destination,w.Item,units);
        tx.Pay(_actors[buyer].Account,_actors[w.Seller].Account,amount,"WholesalePayment");
        tx.Commit();
        _wholesale[w.Id]=w with {Remaining=w.Remaining-units,Status=w.Remaining==units?"Completed":"Active",
            History=w.History.Add(new(Tick,units,vehicle))};
        Emit("WholesaleSale",w.Seller,w.Id,w.Item,units,amount,reason:buyer.ToString(),command:command);
    }

    private void RestoreWholesale(WholesaleOrder[]? orders)
    {
        if((orders==null)!=(SupplyProfile==null))throw new CheckpointException("InvalidWholesaleProfile");
        if(orders==null)return;
        var postings=Ledger().Where(x=>x.Reason=="WholesalePayment")
            .GroupBy(x=>(x.Tick,x.DebitAccount.Value,x.CreditAccount.Value,x.AmountMinor))
            .ToDictionary(g=>g.Key,g=>g.Count());
        foreach(var w in orders)
        {
            var offer=EventsOfType("WholesaleOffered",w.Id).SingleOrDefault();
            var sales=EventsOfType("WholesaleSale",w.Id);
            if(w.Id<1000||w.Id>=_nextId||!_actors.ContainsKey(w.Buyer) && !(Living!=null && w.Buyer==0) ||
                w.Keep is <0 or >1000000 || w.Keep!=0 && Living==null || w.Buyer==w.Seller||
                !_buildings.TryGetValue(w.Plant,out var plant)||plant.Owner!=w.Seller||plant.Position!=w.Position||
                plant.Output==null||w.Price<=0||w.Minimum<1||w.Limit<w.Minimum||w.Start<1||w.Start>Tick||
                w.End<=w.Start||w.End-w.Start>SupplyProfile!.MaxTerm||w.History.IsDefault||w.Remaining<0||
                offer?.CommandId is not {} cid||!_seenCommands.TryGetValue(cid,out var command)||
                command.ActorId.Value!=w.Seller||command.Action is not {Kind:ActionKind.OfferWholesale,Wholesale:{} terms} a||
                terms.Buyer!=w.Buyer||terms.Keep!=w.Keep||terms.Duration!=w.End-w.Start||terms.Minimum!=w.Minimum||offer.Tick!=w.Start||
                a.ItemId!=w.Item||a.Building.Value!=w.Plant||a.UnitPriceMinor!=w.Price||a.Quantity!=w.Limit||
                w.History.Length!=sales.Count||w.Limit-w.Remaining!=w.History.Sum(h=>h.Units)||
                w.History.Zip(sales).Any(x=>x.First.Tick!=x.Second.Tick||x.First.Tick>=w.End||x.First.Units<=0||
                    x.First.Units!=x.Second.Quantity||x.Second.ItemId!=w.Item||x.Second.AmountMinor!=w.Price*x.First.Units)||
                w.Status!=(EventsOfType("WholesaleExpired",w.Id).Count>0?"Expired":
                    EventsOfType("WholesaleCancelled",w.Id).Count>0?"Cancelled":w.Remaining==0?"Completed":
                    w.Buyer==0 || EventsOfType("WholesaleAccepted",w.Id).Count>0?"Active":"Offered")||
                w.Status is "Active" or "Offered" && Tick>=w.End)
                throw new CheckpointException("InvalidWholesaleOrder");
            foreach(var (pick,sale) in w.History.Zip(sales))
            {
                if (!long.TryParse(sale.ReasonCode,out long buyer) || buyer==w.Seller || !_actors.ContainsKey(buyer) ||
                    w.Buyer!=0 && w.Buyer!=buyer) throw new CheckpointException("InvalidWholesaleBuyer");
                var key=(pick.Tick,_actors[buyer].Account,_actors[w.Seller].Account,sale.AmountMinor);
                if(!postings.TryGetValue(key,out var count)||count<=0||pick.Tick<w.Start||
                    sale.ActorId?.Value!=w.Seller||sale.ReasonCode!=buyer.ToString()||
                    (pick.Vehicle==0 ? sale.CommandId is not {} id || !_seenCommands.TryGetValue(id,out var cmd) ||
                        cmd.ActorId.Value!=buyer || cmd.Action.Kind is not (ActionKind.CollectWholesale or ActionKind.SetSupplyPolicy) :
                        sale.CommandId!=null||!_vehicles.TryGetValue(pick.Vehicle,out var truck)||truck.Owner.Value!=buyer))
                    throw new CheckpointException("InvalidWholesalePayment");
                postings[key]=count-1;
            }
            _wholesale.Add(w.Id,w);
        }
        if(postings.Values.Any(n=>n!=0)||_wholesale.Count!=EventsOfType("WholesaleOffered").Count)throw new CheckpointException("MissingWholesale");
    }
}

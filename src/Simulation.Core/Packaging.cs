namespace Simulation.Core;

// Группа не заменяет товар. Одна коробка имеет один идентификатор во всех складах.
internal sealed record BoxLot(long Id,string Item,long Units,string Hold="");

internal sealed partial class Inventory
{
    internal List<BoxLot>? Boxes {get;set;}
    internal long Packed(string item,string? hold=null) =>
        Boxes?.Where(b=>b.Item==item && (hold==null || b.Hold==hold)).Sum(b=>b.Units)??0;

    // Храним пятые доли объёма. До целого округляется весь склад.
    internal long SavedFifths(IReadOnlyDictionary<string,ItemDefinition> items) =>
        Boxes?.Sum(b=>checked(b.Units*items[b.Item].UnitVolume*2))??0;

    internal long Shipment(string item,long units,long volume,string hold="")
    {
        if(Boxes==null)return checked(units*volume);
        long packed=0;
        foreach(var b in Boxes)
        {
            if(b.Item!=item||b.Hold!=hold)continue;
            if(b.Units>units-packed)break;
            packed+=b.Units;
        }
        return checked((units-packed)*volume+SupplyRules.PackedVolume(packed,volume));
    }

    internal long Fits(string item,long units,long volume,long space)
    {
        if(space<=0||units<=0)return 0;
        if(Boxes==null)return Math.Min(units,space/volume);
        long count=0;
        foreach(var b in Boxes)
        {
            if(b.Item!=item||b.Hold!="")continue;
            if(count+b.Units>units||SupplyRules.PackedVolume(count+b.Units,volume)>space)break;
            count+=b.Units;
        }
        return Math.Min(units,count+(space-SupplyRules.PackedVolume(count,volume))/volume);
    }

    // Переносим запечатанные группы целиком. Вскрытие для частичного отбора
    // не возвращает тару. При продаже из тесного склада остаток можно оставить
    // в той же коробке. Принудительная распаковка всегда требует полного места.
    internal void TakeBoxes(string item,long quantity,string hold,Inventory? target,string? reserve,
        IReadOnlyDictionary<string,ItemDefinition> items,bool retainRemainder=false)
    {
        if(Boxes==null)return;
        foreach(var box in Boxes.Where(b=>b.Item==item && b.Hold==hold).ToArray())
        {
            if(quantity==0)break;
            int index=Boxes.IndexOf(box);
            if(box.Units>quantity)
            {
                Boxes.RemoveAt(index);
                if(retainRemainder || Occupied(items)+Incoming>Capacity)
                {
                    if(reserve!=null)throw new RuleViolation("NoCapacity");
                    Boxes.Insert(index,box with {Units=box.Units-quantity});
                }
                break;
            }
            if(reserve!=null)Boxes[index]=box with { Hold=reserve };
            else
            {
                Boxes.RemoveAt(index);
                if(target!=null)(target.Boxes??=[]).Add(box with { Hold="" });
            }
            quantity-=box.Units;
        }
        if(Boxes.Count==0)Boxes=null;
    }
}

internal sealed partial class EconomyTransaction
{
    public long ChangePacking(long inventory,string item,long units,int size,long id,bool seal)
    {
        var inv=Inventory(inventory);
        Positive(units);
        long requested=units;
        long packed=inv.Packed(item,"");
        if(seal)
        {
            if(units>inv.Free(item)-packed)throw new RuleViolation("NoLooseStock");
            for(long left=units;left>0;left-=size)
                (inv.Boxes??=[]).Add(new(id++,item,Math.Min(size,left)));
        }
        else
        {
            if(units>packed)throw new RuleViolation("NoPackedStock");
            foreach(var box in inv.Boxes!.Where(b=>b.Item==item && b.Hold=="").ToArray())
            {
                inv.Boxes!.Remove(box);
                units-=box.Units;
                if(units<=0)break;
            }
            if(inv.Boxes!.Count==0)inv.Boxes=null;
            CheckSpace(inv,0);
        }
        return seal?requested:requested-units;
    }

    public void MoveHeld(long source,long destination,string key,long units,string? capacity=null)
    {
        var from=Inventory(source);
        var to=Inventory(destination);
        string item=from.Reservations[key].Item;
        if(capacity!=null)ReleaseCapacity(destination,capacity);
        ConsumeReserved(source,key,units,to);
        to.Stock[item]=checked(to.Count(item)+units);
        CheckSpace(to,0);
    }
}

public sealed partial class SimulationEngine
{
    private void PackGoods(ActorState actor,GameAction a)
    {
        int per=SupplyProfile?.PerBox(a.ItemId)??0;
        if(per<=0||a.Quantity is <1 or >1000000||!_economy.Inventories.TryGetValue(a.Source.Value,out var inv)||
            inv.Owner!=actor.Id||DemolitionInventory(inv.Id))
            throw new RuleViolation("NotAvailable");
        var site=_buildings.Values.FirstOrDefault(b=>b.Input==inv.Id||b.Output==inv.Id);
        if(site==null && actor.Inventory!=inv.Id)throw new RuleViolation("NotAvailable");
        long count=(a.Quantity+per-1)/per;
        var tx=_economy.Begin(Tick);
        if(a.Enabled)
        {
            long store=site?.Input??inv.Id;
            long bay=site==null?0:_service.GetValueOrDefault((false,site.Id))?.Bay??0;
            long first=bay==0?0:Math.Min(count,_economy.Inventories[bay].Free("box"));
            if(first>0)tx.RemoveFreeStock(bay,"box",first);
            if(count>first)tx.RemoveFreeStock(store,"box",count-first);
        }
        long changed=tx.ChangePacking(inv.Id,a.ItemId,a.Quantity,per,_nextId,a.Enabled);
        tx.Commit();
        if(a.Enabled)
        {
            Emit("BoxesUsed",actor.Id,site?.Id??actor.Id,"box",count);
            _flows["box"].RecipeInput+=count;
            _nextId+=count;
        }
        Emit(a.Enabled?"GoodsPacked":"GoodsUnpacked",actor.Id,inv.Id,a.ItemId,changed);
    }

    private void ValidatePackaging()
    {
        HashSet<long> ids=[];
        foreach(var inv in _economy.Inventories.Values.Where(i=>i.Boxes!=null))
        {
            foreach(var box in inv.Boxes!)
                if(SupplyProfile==null||box.Id<1000||box.Id>=_nextId||!ids.Add(box.Id)||box.Units<1||
                    box.Units>SupplyProfile.PerBox(box.Item)||!_items.ContainsKey(box.Item))
                    throw new CheckpointException("InvalidPackage");
            foreach(var g in inv.Boxes!.GroupBy(x=>(x.Item,x.Hold)))
            {
                var h=inv.Reservations.GetValueOrDefault(g.Key.Hold);
                if(g.Sum(x=>x.Units)>(g.Key.Hold==""?inv.Free(g.Key.Item):h?.Item==g.Key.Item?h.Quantity:0))
                    throw new CheckpointException("InvalidPackageHold");
            }
        }
        if(ids.Count>EventsOfType("BoxesUsed").Sum(e=>e.Quantity))throw new CheckpointException("ExcessBoxes");
    }
}

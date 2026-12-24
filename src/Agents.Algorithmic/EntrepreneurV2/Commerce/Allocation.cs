using Simulation.Core;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

internal readonly record struct Allocation(long Production,long Safety,long Development,long Contract,long Free)
{
    internal long Liquid(long netPrice,long replacement,long shortage) =>
        Free+(netPrice>replacement+shortage ? Safety : 0);
}

internal static class InventoryPolicy
{
    // Одна смета на товар. Физические holds уже вычтены из Free.
    // Мягкие резервы распределяются по доступным складам только один раз.
    internal static Allocation Split(long stock,long contract,long project,long production,long safety)
    {
        long Take(long count)
        {
            long q=Math.Min(stock,Math.Max(0,count));
            stock-=q;
            return q;
        }
        long signed=Take(contract),own=Take(production),build=Take(project),buffer=Take(safety);
        return new(own,buffer,build,signed,stock);
    }

    private static long Materials(Business b,string item)
    {
        long total=0;
        foreach (var p in b.Memory.Proposals)
        {
            if (p.Goal is not ("OutfitWorkshop" or "ExpandEnterprise" or "UpgradeShop")) continue;
            var building=b.O.Buildings.FirstOrDefault(x=>p.Goal=="UpgradeShop"?
                x.Kind==BuildingKind.Shop && x.Position==p.Site:x.Id.Value==p.Plant);
            if (building==null) continue;
            var type=b.O.BuildingTypes.First(x=>x.Id==building.TypeId);
            var parts=p.Goal=="OutfitWorkshop" ? type.WorkshopOutfit?.Materials :
                type.Levels.FirstOrDefault(x=>x.Level==building.Level+1)?.Materials;
            total+=parts?.Where(x=>x.ItemId==item).Sum(x=>x.Quantity)??0;
        }
        return total;
    }

    internal static long Buffer(Business b,Line l,long lead,long demand)
    {
        var trace=b.Memory.Trade?.Find(l.Product);
        long limit=b.O.Economics?.EnterpriseSupply?.Continuous?.SafetyBatches??1;
        if (demand<=0 || l.Margin<=0 || b.Cash<Investment.WorkingCapital(b)) return 0;
        var last=b.Memory.Supplies.Find(x=>x.Plant==l.Id && l.Recipe.Uses(x.Item));
        long error=last is {Trips:>0}?last.AbsoluteError/last.Trips:0;
        bool scarce=l.Recipe.Ingredients.Any(i=>!b.O.Retail!.Offers.Any(s=>s.Seller!=b.Actor && s.Shelf.Item==i.ItemId && s.CanOrder>=i.Quantity));
        // Единичное отклонение на один такт не требует целой партии сверху.
        long risk=(error+(scarce && trace?.Proven==true ? lead : 0))/Flow.Cycle(l);
        return Math.Min(limit+risk,Math.Min(Flow.Ceil(demand,l.Recipe.OutputQuantity),
            Flow.Ceil(lead+error,Flow.Cycle(l))+1));
    }

    internal static Allocation Evaluate(Business b,string item,long extraStock=0)
    {
        long stock=extraStock;
        foreach (var store in b.O.Inventories)
            if (store.Id==b.Bag.Id || b.O.Enterprises.Any(x=>x.InputId==store.Id || x.OutputId==store.Id))
                stock+=Free(store,item);
        long contract=b.O.OwnDeliveryContracts.Where(d=>d.Supplier.Value==b.Actor && d.ItemId==item &&
            d.ClosedTick==null).Sum(d=>d.UnprovidedQuantity);
        long required=0,safety=0;
        foreach (var l in b.Lines.Where(l=>l.Recipe.Uses(item)))
        {
            var part=l.Recipe.Ingredients.First(i=>i.ItemId==item);
            var last=b.Memory.Supplies.Find(x=>x.Plant==l.Id && x.Item==item);
            long lead=last is {MeanTicks:>0}?last.MeanTicks:b.CrisisTicks;
            long demand=Math.Max(l.Buyers,l.Paid/3)-l.Held;
            long cycles=Math.Min(Flow.Ceil(demand,l.Recipe.OutputQuantity),
                Flow.Ceil(lead-Flow.Remaining(l),Flow.Cycle(l)));
            long space=l.Input.Capacity/l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Volume(i.ItemId));
            long kits=Math.Min(space,Math.Max(l.Workshop.Enabled?1:0,cycles));
            required+=kits*part.Quantity;
            safety+=Math.Min(space-kits,Buffer(b,l,lead,demand))*part.Quantity;
        }
        return Split(stock,contract,Materials(b,item),required,safety);
    }

    internal static void Review(Business b)
    {
        var memory=b.Memory.Trade!;
        if (b.Tick<memory.Review || b.O.Retail==null) return;
        memory.Review=b.Tick+b.CrisisTicks;
        var stats=memory.Stats;
        stats.Samples++;
        foreach (var item in b.Lines.SelectMany(x=>x.Recipe.Ingredients.Select(i=>i.ItemId).Append(x.Product))
                     .Concat(b.O.OwnDeliveryContracts.Where(x=>x.ClosedTick==null).Select(x=>x.ItemId)).Distinct())
        {
            var a=Evaluate(b,item);
            stats.Reserve+=a.Production;
            stats.Safety+=a.Safety;
            stats.Development+=a.Development;
            stats.Committed+=a.Contract+b.O.OwnDeliveryContracts.Where(x=>x.Supplier.Value==b.Actor && x.ItemId==item).Sum(x=>x.Packed);
            stats.Surplus+=a.Free;
            if (b.Lines.Any(x=>x.Recipe.Ingredients.Any(i=>i.ItemId==item && Free(x.Input,item)<i.Quantity))) stats.Lacking++;
        }
    }

    internal static long ExtraDemand(Business b,string item,long batch,long price)
    {
        if (b.Memory.Trade?.Find(item) is not {Proven:true} trace || trace.Price<price || trace.Price<=0) return 0;
        long lot=trace.Target(b.Memory.Market!.Window,batch);
        return Math.Max(0,lot-trace.Shelf);
    }
}

internal static class OwnerCost
{
    // Лучшая доступная альтернатива за время следующего снабжения. При
    // работающей автоматике или запасе до возвращения отвлечение дешевле.
    internal static long Estimate(Business b,long ticks)
    {
        if (ticks<=0) return 0;
        long best=b.Stage>=4?LocalTrade.TimeCost(ticks):0;
        foreach (var l in b.Lines)
        {
            if (!l.Workshop.Enabled || l.Buyers<=0 || b.Preparing(l)) continue;
            long margin=l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
            if (margin<=0) continue;
            long lead=b.Memory.Supplies.Where(s=>s.Plant==l.Id && s.MeanTicks>0)
                .Select(s=>s.MeanTicks).DefaultIfEmpty(b.CrisisTicks).Max();
            long ready=Flow.Remaining(l)+Flow.Cycle(l)*l.Recipe.Ingredients
                .Select(i=>Free(l.Input,i.ItemId)/i.Quantity).DefaultIfEmpty(0).Min();
            long lost=l.Full?ticks:Math.Max(0,ticks-ready);
            if (b.O.Retail?.Routes.Any(r=>!r.Paused && r.DeliveredVolume>0 && r.State is not ("NoDriver" or "NoMoney") &&
                r.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Inventory==l.Input.Id.Value || a.Inventory==l.Output.Id.Value)))==true)
                lost=Math.Max(0,lost-lead);
            long kits=Flow.Ceil(l.Buyers,l.Recipe.OutputQuantity);
            best=Math.Max(best,Math.Min(kits*margin,margin*lost/(Flow.Cycle(l)+lead)));
        }
        return best;
    }

    internal static long Marginal(Business b,long baseline,long extra) =>
        Math.Max(0,Estimate(b,baseline+extra)-Estimate(b,baseline));
}

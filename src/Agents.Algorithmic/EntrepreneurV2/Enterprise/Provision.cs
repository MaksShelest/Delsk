using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static class Provision
{
    internal static bool Accepts(Business b,Line line,string item)
    {
        if (line.Recipe.Uses(item) || item is "box" or "spare" or "lubricant" ||
            b.O.ProductionContent is not {} content || b.O.Development is not {} development) return true;
        var shop=b.O.Buildings.FirstOrDefault(x=>x.InputId==line.Input.Id);
        var type=b.O.BuildingTypes.FirstOrDefault(x=>x.Id==shop?.TypeId);
        return type!=null && (type.Levels.Any(x=>x.Materials.Any(i=>i.ItemId==item)) ||
            type.WorkshopOutfit?.Materials.Any(i=>i.ItemId==item)==true ||
            content.Rules.Modernizations.Any(x=>x.Materials.Any(i=>i.ItemId==item)) ||
            development.Rules.Industries.Any(x=>x.Id==type.Id && x.Products.Any(p=>
                b.O.Map.Recipes.Any(r=>r.Id==p.RecipeId && r.Uses(item)))));
    }

    // Покупка переживает отмену проекта. Источник истины — права выдачи Core.
    // Достаточно одного рейса за частью остатка. Следующее наблюдение уточнит объём.
    internal static void Collect(Business b,Options options)
    {
        if (b.O.Retail is not {} shop || shop.Waiting.Length==0) return;
        var memory=b.Memory.Enterprise!;
        var here=b.O.Participant.Position;
        memory.PickupDelay="OtherPriority";
        foreach (var r in shop.Waiting.Where(x=>x.Buyer==b.Actor && x.Remaining>0)
                     .OrderBy(x=>x.Tick).ThenBy(x=>x.Id).Take(b.Depth))
        {
            string item=r.Item;
            var source=b.Store(new(r.Inventory));
            long age=b.Tick-r.Tick;
            long q=Math.Min(Math.Min(r.Remaining,Free(source,item)),b.Room(b.Bag,item));
            if (q<=0) { memory.PickupDelay=Free(source,item)==0?"Held":"CarrierFull"; continue; }
            long travel=b.Travel(here,r.Position);
            if (travel>=1000000 || b.Memory.Avoid(Options.PathKey(r.Position),b.Tick))
            { memory.PickupDelay="Route"; continue; }
            var line=b.Lines.FirstOrDefault(x=>x.Recipe.Uses(item)) ??
                b.Lines.FirstOrDefault(x=>x.Product==item) ?? b.Lines.FirstOrDefault();
            var dest=line?.Input;
            if (line?.Service is {} bay && item is "box" or "spare" or "lubricant")
                dest=b.Store(new(bay.Inventory));
            // Если проект снят, оставляем место для полного комплекта на входе.
            bool input=line?.Recipe.Uses(item)==true;
            if (line!=null && !input && dest==line.Input)
            {
                long space=dest.Capacity-dest.OccupiedVolume-dest.ReservedCapacity-
                    line.Recipe.Ingredients.Sum(i=>Math.Max(0,i.Quantity-Free(dest,i.ItemId))*b.Volume(i.ItemId));
                if (space<q*b.Volume(item) || !Accepts(b,line,item)) dest=null;
            }
            if (dest==null && line?.Product==item && !line.Full && b.Room(line.Output,item)>line.Recipe.OutputQuantity)
                dest=line.Output;
            if (dest==null || b.Room(dest,item)==0)
                dest=b.O.Buildings.Where(x=>x.Kind==BuildingKind.Warehouse).Select(x=>b.Store(x.InputId))
                    .FirstOrDefault(x=>b.Room(x,item)>0);
            if (dest!=null) q=Math.Min(q,b.Room(dest,item));
            if (q<=0 || dest==null && !b.Orders(item).Any() && line!=null)
            { memory.PickupDelay="DestinationFull"; continue; }
            long ticks=travel+Flow.Handling(b,q*b.Volume(item));
            var actions=At(here,r.Position,Transfer(source,b.Bag,item,q));
            if (dest!=null)
            {
                ticks+=b.Travel(r.Position,dest.Position)+Flow.Handling(b,q*b.Volume(item));
                actions=[..actions,..At(r.Position,dest.Position,Transfer(b.Bag,dest,item,q))];
            }
            string why=input?"PaidInput":"Unclaimed";
            long value=q*Math.Min(r.Price,b.Base(item));
            if(b.Stage>=2 && dest!=null && line!=null &&
                PickupRoutes.Paid(b,options,line,source,dest,item,q,ticks,value))continue;
            // С возрастом растёт приоритет освобождения оборотного капитала,
            // но не цена уже оплаченного товара и не бухгалтерский доход.
            int weight=b.Settings.ProductionWeight*(int)(1+Math.Min(12,age/Math.Max(ticks,b.CrisisTicks)));
            options.Add(line,"CollectPaid",why,item,r.Remaining,age,value,0,ticks,0,actions,
                $"receipt:{r.Id}",weight);
        }
    }

    internal static long Dispatchable(Business b,ControllerInventory source,string item,long quantity)
    {
        if (quantity<=0) return 0;
        long promised=b.O.OwnDeliveryContracts.Where(d=>d.Supplier.Value==b.Actor && d.ClosedTick==null &&
            d.ItemId==item).Sum(d=>d.UnprovidedQuantity);
        if (promised==0) return quantity;
        // Выдача, уже оплаченная покупателем, не является запасом поставщика.
        long other=b.O.Inventories.Where(i=>i.Id!=source.Id && (i.Id==b.Bag.Id ||
            b.O.Enterprises.Any(x=>x.OutputId==i.Id))).Sum(i=>Free(i,item));
        return Math.Max(0,quantity-Math.Max(0,promised-other));
    }

    internal static long Lead(Business b,Line l,string item,long load,long normal)
    {
        var stock=b.O.Inventories.Where(i=>i.Id!=l.Input.Id && Free(i,item)>0 &&
            !b.O.OwnLogistics.Any(t=>t.CargoInventory==i.Id) && !b.Memory.Avoid(Options.PathKey(i.Position),b.Tick))
            .OrderByDescending(i=>i.Id==b.Bag.Id).ThenByDescending(i=>Free(i,item)).FirstOrDefault();
        if (stock==null || load<=0) return normal;
        long units=Math.Min(Free(stock,item),load);
        long work=Flow.Handling(b,units*b.Volume(item));
        long trip=b.Travel(b.O.Participant.Position,stock.Position)+b.Travel(stock.Position,l.Input.Position)+
            (stock.Id==b.Bag.Id?work:2*work);
        if (trip>=1000000) return normal;
        var history=b.Memory.Supplies.Find(x=>x.Plant==l.Id && x.Item==item);
        return trip+b.Settings.DecisionIntervalTicks+
            (history is {Trips:>0}?Math.Min(trip,history.AbsoluteError/history.Trips):0);
    }

    internal static long Incoming(Business b,Line l,string item,long deadline,long lead) =>
        b.O.OwnDeliveryContracts.Where(d=>d.ClosedTick==null && d.Buyer==b.O.Participant.Id &&
            d.DestinationInventory==l.Input.Id && d.ItemId==item && d.DeadlineTick<=b.Tick+Math.Max(deadline,lead))
            .Sum(d=>d.RemainingQuantity);

    internal static long Balanced(Business b,Line line,string item,long kits)
    {
        foreach (var part in line.Recipe.Ingredients)
        {
            if (part.ItemId==item) continue;
            long stock=Free(line.Input,part.ItemId);
            long near=stock+Free(b.Bag,part.ItemId)+Incoming(b,line,part.ItemId,0,b.CrisisTicks);
            if (near<part.Quantity && !Flow.CanObtain(b,part.ItemId)) return 0;
            // Запас второго компонента и место для одного дополнительного комплекта.
            long buffer=b.Forecast!=null && near>=part.Quantity && line.Buyers>line.Held+line.Recipe.OutputQuantity &&
                Flow.CanObtain(b,part.ItemId) ? 2 : 1;
            if (b.Plan!=null && Flow.CanObtain(b,part.ItemId) && line.Paid>0)
                buffer=Math.Max(buffer,Math.Min(kits,b.Bag.Capacity/b.Volume(item)/
                    line.Recipe.Ingredients.First(i=>i.ItemId==item).Quantity));
            if (b.Balanced && Flow.CanObtain(b,part.ItemId))
                buffer=Math.Max(buffer,b.Batches.GetValueOrDefault(line.Workshop.Id));
            kits=Math.Min(kits,near/part.Quantity+buffer);
        }
        return kits;
    }

    internal static bool Pressure(Business b,Line l) => l.Full || l.InProcess &&
        b.Room(l.Output,l.Product)<l.Recipe.OutputQuantity &&
        Flow.Remaining(l)<=b.Travel(b.O.Participant.Position,l.Output.Position)+
            Flow.Handling(b,l.Recipe.OutputQuantity*b.Volume(l.Product))+b.Settings.DecisionIntervalTicks;
}

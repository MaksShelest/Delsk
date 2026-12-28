using Simulation.Core;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

// Сроки относительные, объёмы в штуках. Для остановленного цеха считаем
// потребность при возобновлении работы, иначе у него никогда не будет спроса.
internal readonly record struct Shortage(Line Line, string Item, long Batch, long Stock, long Deadline,
    long Lead, long Target, long Expected, long Value)
{
    internal long Missing => Math.Max(0,Target-Stock-Expected);
    internal bool Urgent => Stock<Batch && Deadline<=Lead;
}

internal static class Flow
{
    internal static bool CheckOtherInputs(bool plan, bool operations, bool industrial, long paid) =>
        industrial ? paid>0 : !plan && !operations;

    internal static long Ceil(long n,long d) => n<=0 ? 0 : 1+(n-1)/Math.Max(1,d);
    internal static long Rate(Line l) => Math.Max(1,
        (l.Workshop.ProductivityPercent>0 ? l.Workshop.ProductivityPercent : 100)*(l.Service?.Efficiency??100)/100);
    internal static long Cycle(Line l) => Ceil(l.Recipe.FullStaffTicks*100,Rate(l));
    internal static long Remaining(Line l) => l.InProcess ? Ceil(l.Workshop.WorkRequired-l.Workshop.WorkDone,Rate(l)) : 0;
    internal static long Handling(Business b,long volume) =>
        1+Ceil(volume,b.O.Economics?.Handling.PersonalVolumePerTick??10);

    // Первая партия, которой не хватит свободного запаса. Соседние цеха
    // конкурируют за один склад в порядке срока и идентификатора.
    internal static long Deadline((long At,long Cycle,long Quantity)[] consumers,long stock)
    {
        if (consumers.Length==1) return consumers[0].At+stock/consumers[0].Quantity*consumers[0].Cycle;
        long lo=0, hi=consumers.Min(c=>c.At+stock/c.Quantity*c.Cycle);
        while (lo<hi)
        {
            long mid=lo+(hi-lo)/2;
            long used=consumers.Sum(c=>c.At>mid ? 0 : (1+(mid-c.At)/c.Cycle)*c.Quantity);
            if (used>stock) hi=mid; else lo=mid+1;
        }
        return lo;
    }

    private static long Lead(Business b,Line l,string item,long load)
    {
        long volume=load*b.Volume(item);
        var origin=l.Input.Position;
        var source=b.O.Inventories.Where(i=>i.Id!=l.Input.Id && Free(i,item)>0)
            .OrderBy(i=>AlgorithmicController.Distance(b.O.Map,origin,i.Position)).FirstOrDefault();
        var site=source==null ? b.O.Resources.Where(r=>r.ItemId==item && r.Stock>r.Reserved && Execution.Manual(b.O,r))
            .MinBy(r=>AlgorithmicController.Distance(b.O.Map,origin,r.Position)) : null;
        Cell pickup=source?.Position??site?.Position??b.O.ProductionContent?.Terminal??origin;
        long trip=b.Travel(b.O.Participant.Position,pickup)+b.Travel(pickup,origin);
        long estimate=trip+Handling(b,volume)+(site==null ? Handling(b,volume) : b.O.Map.HarvestTicksPerUnit*load);
        var last=b.Memory.Supplies.Find(x=>x.Plant==l.Id && x.Item==item);
        return Math.Max(estimate, last?.MeanTicks??0)+b.Settings.DecisionIntervalTicks;
    }

    internal static IEnumerable<Shortage> Needs(Business b,Line[] lines)
    {
        var active=lines.Where(l=>!l.Full && !b.Preparing(l) && l.Blocker!="NoBoxes" && l.Margin>0)
            .OrderBy(Remaining).ThenBy(l=>l.Workshop.Id).ToArray();
        foreach (var group in active.SelectMany(l=>l.Recipe.Ingredients.Select(i=>(Line:l,Part:i)))
                     .GroupBy(x=>x.Part.ItemId))
        {
            var l=group.First().Line;
            var input=l.Input;
            string item=group.Key;
            long batch=group.Sum(x=>x.Part.Quantity);
            long stock=Free(input,item);
            long load=b.Bag.Capacity/b.Volume(item);
            long lead=Lead(b,l,item,load);
            var ops=b.Memory.Enterprise;
            if (ops!=null) lead=Provision.Lead(b,l,item,load,lead);
            var uses=group.Select(x=>(Remaining(x.Line),Cycle(x.Line),x.Part.Quantity)).ToArray();
            long deadline=Deadline(uses,stock);
            long safety=b.O.Economics?.EnterpriseSupply?.Continuous?.SafetyBatches??1;
            if (b.Forecast!=null && l.Margin>0)
            {
                var history=b.Memory.Supplies.Find(x=>x.Plant==l.Id && x.Item==item);
                long error=history is {Trips:>0} ? Ceil(history.AbsoluteError,history.Trips) : 0;
                // Время очереди на решение и отклонения подвозов входят в горизонт заранее.
                lead+=Math.Min(lead,error+2*b.Settings.DecisionIntervalTicks);
                if (l.Buyers>l.Held+l.Recipe.OutputQuantity) safety=Math.Max(safety,Ceil(lead,Cycle(l)));
            }
            long target=0, value=0;
            Dictionary<string,long>? planned=ops!=null && uses.Length>1 ? [] : null;
            foreach (var (line,part) in group)
            {
                var r=line.Recipe;
                long demand=Math.Max(line.Buyers,line.Paid/3)-line.Held;
                if (line.Workshop.CompletedBatches==0 && b.O.ProvincialProgram is {Status:"Open"})
                    demand=Math.Max(demand,r.OutputQuantity);
                long saleable=Ceil(demand,r.OutputQuantity);
                if (b.PlansSeries(line)) saleable=Math.Max(saleable,b.Batches.GetValueOrDefault(line.Workshop.Id));
                if (saleable==0) continue;
                long volume=r.Ingredients.Sum(i=>i.Quantity*b.Volume(i.ItemId));
                long buffer=b.Memory.Trade!=null ? InventoryPolicy.Buffer(b,line,lead,demand) : safety;
                long horizon=Ceil(lead-Remaining(line),Cycle(line))+buffer;
                if (b.Forecast!=null && demand>r.OutputQuantity && !line.Full)
                {
                    long freeLoad=b.Room(b.Bag,item);
                    long cargo=Math.Min(Ceil(lead,Cycle(line))+1,freeLoad/part.Quantity);
                    horizon=Math.Max(horizon,Math.Max(cargo,safety));
                }
                if (buffer>safety && saleable>horizon-buffer+safety && b.Memory.Trade is {} memory)
                {
                    memory.Stats.Adapted++;
                    memory.Example(b.Tick,"Buffer",line.Product,saleable,safety,buffer);
                }
                if (b.Stage>=3 && line.Workshop.CompletedBatches>0 && line.Paid>0)
                {
                    long capital=Math.Max(0,b.Cash-b.Reserve)/Math.Max(1,line.BatchCost+
                        r.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)));
                    horizon=Math.Min(capital,Math.Max(horizon,Ceil(lead*2,Cycle(line))));
                }
                long kits=Math.Min(saleable,Math.Min(input.Capacity/volume,Math.Max(1,horizon)));
                // За недостающий комплект платим только один раз. Под следующий
                // компонент сохраняем место даже при частичной разгрузке.
                if (b.Plan!=null)
                {
                    if (line.Workshop.CompletedBatches==0 && b.O.ProvincialProgram is {Status:"Open"})
                        kits=1;
                    else kits=ProductionPlan.Target(b,line,part,kits,lead);
                    if (kits==0 && line.Margin>0 && line.Held<r.OutputQuantity &&
                        b.Cash>=line.BatchCost && r.Ingredients.All(i=>CanObtain(b,i.ItemId))) kits=1;
                    kits=Provision.Balanced(b,line,item,kits);
                }
                else if (ops!=null) kits=Provision.Balanced(b,line,item,kits);

                // До первой оплаты V12 ограничивает пробную партию. После неё
                // проверяет комплектность. У V10 и V11 достаточно Provision.Balanced.
                if (b.Industry!=null && line.Paid==0 && (!b.PlansSeries(line) || b.Batches.GetValueOrDefault(line.Workshop.Id)<=1))
                    kits=Math.Min(kits,Math.Max(0,2-line.Held/r.OutputQuantity));
                if (CheckOtherInputs(b.Plan!=null,ops!=null,b.Industry!=null,line.Paid))
                foreach (var other in r.Ingredients.Where(i=>i.ItemId!=item))
                {
                    long available=Free(input,other.ItemId);
                    if (!b.Cooperative && !b.PlansSeries(line) || !CanObtain(b,other.ItemId))
                        kits=Math.Min(kits,available/other.Quantity+1);
                    if (available<other.Quantity && !CanObtain(b,other.ItemId)) kits=0;
                }
                long units=Math.Min(kits*part.Quantity,Ceil(saleable*part.Quantity,
                    active.Count(x=>x.Product==line.Product)));
                if (ops!=null && units>0)
                {
                    long whole=Math.Min(kits,Ceil(units,part.Quantity))*part.Quantity;
                    long prior=planned?.GetValueOrDefault(line.Product)??0;
                    units=Math.Min(whole,Math.Max(0,saleable*part.Quantity-prior));
                    if (planned!=null) planned[line.Product]=prior+units;
                }
                target+=units;
                // Вклад материала пропорционален его доле в комплекте.
                // Зарплата, упаковка, налог и содержание уже входят в BatchCost.
                long basis=r.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
                value+=line.Margin*units*b.Base(item)/Math.Max(1,basis);
            }
            if (target==0 && ops==null) continue;
            long room=b.Room(input,item);
            foreach (var other in active.SelectMany(x=>x.Recipe.Ingredients).Where(i=>i.ItemId!=item).GroupBy(i=>i.ItemId))
                room-=Ceil(Math.Max(0,other.Sum(i=>i.Quantity)-Free(input,other.Key))*b.Volume(other.Key),b.Volume(item));
            long wanted=Math.Min(target,stock+Math.Max(0,room));
            long due=Freight.Expected(b,l,item,deadline,lead);
            if (ops!=null)
            {
                due+=Provision.Incoming(b,l,item,deadline,lead);
                ops.Forecast(b,l,item,stock,deadline,lead,due,wanted);
            }
            long shortfall=wanted-stock-due;
            if (shortfall<=0 || deadline>lead+safety*Cycle(l) && stock>=batch) continue;
            if ((b.Cooperative || b.ForecastOrders) && Series.Wait(shortfall,batch,stock,deadline,lead,b.Living!.ReviewTicks)) continue;
            yield return new(l,item,batch,stock,deadline,lead,wanted,due,Math.Max(1,value*shortfall/target));
        }
    }

    internal static bool CanObtain(Business b,string item) =>
        b.O.Inventories.Any(i=>Free(i,item)>0) ||
        b.O.Resources.Any(r=>r.ItemId==item && r.Stock>r.Reserved && Execution.Manual(b.O,r)) ||
        b.Settings.TradeEnabled && (b.O.ProductionContent?.Imports.Any(x=>x.ItemId==item && x.Remaining>0)==true ||
            b.O.Retail?.Offers.Any(x=>x.Seller!=b.Actor && x.Shelf.Item==item && x.CanOrder>0)==true);
}

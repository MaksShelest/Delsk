using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

// Порог окупаемости — первая допустимая загрузка, для которой затраты
// на единицу ниже доступной альтернативы. Сравнение включает неделимые рейсы.
internal static class WholesalePlanning
{
    internal static long Minimum(long from,long to,long reference,Func<long,long> landed)
    {
        if (from<=0 || to<from || reference<=0) return 0;
        for (long n=from;n<=to;n++)
            if ((Int128)reference*n>landed(n)) return n;
        return 0;
    }

    internal static void Record(Business b,WholesaleOrder w,long need,long minimum,long capacity,long reference,long ticks,string outcome)
    {
        var p=b.Plan!;
        p.Note(outcome);
        var row=new LotReview(b.Tick,w.Id,w.Item,need,minimum,capacity,w.Price,reference,ticks,outcome);
        int i=p.Lots.FindIndex(x=>x.Contract==w.Id);
        if (i<0) BusinessMemory.Keep(p.Lots,row,32);
        else p.Lots[i]=row;
    }

    internal static bool Evaluate(Business b,Line l,Options options,ControllerInventory dest,WholesaleView v,
        long missing,long have,long load,long budget,long limit,long alternative,long deadline,long idle,Func<long,long> benefit)
    {
        var w=v.Order;
        if (w.Status is not ("Offered" or "Active")) return false;
        b.Plan!.Note("Considered");
        long minimum=Math.Min(w.Minimum,w.Remaining);
        long capacity=Math.Min(w.Remaining,Math.Min(missing,b.Room(dest,w.Item)));
        long duration=0;
        void Note(string code,long q=0) => Record(b,w,missing,q,capacity,alternative,duration,code);
        if (capacity<minimum) { Note("Unneeded"); return false; }
        if (w.Price>limit) { Note("Unprofitable"); return false; }
        if (budget/w.Price<minimum) { Note("Money"); return false; }
        if (w.Status=="Active" && v.Available<minimum) { Note("Stock"); return false; }
        long walk=b.Travel(b.O.Participant.Position,w.Position)+b.Travel(w.Position,dest.Position);
        if (walk>=1000000 || b.Memory.Avoid(Options.PathKey(w.Position),b.Tick))
        { Note("Transport"); return false; }
        long unit=b.Volume(w.Item);
        long delay=w.Status=="Offered"?1+b.Settings.DecisionIntervalTicks:0;
        long Time(long q)=>walk+delay+2*Handling(b,q*unit);
        var history=b.Memory.Supplies.Find(x=>x.Plant==l.Id && x.Item==w.Item);
        long risk=history is {Trips:>0}?Ceil(history.AbsoluteError,history.Trips):0;
        long batches=l.Recipe.Ingredients.FirstOrDefault(x=>x.ItemId==w.Item)?.Quantity??1;
        long horizon=b.O.Economics?.EnterpriseSupply?.InvestmentHorizonTicks??24000;
        long Holding(long q)=>Ceil(q*w.Price*Ceil(have+q,batches)*Cycle(l),horizon);
        long Landed(long q)
        {
            long ticks=Time(q)+risk;
            return q*w.Price+Holding(q)+(b.Cooperative ?
                Math.Max(b.TradeTime(Time(q)),idle*Math.Max(0,ticks-deadline)) :
                LocalTrade.TimeCost(ticks)+idle*Math.Max(0,ticks-deadline));
        }
        long max=Math.Min(capacity,budget/w.Price);
        if (w.Status=="Active") max=Math.Min(max,v.Available);
        long hand=Math.Min(load,max);
        duration=Time(hand);
        long reference=Math.Min(alternative,benefit(max)/max);
        if (w.Status=="Offered" && max>hand && b.Settings.LogisticsEnabled && b.O.Fleet is {} fleet)
        {
            foreach (var job in b.O.OwnLogistics.Where(x=>x.VehicleId>0 && x.EnterpriseId==l.Plant.Id && x.Trip==null))
            {
                if (fleet.Vehicles.FirstOrDefault(x=>x.Vehicle.Id==job.VehicleId && x.Vehicle.Driver==0) is not {} truck ||
                    b.O.EmploymentGroups.FirstOrDefault(x=>x.Id==job.GroupId) is not {} driver ||
                    b.O.Retail!.Routes.Any(x=>x.Vehicle==job.VehicleId && x.State!="Completed" && !x.Paused)) continue;
                long n=Math.Min(max,truck.Model.CapacityVolume/unit);
                if (n<=hand || n<minimum) continue;
                if (Circuit.Price(b,truck,driver.WageMinor,n*unit,risk,truck.Position,w.Position,dest.Position) is not {} path ||
                    b.Tick+delay+path.Ticks>=w.End || budget<n*w.Price+path.Expense) continue;
                long firstTruck=Minimum(minimum,n,reference,q=>q*w.Price+Holding(q)+path.Expense+
                    idle*Math.Max(0,path.Ticks+delay-deadline));
                if (firstTruck==0) continue;
                Record(b,w,missing,firstTruck,n,reference,path.Ticks,"TruckQuote");
                options.Add(l,"AcceptWholesale","VehicleLot",w.Item,missing,have,benefit(n),n*w.Price+path.Expense,1,0,
                    [new(ActionKind.AcceptWholesale,ContractId:w.Id)],key:"accept:"+w.Id);
                return true;
            }
        }
        long first=Minimum(minimum,hand,reference,Landed);
        // Когда кузов доступен, проверяем полную партию независимо от объёма сумки.
        if (w.Status=="Active" && max>hand && b.Settings.LogisticsEnabled &&
            PickupRoutes.Purchase(b,options,l,dest,w.Item,missing,have,w.Id,w.Price,max,w.Position,true,
                Math.Min(benefit(max),reference*max),w.End))
        { Note("TruckCandidate",minimum); return true; }
        if (hand<minimum || b.Tick+duration>=w.End) { Note("Transport"); return false; }
        if (first==0 || Landed(hand)>=hand*reference) { Note("Unprofitable"); return false; }
        if (w.Status=="Offered")
        {
            Note("Viable",first);
            options.Add(l,"AcceptWholesale","EconomicLot",w.Item,missing,have,benefit(hand),hand*w.Price,1,0,
                [new(ActionKind.AcceptWholesale,ContractId:w.Id)],key:"accept:"+w.Id);
        }
        else Note("Available",first);
        return true;
    }

    // Скидка на самовывоз покрывается экономией отпуска и хранения.
    // Цена продажи не может нарушить нижнюю границу продавца.
    internal static long BulkPrice(long reference,long ceiling,long floor,long quantity,long batch,long savings)
    {
        if (quantity<2*batch || reference<=floor) return 0;
        long discount=Math.Min(10,Math.Min(2+quantity/batch,100*savings/Math.Max(1,quantity*reference)));
        if (discount<2) return 0;
        long price=Math.Max(floor,(reference*(100-discount)+99)/100);
        return price<=ceiling && price*100<=reference*98 ? price : 0;
    }

    internal static void StandingNeed(Business b,Options options,Line l,string item,long count,long held,
        long ceiling,long benefit,long alternative,long deadline)
    {
        long target=count+held;
        long lot=l.Recipe.Ingredients.FirstOrDefault(x=>x.ItemId==item)?.Quantity??0;
        var history=b.Memory.Supplies.Find(x=>x.Plant==l.Id && x.Item==item);
        long fee=history is {Trips:>0}?Ceil(b.Cooperative ? b.TradeTime(history.MeanTicks) : LocalTrade.TimeCost(history.MeanTicks),count):0;
        long maximum=Math.Min(ceiling,alternative-fee);
        if (maximum<=0) return;
        long reference=b.Base(item);
        bool bulk=(b.Balanced || b.Stable && Series.Repeated(b,l)) && lot>0 && count>=2*lot && l.Paid>0 && deadline>0;
        if (bulk)
            maximum=Math.Min(maximum,(reference*(100-Math.Min(10,2+count/lot))+99)/100);
        bool repeat=lot>0 && target>lot && l.Paid>0 && history is {Trips:>=2} && maximum>=b.Base(item)
            && !b.O.Equipment.Any(m=>m.Deployed==true && b.O.Resources.Any(r=>r.Position==m.Position && r.ItemId==item));
        long trigger=Math.Max(lot,Ceil(Math.Max(history?.MeanTicks??0,deadline),Cycle(l))*lot);
        StockTarget? policy=repeat?new(target,Math.Min(target-1,trigger)):null;
        long floor=Math.Max(b.Reserve,l.BatchCost+b.Reserve);
        options.Add(l,"RequestWholesale",bulk?"BulkBid":repeat?"ConsumptionRate":"PublicNeed",item,count,held,
            Math.Min(benefit,count*maximum),0,1,0,[new(ActionKind.PublishNeed,ItemId:item,Quantity:target,
                MaximumPriceMinor:maximum,WageMinor:floor,Enabled:repeat,StockTarget:policy)]);
    }

    internal static void Review(Business b,Options options)
    {
        var m=b.O.Retail!;
        foreach (var n in m.Demand.Where(n=>n.Buyer==b.Actor && n.Automatic))
        {
            var lines=b.Lines.Where(l=>l.Recipe.Uses(n.Item)).ToArray();
            if (lines.Length==0 || lines.All(l=>!l.Workshop.Enabled || l.Full || l.Buyers<=l.Held ||
                l.Price<=LocalTrade.Cost(b,l) || b.Cash<l.BatchCost+b.Reserve) ||
                m.Wholesale.Any(w=>w.Order.Buyer==b.Actor && w.Order.Item==n.Item && w.Order.Status=="Active"))
                options.Add(null,"CancelNeed","Reassess",n.Item,0,0,n.Ceiling,0,1,0,
                    [new(ActionKind.PublishNeed,ItemId:n.Item)]);
        }
        foreach (var w in m.Wholesale.Where(x=>x.Order.Buyer==b.Actor && x.Order.Status is "Offered" or "Active"))
        {
            if (b.Lines.Any(l=>l.Recipe.Uses(w.Order.Item) && l.Buyers>l.Held && !l.Full) ||
                m.Service.Any(s=>s.Parts.Any(p=>p.Item==w.Order.Item && p.Due>0))) continue;
            if (b.Plan!.Lots.Any(x=>x.Contract==w.Order.Id && x.Outcome=="Unneeded")) continue;
            Record(b,w.Order,0,0,0,0,0,"Unneeded");
        }
    }
}

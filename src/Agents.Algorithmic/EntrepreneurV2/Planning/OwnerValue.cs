namespace Agents.Algorithmic;

// Мера упущенной возможности в копейках, без проводки. Курс неизменен
// в пределах одного решения. Покупки капитала не добавляем обратно в доход.
internal sealed record OwnerValue(long PerMinute,long Net,long Busy,long Tasks,long Urgent,long Samples)
{
    internal long Cost(long ticks) => Flow.Ceil(Math.Max(0,ticks)*PerMinute,60);

    internal static OwnerValue Measure(Business b)
    {
        var windows=b.Portfolio!.Windows;
        Span<long> rates=stackalloc long[12];
        int n=0;
        long occupied=0,work=0,paid=0;
        for(int i=windows.Count-1;i>=0 && n<rates.Length;i--)
        {
            var w=windows[i];
            if(w.Count!=250) continue;
            rates[n++]=w.BalanceChange*60/250;
            occupied+=250-w.Available-w.Blocked;
            work+=w.Interventions;
            paid+=w.Paid;
        }
        // Неполные окна, включая первое решение после создания мира.
        if(b.Stable || b.Cooperative || b.Balanced)
        {
            // Доход автоматического цеха не является ставкой владельца.
            // Берём предельную прибыль доступной ручной операции за её срок.
            long available=0,urgentTasks=0;
            foreach(var l in b.Lines)
            {
                if(b.Preparing(l) || !l.Workshop.Enabled || l.Workshop.Staff<l.Recipe.MinimumStaff) continue;
                long margin=l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
                if(margin<=0) continue;
                bool blocked=Series.Pressure(b,l);
                bool manual=l.Recipe.Ingredients.Any(i=>Business.Free(l.Input,i.ItemId)<i.Quantity) &&
                    l.Buyers>l.Held && l.Plant.Delegation?.Policy is not {Supply:true,Paused:false};
                bool sale=Business.Free(l.Output,l.Product)>0 && b.Orders(l.Product).Any();
                if(!manual && !sale) continue;
                if(blocked || manual) urgentTasks++;
                long trip=b.Travel(b.O.Participant.Position,l.Input.Position)+
                    b.Travel(l.Output.Position,b.O.ProductionContent!.Terminal);
                if(trip>=1000000) continue;
                long ticks=trip+2*Flow.Handling(b,l.Recipe.OutputQuantity*b.Volume(l.Product));
                available=Math.Max(available,margin*60/Math.Max(ticks,Flow.Cycle(l)));
            }
            long share=n==0 ? 100 : occupied*100/(250*n);
            long rate=Personal(available,share,urgentTasks);
            return new(rate,available,share,work,urgentTasks,n);
        }
        if(n<4 || b.Portfolio.Cooperative) return new(1000,0,0,work,0,n);
        rates[..n].Sort();
        long median=(rates[(n-1)/2]+rates[n/2])/2;
        long net=Math.Max(0,Math.Min(median,paid*60/(250*n)));
        long busy=occupied*100/(250*n);
        long urgent=0;
        foreach(var l in b.Lines)
            if(l.Stalled>=b.CrisisTicks || l.Workshop.ReasonCode=="NoOutputSpace") urgent++;
        return new(Rate(net,busy,work,n,urgent),net,busy,work,urgent,n);
    }

    internal static long Personal(long marginPerMinute,long busy,long urgent) =>
        Math.Max(0,marginPerMinute)*(urgent>0?100:Math.Clamp(busy,0,100))/100;

    internal static long Rate(long net,long busy,long work,long samples,long urgent)
    {
        // Пассивную выручку не считаем отдачей личного труда. При простой
        // замене свободного времени дополнительный заработок равен нулю.
        if(work==0 || busy<=0) return 0;
        long share=Math.Min(100,work*100/Math.Max(1,2*samples));
        long use=Math.Min(100,busy+(urgent>0 ? 10 : 0));
        return Math.Max(0,net)*use*share/10000;
    }
}

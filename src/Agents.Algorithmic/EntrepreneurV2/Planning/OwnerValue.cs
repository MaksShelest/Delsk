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
        if(n<4) return new(1000,0,0,work,0,n);
        rates[..n].Sort();
        long median=(rates[(n-1)/2]+rates[n/2])/2;
        long net=Math.Max(0,Math.Min(median,paid*60/(250*n)));
        long busy=occupied*100/(250*n);
        long urgent=0;
        foreach(var l in b.Lines)
            if(l.Stalled>=b.CrisisTicks || l.Workshop.ReasonCode=="NoOutputSpace") urgent++;
        return new(Rate(net,busy,work,n,urgent),net,busy,work,urgent,n);
    }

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

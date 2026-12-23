using Simulation.Core;

namespace Agents.Algorithmic;

public sealed record ForecastSettings(int HorizonPeriods=3,int ConfidencePercent=55,bool CapAtBase=false)
{
    internal void Validate()
    {
        if (HorizonPeriods is <1 or >8 || ConfidencePercent is <1 or >95)
            throw new ArgumentException("Горизонт V9 от 1 до 8 периодов, порог доверия от 1 до 95%");
    }
}

internal sealed record DemandWindow(string Item,long Rate100,int Evidence,long LastPaid);
internal readonly record struct MarketOutlook(long City,long Business,long Ceiling,long Confidence,long Competitors,
    long Spot,long Deadline,long OwnRate,string Source)
{
    // Открытый остаток учитывается один раз. После срока остаётся только прогноз.
    internal long Volume(long arrival) => Math.Max(City,arrival<=Deadline ? Spot : 0)+Business;
    internal bool IsBusiness => Business>0 && City==0 && Spot==0;
    internal long Target(long arrival,long lead,long interval,long capacity,long shelf)
    {
        long pace=Flow.Ceil(OwnRate*lead,interval);
        long target=Math.Min(capacity,Math.Max(Volume(arrival),pace));
        return Math.Max(0,target-shelf);
    }
}

// Окно продаж уже ограничено Core. Память хранит только сглаженный темп,
// доверие и дату для каждого товара. Остатки активных заявок читаются заново.
internal sealed class ForecastMemory(ForecastSettings settings)
{
    public ForecastSettings Settings { get; init; } = settings;
    public long Through { get; set; }
    public long Interval { get; set; } = 100;
    public List<DemandWindow> Windows { get; init; } = [];

    internal bool Valid()
    {
        Settings.Validate();
        return Interval>0 && Through>=0 && Windows.Count<=32 && Windows.Select(x=>x.Item).Distinct().Count()==Windows.Count &&
            Windows.All(x=>x.Rate100>=0 && x.Evidence is >=0 and <=12 && x.LastPaid>=0 && x.LastPaid<=Through);
    }

    internal void Observe(RetailView market)
    {
        if (market.ConsumerSignals.IsDefaultOrEmpty || market.ConsumerSignals[0].ThroughTick<=Through) return;
        Interval=market.ConsumerSignals[0].ThroughTick-Through;
        Through=market.ConsumerSignals[0].ThroughTick;
        foreach (var s in market.ConsumerSignals)
        {
            var f=s.Sales;
            int index=Windows.FindIndex(x=>x.Item==f.Item);
            var prior=index<0 ? new DemandWindow(f.Item,0,0,0) : Windows[index];
            long paid=f.LocalUnits+f.ImportUnits;
            // Отсутствие предложения — слабое свидетельство. Отказ по деньгам не капитализируем.
            long periods=Math.Max(1,s.Periods-(f.Pending>0 ? 1 : 0));
            long rate=(100*paid+20*f.NoStock)/periods;
            long smoothed=prior.Rate100==0 ? rate : (prior.Rate100*2+rate*3)/5;
            long evidence=Math.Min(s.Periods,Math.Min(12,f.ImportDeals+f.LocalDeals));
            int confidence=(int)Math.Min(evidence,prior.Evidence+1);
            var updated=new DemandWindow(f.Item,smoothed,confidence,paid>0?Through:prior.LastPaid);
            if (index<0) BusinessMemory.Keep(Windows,updated,32);
            else Windows[index]=updated;
        }
    }

    internal MarketOutlook Estimate(Business b,string item)
    {
        if (b.O.Retail is not {} market) return default;
        var s=market.ConsumerSignals.IsDefault ? null : market.ConsumerSignals.FirstOrDefault(x=>x.Sales.Item==item);
        var order=market.ConsumerOrders.IsDefault ? null : market.ConsumerOrders.FirstOrDefault(x=>x.Item==item);
        var window=Windows.Find(x=>x.Item==item);
        var trace=b.Memory.Trade?.Find(item);
        var trial=b.Memory.Enterprise?.Evidence.Find(x=>x.Item==item);
        long rivals=0, competing=0, low=long.MaxValue;
        foreach (var offer in market.Offers)
        {
            if (offer.Seller==b.Actor || !offer.Shelf.Open || offer.Shelf.Item!=item || offer.Units<=0) continue;
            rivals++;
            low=Math.Min(low,offer.Shelf.Price);
            competing+=offer.Units;
        }
        long funded=0, bid=0;
        foreach (var buyer in market.Demand)
        {
            if (buyer.Buyer==b.Actor || buyer.Item!=item || buyer.Funded<=0) continue;
            funded+=buyer.Funded;
            bid=bid==0 ? buyer.Ceiling : Math.Min(bid,buyer.Ceiling);
        }
        long interval=Interval;
        long own=trace is {Sales:>0} && b.Tick-trace.LastSold<b.Memory.Market!.Window
            ? Flow.Ceil(trace.Units*interval,trace.Sales*Math.Max(interval,trace.BetweenSales)) : 0;
        long evidence=window?.Evidence??0;
        long confidence=Math.Min(95,25+65*evidence/(2+evidence)+Math.Min(15,own*4));
        if (funded>0) confidence=Math.Max(confidence,75);
        if (order?.Payable>0) confidence=Math.Max(confidence,65);
        confidence=confidence*4/(4+(trial?.Misses??0));
        long potential=Flow.Ceil((window?.Rate100??0)*Settings.HorizonPeriods,100);
        if (s?.DemandChange<0) potential=potential*3/4;
        if (s?.Sales is {LocalUnits:0,ImportUnits:0,NoStock:0}) potential=0;
        // Выкладка конкурента уменьшает и свободный рынок, и ожидаемую долю.
        long city=Flow.Ceil(Math.Max(0,potential-competing),2+rivals);
        long spot=Flow.Ceil(order?.Payable??0,1+rivals);
        long trade=Flow.Ceil(funded,1+rivals);
        long terminal=b.O.ProductionContent?.Rules.Imports.FirstOrDefault(i=>i.ItemId==item)?.UnitPriceMinor??0;
        long door=Flow.Ceil(terminal*(100+(b.O.Economics?.Industry?.LogisticsPercent??0)),100);
        long normal=s?.MeanImportMinor??s?.MeanLocalMinor??door;
        long ceiling=city>0 && normal>0 ? normal : order?.Ceiling??normal;
        if (order!=null && order.Ceiling<ceiling) spot=0;
        if (door>0) ceiling=Math.Min(ceiling,door);
        if (trade>0) ceiling=city+spot==0 ? bid : Math.Min(ceiling,bid);
        if (low<long.MaxValue) ceiling=Math.Min(ceiling,low+low/20);
        if (Settings.CapAtBase) ceiling=Math.Min(ceiling,b.Base(item));
        string source=spot>0?"Active":trade>0?"Funded":own>0?"OwnSales":s?.Sales.ImportUnits>0?"PaidImport":
            s?.Sales.LocalUnits>0?"LocalSales":s?.Sales.NoStock>0?"Unserved":"None";
        return new(city,trade,ceiling,confidence,rivals,spot,order?.Expires??0,own,source);
    }
}

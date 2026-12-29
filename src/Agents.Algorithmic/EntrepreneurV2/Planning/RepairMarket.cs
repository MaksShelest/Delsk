using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

// Публичный остаток заявки не является продажей. Повторно считаем только
// прирост обеспеченного количества. Собственный расход включает долг один раз.
internal sealed record RepairPeriod(long Period,long Own,long Orders);
internal sealed class RepairMarket
{
    public List<RepairPeriod> Periods {get;init;}=[];
    public Dictionary<long,long> Visible {get;init;}=[];
    public long Accrued {get;set;}
    public long NextOffer {get;set;}
    public long NextReview {get;set;}
    internal bool Valid()=>Accrued>=0 && NextOffer>=0 && NextReview>=0 && Periods is {Count:<=5} &&
        Periods.All(p=>p is {Period:>=0,Own:>=0,Orders:>=0}) &&
        Periods.Zip(Periods.Skip(1)).All(p=>p.First.Period<p.Second.Period) &&
        Visible is {Count:<=128} && Visible.All(p=>p.Key>0 && p.Value>=0);

    internal void Observe(long tick,long actor,long accrued,IEnumerable<Need> requests,long minimum)
    {
        long period=tick/1000;
        Periods.RemoveAll(p=>p.Period<=period-5);
        if(Periods.Count==0 || Periods[^1].Period<period) Periods.Add(new(period,0,0));
        long orders=0;
        // Выбывшая заявка не доказывает покупку. Новая публикация того же
        // остатка без промежуточного покрытия также не увеличивает прогноз.
        foreach(var n in requests)
        {
            if(n.Buyer==actor || n.Item!="spare" || n.Ceiling<minimum) continue;
            orders+=Math.Max(0,n.Funded-Visible.GetValueOrDefault(n.Buyer));
            Visible[n.Buyer]=n.Funded;
        }
        var p=Periods[^1];
        Periods[^1]=p with {Own=p.Own+Math.Max(0,accrued-Accrued),Orders=p.Orders+orders};
        Accrued=accrued;
    }

    internal (long Own,long External) Rate(long competitors)
    {
        // Только завершённые интервалы. Один всплеск, сколь угодно большой,
        // не финансирует второе предприятие.
        int n=Periods.Count-1;
        if(n<2) return default;
        long own=0,orders=0;
        int local=0,external=0;
        for(int i=0;i<n;i++)
        {
            var p=Periods[i];
            if(p.Own>0) local++;
            if(p.Orders>0) external++;
            own+=p.Own;
            orders+=p.Orders;
        }
        return (local>=2 ? own/n : 0,external>=2 ? orders/n/(1+competitors) : 0);
    }

    // Уведомляем продавцов обычной командой. Резерв поставки, склад у
    // терминала и купленный самовывоз по-прежнему принадлежат покупателю.
    internal void Request(Business b,Options options)
    {
        var market=b.O.Retail!;
        if(b.Tick<NextOffer || !b.Settings.TradeEnabled || b.O.ProductionContent==null) return;
        NextOffer=b.Tick+b.Living!.ReviewTicks;
        if (b.Lines.Any(l=>l.Product=="spare" || l.Recipe.Uses("spare") ||
            !l.Plant.SupplyPlans.IsDefaultOrEmpty && l.Plant.SupplyPlans.Any(x=>x.ItemId=="spare"))) return;
        long due=market.Service.Where(s=>s.Kind is "plant" or "vehicle")
            .Sum(s=>s.Parts.FirstOrDefault(x=>x.Item=="spare")?.Due??0);
        var current=market.Demand.FirstOrDefault(x=>x.Buyer==b.Actor && x.Item=="spare");
        if(current is {Automatic:true} or {UntilTick:>0}) return;
        if(due==0)
        {
            if(current is {Quantity:>0})
                options.Add(null,"CancelNeed","ServiceCovered","spare",0,0,1,0,1,0,
                    [new(ActionKind.PublishNeed,ItemId:"spare")]);
            return;
        }
        long stock=b.O.Inventories.Sum(i=>i.Stock.FirstOrDefault(s=>s.ItemId=="spare")?.Quantity??0);
        long price=b.Base("spare");
        long ask=b.O.ProductionContent.Rules.Imports.FirstOrDefault(x=>x.ItemId=="spare")?.UnitPriceMinor??price;
        long reserve=Investment.WorkingCapital(b);
        long target=Math.Min(due,Math.Min(stock+Math.Max(0,b.Cash-reserve)/price,b.Bag.Capacity/b.Volume("spare")));
        long missing=target-stock;
        if(missing<=0 || current?.Quantity==missing || ask<=price ||
            market.Waiting.Any(x=>x.Item=="spare") || market.Routes.Any(r=>r.Plan.Stops.Any(s=>
                s.Actions.Any(a=>a.Purchase!=null && a.Item=="spare")))) return;
        options.Add(null,"RequestWholesale","MaintenanceDue","spare",missing,stock,
            (ask-price)*missing,0,1,0,[new(ActionKind.PublishNeed,ItemId:"spare",Quantity:target,
                MaximumPriceMinor:price,WageMinor:reserve)]);
    }
}

using Simulation.Core;

namespace Agents.Algorithmic;

internal sealed record Observation(string Item,long At,long Price,long Sent,long Sold,long Revenue,long Duration,
    long Expense,long Result,int Failures,bool Trial,string Reason);

internal sealed record Placement(long Shop,string Item,long Quantity,long Price,long SoldBefore,long RevenueBefore,
    long SentAt,long UnitCost,long Budget,bool Trial)
{
    public bool Opening {get;set;}
    public long Stocked {get;set;}
    public long FirstSale {get;set;}
    public long UnitsPaid {get;set;}
    public long Receipts {get;set;}
    public bool Discounted {get;set;}
}

internal sealed class MarketStats
{
    public long Started {get;set;}
    public long Completed {get;set;}
    public long Success {get;set;}
    public long NoSales {get;set;}
    public long TrialUnits {get;set;}
    public long TrialSold {get;set;}
    public long TrialGross {get;set;}
    public long TrialExpense {get;set;}
    public long TrialResult {get;set;}
    public long Markdowns {get;set;}
    public long Repeat {get;set;}
    public long Regular {get;set;}
    public long Restocked {get;set;}
    public long Withdrawn {get;set;}
    public long Interrupted {get;set;}
    public long Compared {get;set;}
    public long LocalDelivered {get;set;}
    public long ImportDelivered {get;set;}
    public long LocalBetter {get;set;}
    public long TimeToSale {get;set;}
    public long WithSales {get;set;}
}

// Память принадлежит экземпляру контроллера. Входом служат собственные чеки и наблюдения.
internal sealed class MarketMemory
{
    public string Style {get;}
    public Placement? Active {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Placement? Companion {get;set;}
    public List<Observation> History {get;init;}=[];
    public MarketStats Stats {get;init;}=new();
    public long NextRequest {get;set;}
    public long NextTrial {get;set;}
    public long FailedShop {get;set;}
    public long FailedUntil {get;set;}

    public MarketMemory(string style)
    {
        if (!Known(style)) throw new ArgumentException("Неизвестный стиль торговли V5");
        Style=style;
    }

    internal static bool Known(string style)=>style is "off" or "conservative" or "standard" or "active";
    internal int Window=>Style switch {"conservative"=>1000,"active"=>500,_=>800};
    internal int Exposure=>Style switch {"conservative"=>3,"active"=>12,_=>7};
    internal int Pause=>Style switch {"conservative"=>1200,"active"=>360,_=>700};
    internal bool Valid()=>Known(Style) && NextRequest>=0 && NextTrial>=0 && History.Count<=24 &&
        History.All(h=>h.Sent>0 && h.Sold>=0 && h.Sold<=h.Sent && h.At>=0 && h.Price>0 && h.Failures>=0) &&
        Stats.Success>=0 && Stats.Completed>=Stats.Success && Stats.Started>=Stats.Completed &&
        (Companion==null || Companion is {Quantity:>0,Price:>0,UnitCost:>=0,Budget:>=0,SentAt:>=0} && Companion.Item!=Active?.Item) &&
        (Active==null || Active is {Quantity:>0,Price:>0,UnitCost:>=0,Budget:>=0,SentAt:>=0});
    internal Observation? Last(string item,long tick)=>History.LastOrDefault(x=>x.Item==item && tick-x.At<=3600);

    internal void Feedback(ControllerObservation o,Intent plan,int step,bool accepted)
    {
        var a=plan.Steps[step];
        if (!accepted)
        {
            if (a.Kind==ActionKind.BuyGoods) { FailedShop=a.Building.Value; FailedUntil=o.Tick+120; }
            if (plan.Goal=="ParallelTrial" && Companion is {Stocked:0})
            { Companion=null; Stats.Interrupted++; }
            if (plan.Goal is "Trial" or "StockShelf" && Active is {Stocked:0})
            { Active=null; Stats.Interrupted++; NextTrial=o.Tick+120; }
            return;
        }
        if (a.Kind==ActionKind.PublishNeed && a.Quantity>0) NextRequest=a.NeedUntilTick+60;
        if (plan.Goal=="Reprice" && (Companion?.Item==a.ItemId?Companion:Active) is {} target)
        { target.Discounted=true; Stats.Markdowns++; }
        if (plan.Goal=="Withdraw" && a.Kind==ActionKind.SetShelf) Stats.Withdrawn++;
    }

    internal void Selected(Business b,Intent plan)
    {
        if (plan.Goal=="ParallelTrial")
        {
            Companion=PlacementFor(b,plan) with {Trial=true};
            return;
        }
        if (plan.Goal is not ("Trial" or "StockShelf") || b.O.Retail is not {} market) return;
        Active=PlacementFor(b,plan);
    }

    internal static Placement PlacementFor(Business b,Intent plan)
    {
        var market=b.O.Retail!;
        var last=plan.Steps[^1];
        var shop=b.O.Buildings.First(x=>x.InputId==last.Destination);
        var listing=market.Offers.FirstOrDefault(x=>x.Shelf.Shop==shop.Id.Value && x.Shelf.Item==last.ItemId);
        long price=plan.Steps.FirstOrDefault(a=>a.Kind==ActionKind.SetShelf)?.UnitPriceMinor??listing!.Shelf.Price;
        return new(shop.Id.Value,last.ItemId,last.Quantity,price,listing?.Sold??0,listing?.Revenue??0,
            b.Tick,plan.Details.Cost/last.Quantity,plan.Details.Available,plan.Goal=="Trial") {Opening=listing==null};
    }

    internal void Observe(ControllerObservation o,EnterpriseMemory? ops=null)
    {
        ObserveOne(o,ops,false);
        if (Companion==null) return;
        var primary=Active;
        Active=Companion;
        ObserveOne(o,ops,true);
        Companion=Active;
        Active=primary;
    }

    private void ObserveOne(ControllerObservation o,EnterpriseMemory? ops,bool combined)
    {
        if (Active is not {} a || o.Retail is not {} m) return;
        var shelf=m.Offers.FirstOrDefault(x=>x.Shelf.Shop==a.Shop && x.Shelf.Item==a.Item);
        // Продажи накапливаются по паре лавка–товар даже после снятия полки.
        // Фиксируем базу при открытии, пока первая перевозка ещё не началась.
        if (a.Opening && shelf!=null)
        {
            Active=a=a with {SoldBefore=shelf.Sold,RevenueBefore=shelf.Revenue,Opening=false};
        }
        long sold=Math.Clamp((shelf?.Sold??a.SoldBefore)-a.SoldBefore,0,a.Quantity);
        if (a.Stocked==0)
        {
            if (sold+(shelf?.Units??0)<a.Quantity)
            {
                if (o.Tick-a.SentAt>Window) { Stats.Interrupted++; Active=null; NextTrial=o.Tick+120; }
                return;
            }
            a.Stocked=o.Tick;
            var prior=Last(a.Item,o.Tick);
            Stats.Restocked++;
            if (combined && ops!=null) ops.Stats.JointLots++;
            if (a.Trial) { Stats.Started++; Stats.TrialUnits+=a.Quantity; if (prior!=null) Stats.Repeat++; }
            else if (prior is {Trial:true,Result:>0}) Stats.Regular++;
        }
        if (shelf!=null)
        {
            a.UnitsPaid=sold;
            a.Receipts=Math.Max(0,shelf.Revenue-a.RevenueBefore);
        }
        else sold=a.UnitsPaid;
        if (sold>0 && a.FirstSale==0)
        {
            a.FirstSale=o.Tick;
            Stats.WithSales++;
            Stats.TimeToSale+=o.Tick-a.Stocked;
        }
        if (sold<a.Quantity && shelf!=null) return;
        long gross=a.Receipts;
        long ownerTicks=combined?1+Flow.Ceil(a.Quantity*o.Map.Items.First(x=>x.Id==a.Item).UnitVolume,
            o.Economics?.Handling.PersonalVolumePerTick??10)*2:a.Stocked-a.SentAt;
        // Альтернативная стоимость занятого времени и проданных единиц. Остаток остаётся активом.
        long expense=ownerTicks+sold*a.UnitCost+(o.Economics?.Industry?.TaxOn(gross).Tax??0);
        long result=gross-expense;
        bool success=result>0 && sold*2>=a.Quantity;
        int failures=success?0:Math.Min(8,1+(Last(a.Item,o.Tick)?.Failures??0));
        BusinessMemory.Keep(History,new(a.Item,o.Tick,shelf?.Shelf.Price??a.Price,a.Quantity,sold,gross,
            o.Tick-a.Stocked,expense,result,failures,a.Trial,
            success?"Paid":sold==0?"NoSales":result<=0?"Loss":"Slow"),24);
        if (ops!=null)
        {
            MarketEvidence.Learn(o,ops,History[^1]);
            var row=ops.Evidence.First(x=>x.Item==a.Item);
            row.Offered=m.Demand.Where(d=>d.Buyer!=o.Participant.Id.Value && d.Item==a.Item).Sum(d=>d.Funded);
        }
        if (a.Trial)
        {
            Stats.Completed++;
            Stats.TrialSold+=sold;
            Stats.TrialGross+=gross;
            Stats.TrialExpense+=expense;
            Stats.TrialResult+=result;
            if (success) Stats.Success++;
            if (sold==0) Stats.NoSales++;
            NextTrial=o.Tick+(success?60:Pause*Math.Max(1,failures));
        }
        Active=null;
    }
}

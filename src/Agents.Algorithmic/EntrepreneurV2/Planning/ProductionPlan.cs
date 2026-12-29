using System.Collections.Immutable;
using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

internal sealed record AnnouncedPart(long Actor,string Item,long Until);
internal sealed record ObservationWindow(string Item,long Period,long Short,long Samples,long Bids,long LastId,
    long PublicNeed,long Components);
internal sealed record LineSample(long Id,long At,long Count,long Recent,long Elapsed);
internal sealed record LotReview(long Tick,long Contract,string Item,long Need,long BreakEven,long Capacity,
    long Price,long Reference,long Ticks,string Outcome);

// Память принадлежит одному предпринимателю. Окно хранит частоту дефицита на своей
// витрине и независимые волны публичного спроса, а не сумму снимков одной заявки.
internal sealed class ProductionMemory
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GrowthMemory? Industry {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AnnouncedPart>? Rivals {get;set;}
    public List<ObservationWindow> Observations { get; init; }=[];
    public List<LineSample> Activity { get; init; }=[];
    public List<LotReview> Lots { get; init; }=[];
    public Dictionary<string,long> Decisions { get; init; }=new(StringComparer.Ordinal);
    public long ReviewAt { get; set; }
    public long CarrierReview { get; set; }
    public long InvestAt { get; set; }
    public string? Sector { get; set; }
    public long FixedCost { get; set; }
    public long ProjectValue { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RepairMarket? Repairs {get;set;}
    public long Kit { get; set; }
    public string? Component { get; set; }
    public long KitUnits { get; set; }

    internal bool Valid() => (Rivals==null || Rivals.Count<=32 &&
        Rivals.All(r=>r.Actor>0 && r.Item is "drive" or "prochip" && r.Until>=0)) &&
        Repairs?.Valid()!=false && Industry?.Valid()!=false && Observations.Count<=192 && Activity.Count<=64 && Lots.Count<=32 &&
        Decisions.Count<=64 && Decisions.All(x=>x.Key.Length<=50 && x.Value>=0) &&
        Observations.All(x=>x.Samples>=x.Short && x.Short>=0 && x.Period>=0 && x.PublicNeed>=0 && x.Components>=0 && x.Bids>=0) &&
        Activity.All(x=>x.Count>=0 && x.At>=0 && x.Elapsed>=0) && KitUnits>=0 && CarrierReview>=0 && ReviewAt>=0;
    internal void Note(string code)
    {
        if (Decisions.Count<64 || Decisions.ContainsKey(code)) Decisions[code]=Decisions.GetValueOrDefault(code)+1;
    }

    private ImmutableArray<RecipeDefinition> original,estimates;
    private ProductionTrial? scale;
    internal ImmutableArray<RecipeDefinition> Estimates(ImmutableArray<RecipeDefinition> recipes,ProductionTrial trial)
    {
        if (original==recipes && trial==scale) return estimates;
        original=recipes;
        scale=trial;
        return estimates=[..recipes.Select(r=>r with {FullStaffTicks=trial.Ticks(r.FullStaffTicks)})];
    }
    internal long Next(string id,ProductionTrial trial,long completed) =>
        trial.Ticks(original.First(r=>r.Id==id).FullStaffTicks,completed);

    internal void Observe(Business b)
    {
        var o=b.O;
        if (o.Retail is not {} market) return;
        if (market.Kit is not {Status:"Open"} k || k.Id!=Kit || b.Tick>=k.Expires)
        { Kit=0; Component=null; KitUnits=0; }
        if (b.Tick<ReviewAt) return;
        ReviewAt=b.Tick+(o.Economics?.EnterpriseSupply?.Continuous?.ReviewTicks??b.Settings.DecisionIntervalTicks);
        if (b.Stable)
        {
            long accrued=market.Service.Where(s=>s.Kind is "plant" or "vehicle").SelectMany(s=>s.Parts)
                .Where(x=>x.Item=="spare").Sum(x=>x.Used+x.Due);
            (Repairs??=new()).Observe(b.Tick,b.Actor,accrued,market.Demand,b.Base("spare"));
        }
        if (b.Development && o.Economics?.Industry?.City?.Policy?.Exchange is {} exchange)
            ObserveIntentions(b.Tick,b.Actor,market.Kit,exchange.Period);
        long period=b.Tick/250;
        Observations.RemoveAll(x=>period-x.Period>=6);
        foreach (var e in o.Enterprises)
        foreach (var w in e.Workshops)
        {
            int i=Activity.FindIndex(x=>x.Id==w.Id);
            if (i<0) BusinessMemory.Keep(Activity,new(w.Id,b.Tick,w.CompletedBatches,0,0),64);
            else if (b.Tick-Activity[i].At>=250)
                Activity[i]=new(w.Id,b.Tick,w.CompletedBatches,w.CompletedBatches-Activity[i].Count,b.Tick-Activity[i].At);
        }
        foreach (var item in o.Map.Recipes.Select(x=>x.OutputItem).Distinct(StringComparer.Ordinal))
        {
            long need=market.Demand.Where(d=>d.Buyer!=b.Actor && d.Item==item).Sum(d=>d.Funded);
            long publicOrders=market.InstitutionalOrders.Where(x=>x.Status=="Open" && x.Deadline>b.Tick && x.Item==item)
                .Sum(x=>Math.Min(x.Remaining,x.Held/Math.Max(1,x.Ceiling)));
            long gap=market.ConsumerOrders.IsDefault?0:market.ConsumerOrders.Where(x=>x.Item==item).Sum(x=>x.Payable);
            long id=Observations.LastOrDefault(x=>x.Item==item)?.LastId??0;
            long bids=0,last=id;
            foreach (var order in o.CapitalOffers)
                if (order.ItemId==item && order.Id>id && (order.ExpiresAtTick??long.MaxValue)>b.Tick)
                {
                    last=Math.Max(last,order.Id);
                    bids+=Math.Max(0,order.RemainingQuantity-order.RequestedQuantity);
                }
            bool missed=gap>0 && market.Offers.Any(x=>x.Seller==b.Actor && x.Shelf.Open &&
                x.Shelf.Item==item && x.Units==0 && x.Shelf.Price>0);
            int index=Observations.FindIndex(x=>x.Item==item && x.Period==period);
            var prior=index<0?new ObservationWindow(item,period,0,0,0,0,0,0):Observations[index];
            var next=prior with {Samples=prior.Samples+1,Short=prior.Short+(missed?1:0),LastId=last,
                Bids=prior.Bids+bids,PublicNeed=Math.Max(prior.PublicNeed,publicOrders),Components=Math.Max(prior.Components,need)};
            if (index<0) BusinessMemory.Keep(Observations,next,192);
            else Observations[index]=next;
        }
    }

    // Объявление говорит о возможной конкуренции. Оно не подтверждает выпуск.
    internal void ObserveIntentions(long tick,long actor,PublicKit? kit,long period)
    {
        Rivals?.RemoveAll(r=>r.Until<=tick);
        if (kit is not {Status:"Open",Intentions.IsDefaultOrEmpty:false} || tick>=kit.Expires) return;
        foreach (var intent in kit.Intentions)
        {
            if (intent.Participant==actor || intent.Item is not ("drive" or "prochip")) continue;
            Rivals??=[];
            Rivals.RemoveAll(r=>r.Actor==intent.Participant && r.Item==intent.Item);
            BusinessMemory.Keep(Rivals,new(intent.Participant,intent.Item,kit.Expires+2*period),32);
        }
    }

    // Прогноз на 250 тиков. Вес 3:2:1 для недавнего, среднего и длинного темпа.
    internal static long Pace(long recent,long two,long six) => Ceil(18*recent+6*two+six,36);
    internal (long Buyers,long Price) Forecast(Business b,RecipeDefinition r,long buyers,long price,CapitalOfferView[] orders)
    {
        string item=r.OutputItem;
        long a=0,c=0,d=0;
        foreach (var sale in b.Memory.Sales)
        {
            long age=b.Tick/250-sale.Period;
            if (sale.Item!=item || age>=6) continue;
            if (age==0) a+=sale.Units;
            if (age<2) c+=sale.Units;
            d+=sale.Units;
        }
        long own=Pace(a,c,d);
        long shortfalls=0,samples=0,pulses=0,volume=0,components=0;
        foreach (var x in Observations)
        {
            if (x.Item!=item) continue;
            long weight=6-(b.Tick/250-x.Period);
            if (weight<=0) continue;
            samples+=x.Samples*weight;
            shortfalls+=x.Short*weight;
            if (x.Bids+x.PublicNeed>0) { pulses++; volume+=x.Bids+x.PublicNeed; }
            components=Math.Max(components,x.Components);
        }
        var market=b.Outlook(item);
        long lead=r.FullStaffTicks+b.Settings.DecisionIntervalTicks;
        long ready=b.Tick+lead;
        long feasible=orders.Where(x=>(x.CutoffTick??x.ExpiresAtTick??long.MaxValue)>ready)
            .Sum(x=>Math.Max(0,x.RemainingQuantity-x.RequestedQuantity));
        long nominal=orders.Sum(x=>x.RemainingQuantity);
        long local=Math.Max(market.Volume(ready)*market.Confidence/100,own+own*shortfalls/Math.Max(1,samples));
        long potential=Math.Max(feasible,pulses>=2?Ceil(volume,6):0);
        // Публичный остаток и прогноз одной волны не складываются.
        buyers=Math.Max(Math.Max(0,buyers-nominal)+feasible,Math.Max(local,components/(1+market.Competitors))+potential);
        if (Component==item && KitUnits>0 && b.O.Retail!.Kit is {} kit &&
            kit.Parts.FirstOrDefault(x=>x.Item==item) is {} part && kit.Expires>ready)
        { buyers=Math.Max(buyers,KitUnits); price=Math.Max(price,part.Price); }
        if (buyers>0 && price==0) price=market.Ceiling>0?market.Ceiling:b.Base(item);
        return (buyers,price);
    }

    internal bool CanReplicate(Business b,Line l) =>
        Activity.Find(x=>x.Id==l.Workshop.Id) is {Elapsed:>0} state &&
        state.Recent*Cycle(l)*2>=state.Elapsed && l.Blocker!="NoInputs" && l.Paid>0 && l.Buyers>l.Held;
}

internal static class ProductionPlan
{
    // План не резервирует товар Core. Распределяем спрос и деньги один раз между
    // цехами, сначала закрывая подтверждённые продажи и текущие обязательства.
    internal static void Allocate(Business b)
    {
        long cash=Math.Max(0,b.Cash-b.Reserve-b.Lines.Where(l=>l.InProcess).Sum(l=>l.BatchCost));
        var units=new Dictionary<string,long>(StringComparer.Ordinal);
        foreach (var l in b.Lines.OrderByDescending(x=>x.Paid>0).ThenByDescending(x=>x.Margin/Cycle(x)).ThenBy(x=>x.Workshop.Id))
        {
            if (l.Full || b.Preparing(l)) continue;
            var r=l.Recipe;
            long committed=b.O.OwnDeliveryContracts.Where(d=>d.Supplier.Value==b.Actor && d.ClosedTick==null &&
                d.ItemId==l.Product && (!b.ForecastOrders || d.DeadlineTick>b.Tick))
                .Sum(d=>b.ForecastOrders ? Math.Min(d.UnprovidedQuantity,(d.DeadlineTick-b.Tick)/Cycle(l)*r.OutputQuantity)
                    : d.UnprovidedQuantity);
            long demand=Math.Max(committed,l.Buyers)-l.Held-units.GetValueOrDefault(l.Product);
            long materials=r.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
            long cost=l.BatchCost+materials;
            long batches=Math.Min(Ceil(demand,r.OutputQuantity),cash/Math.Max(1,cost));
            if (l.Margin<=materials && l.Paid==0 && committed==0) batches=Math.Min(1,batches);
            // Без подтверждённых серий оставляем только пробную партию.
            if (l.Paid==0 && committed==0 && l.Buyers<2*r.OutputQuantity) batches=Math.Min(1,batches);
            if (batches<=0) continue;
            // Для разовой продажи оставляем короткое пополнение. Серия
            // требует либо обязательства, либо повторных продаж с маржой.
            if (b.Stable && (committed>l.Held+units.GetValueOrDefault(l.Product) ||
                l.Margin>materials && Series.Repeated(b,l)))
                b.FundSeries(l);
            batches=b.PlansSeries(l) ? Series.Forecast(b,l,Math.Max(0,committed-units.GetValueOrDefault(l.Product)),
                batches,cash/Math.Max(1,cost)).Target : b.Cooperative && Series.Repeated(b,l) && !r.Ingredients.IsEmpty ?
                Series.Plan(b,l,committed,batches,cash/Math.Max(1,cost)) : Math.Min(batches,Ceil(250,Cycle(l)));
            if (batches<=0) continue;
            b.Batches[l.Workshop.Id]=batches;
            units[l.Product]=units.GetValueOrDefault(l.Product)+batches*r.OutputQuantity;
            cash-=batches*cost;
        }
    }

    internal static long Target(Business b,Line l,MaterialCost part,long kits,long lead)
    {
        var history=b.Memory.Supplies.Find(x=>x.Plant==l.Id && x.Item==part.ItemId);
        long error=history is {Trips:>0}?Ceil(history.AbsoluteError,history.Trips):0;
        long exposure=lead+Math.Min(lead,error)+b.Settings.DecisionIntervalTicks;
        long cycles=1+Ceil(exposure,Cycle(l));
        long lot=b.Bag.Capacity/b.Volume(part.ItemId)/part.Quantity;
        if (l.Paid>0 && l.Margin>0)
            cycles=Math.Max(cycles,Math.Min(2*cycles,lot));
        long allocated=b.Batches.GetValueOrDefault(l.Workshop.Id);
        long volume=l.Recipe.Ingredients.Sum(i=>b.Volume(i.ItemId)*i.Quantity);
        return Math.Min(l.Input.Capacity/volume,b.PlansSeries(l) || b.Cooperative && Series.Repeated(b,l) ?
            allocated : Math.Min(allocated,Math.Max(kits,cycles)));
    }
}

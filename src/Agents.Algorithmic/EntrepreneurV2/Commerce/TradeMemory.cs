using Simulation.Core;

namespace Agents.Algorithmic;

// Публичный интерес, чеки своей полки и двусторонние поставки — три разных сигнала.
// Даже при пустой полке наблюдаем запросы, но не накапливаем время хранения.
internal sealed class DemandTrace(string item)
{
    public string Item { get; init; }=item;
    public long Seen { get; set; }
    public long Offered { get; set; }
    public long Empty { get; set; }
    public long LastSold { get; set; }
    public long BetweenSales { get; set; }
    public long Price { get; set; }
    public long Requests { get; set; }
    public long Funded { get; set; }
    public long Sales { get; set; }
    public long Units { get; set; }
    public long Revenue { get; set; }
    public long SoldBefore { get; set; }
    public long RevenueBefore { get; set; }
    public long Shelf { get; set; }
    public long Refilled { get; set; }
    public long AwaitingSale { get; set; }
    public long Missing { get; set; }
    public long SupplyPrice { get; set; }
    public long LastDemand { get; set; }
    public long LastBuyer { get; set; }
    public long LastObservation { get; set; }
    public bool Listed { get; set; }
    public long Stored { get; set; }
    public bool Proven => Sales>=2 && Units>0 && Revenue>0;
    internal long Target(long window,long batch)
    {
        if (!Proven || Offered>=window || batch<=0) return 0;
        long pace=Flow.Ceil(Units,Sales);
        long step=Math.Min(Sales-1,window/Math.Max(1,BetweenSales));
        long lot=Math.Min(batch,pace+Math.Min(step,pace));
        return Math.Max(0,lot*(window-Offered)/window);
    }

    internal void Sold(long tick,long q,long minor)
    {
        if (q<=0 || minor<=0) return;
        // Выдача частями по одному договору добавляется только после закрытия.
        if (LastSold!=tick)
        {
            if (Sales>0) BetweenSales=(BetweenSales*(Sales-1)+tick-LastSold)/Sales;
            Sales++;
        }
        LastSold=tick;
        Units+=q;
        Revenue+=minor;
        Offered=0;
        Price=minor/q;
    }
}

internal sealed record TradeExample(long Tick,string Event,string Item,long Quantity,long Estimate,long Actual=0);
internal sealed class CommerceStats
{
    public long Combined { get; set; }
    public long ExtraDone { get; set; }
    public long Skipped { get; set; }
    public long Replanned { get; set; }
    public long SavedEstimate { get; set; }
    public long Reserve { get; set; }
    public long Safety { get; set; }
    public long Committed { get; set; }
    public long Development { get; set; }
    public long Surplus { get; set; }
    public long Lacking { get; set; }
    public long Samples { get; set; }
    public long EmptyTicks { get; set; }
    public long InStockTicks { get; set; }
    public long Stale { get; set; }
    public long Refilled { get; set; }
    public long Placed { get; set; }
    public long SoldAfter { get; set; }
    public long Adapted { get; set; }
    public long Declined { get; set; }
    public long OpportunityMinor { get; set; }
    public long ForecastGross { get; set; }
    public long ReceivedGross { get; set; }
    public long ExpectedTicks { get; set; }
    public long ElapsedTicks { get; set; }
    public long Settled { get; set; }
    public long UrgentOffers { get; set; }
    public long DeferredOffers { get; set; }
    public long UrgentPremium { get; set; }
}
internal sealed record CostForecast(long Negotiation,long Ticks,long Opportunity,long Gross,long Delay=0);
internal sealed class TradeMemory
{
    public const int Limit=32;
    public bool SeparateTrips { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Specialize {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AnnouncedRetail {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool LimitSurplus {get;set;}
    public List<DemandTrace> Goods { get; init; }=[];
    public List<CostForecast> Quotes { get; init; }=[];
    public List<TradeExample> Examples { get; init; }=[];
    public CommerceStats Stats { get; init; }=new();
    public Tour? Route { get; set; }
    public long NextSample { get; set; }
    public long Fade { get; set; }
    public long Review { get; set; }
    public long Seen { get; set; }=-1;
    public long NextDispatch { get; set; }
    public long NextRestock { get; set; }
    public long NextShop { get; set; }
    public bool Valid() => Goods.Count<=Limit && Quotes.Count<=8 && Examples.Count<=24 &&
        Goods.Select(x=>x.Item).Distinct().Count()==Goods.Count && Goods.All(x=>x.Units>=0 && x.Price>=0 &&
            x.Offered>=0 && x.Sales>=0 && x.Shelf>=0 && x.Seen>=0 && x.AwaitingSale>=0 && x.Item.Length>0) &&
        Quotes.All(x=>x.Ticks>=0 && x.Gross>=0 && x.Negotiation>0) && NextDispatch>=0 &&
        (Route==null || Route.Valid());

    internal void Example(long at,string name,string item,long q,long estimate,long actual=0)
    {
        if (Examples.Count(x=>x.Event==name)<3)
            BusinessMemory.Keep(Examples,new(at,name,item,q,estimate,actual),24);
    }
    internal DemandTrace? Find(string item)=>Goods.Find(x=>x.Item==item);
    internal DemandTrace Track(string item,long tick)
    {
        var row=Find(item);
        if (row==null)
        {
            if (Goods.Count==Limit) Goods.Remove(Goods.MinBy(x=>x.Seen)!);
            Goods.Add(row=new(item));
        }
        row.Seen=tick;
        return row;
    }

    internal void Observe(ControllerObservation o,long window)
    {
        if (Seen>=o.Tick || o.Retail is not {} m) return;
        var me=o.Participant.Id;
        if (o.Tick>=Fade)
        {
            Goods.RemoveAll(x=>o.Tick-x.Seen>4*window);
            foreach (var row in Goods)
            {
                row.Requests/=2; row.Funded/=2; row.Missing/=2;
                if (o.Tick-row.LastSold>=window)
                {
                    row.Units/=2; row.Sales/=2; row.Revenue/=2;
                }
            }
            Fade=o.Tick+window;
        }
        foreach (var n in o.Negotiations)
        {
            if (n.CreatedTick<=Seen || n.Current.Terms.Seller!=me) continue;
            var t=n.Revisions[0].Terms;
            var trace=Track(t.ItemId,o.Tick);
            if (trace.LastBuyer!=t.Buyer.Value || n.CreatedTick-trace.LastDemand>o.NegotiationRules.TtlTicks)
            {
                trace.Requests++;
                trace.LastBuyer=t.Buyer.Value;
                trace.LastDemand=n.CreatedTick;
                if (n.ShelfUnits==0) trace.Missing+=t.Quantity;
            }
        }
        foreach (var d in o.OwnDeliveryContracts)
        {
            if (d.CreatedTick>Seen && d.Supplier==me && d.ClosedTick==null &&
                Quotes.Find(x=>x.Negotiation==d.NegotiationId) is {Delay:>0} schedule &&
                !o.OwnDeliveryContracts.Any(x=>x.Supplier==me && x.ClosedTick==null && x.Id!=d.Id))
                NextDispatch=Math.Min(d.DeadlineTick-1,d.CreatedTick+schedule.Delay);
            if (d.NegotiationId==0 || d.Supplier!=me || d.ClosedTick is not {} at || at<=Seen) continue;
            Track(d.ItemId,o.Tick).Sold(at,d.DeliveredQuantity,d.PaidMinor);
            if (Quotes.Find(x=>x.Negotiation==d.NegotiationId) is not {} bid) continue;
            Stats.Settled++;
            Stats.ForecastGross+=bid.Gross;
            Stats.ReceivedGross+=d.PaidMinor;
            Stats.OpportunityMinor+=bid.Opportunity;
            Stats.ExpectedTicks+=bid.Ticks;
            Stats.ElapsedTicks+=at-d.CreatedTick;
            Example(at,"Settlement",d.ItemId,d.DeliveredQuantity,bid.Gross,d.PaidMinor);
            Quotes.Remove(bid);
        }
        Seen=o.Tick;
        if (o.Tick<NextSample) return;
        NextSample=o.Tick+Math.Max(1,window/40);
        Stats.Stale=0;
        foreach (var row in Goods) row.Listed=false;
        foreach (var x in m.Offers)
        {
            if (x.Seller!=me.Value)
            {
                if (x.CanOrder>0) Track(x.Shelf.Item,o.Tick).SupplyPrice=x.Shelf.Price;
                continue;
            }
            var trace=Track(x.Shelf.Item,o.Tick);
            long dt=trace.LastObservation>0?Math.Min(window/40,o.Tick-trace.LastObservation):0;
            if (trace.Shelf>0)
            {
                trace.Offered+=dt;
                Stats.InStockTicks+=dt;
                trace.Stored+=trace.Shelf*dt;
            }
            else { trace.Empty+=dt; Stats.EmptyTicks+=dt; }
            long sold=trace.LastObservation==0 && trace.Refilled==0 ? 0 : Math.Max(0,x.Sold-trace.SoldBefore);
            if (trace.Refilled>0 && o.Tick-trace.Refilled>window) trace.Refilled=0;
            long placed=Math.Max(0,x.Units+sold-trace.Shelf);
            if (trace.Refilled>0 && placed>0)
            {
                Stats.Refilled++;
                Stats.Placed+=placed;
                trace.AwaitingSale+=placed;
                trace.Refilled=0;
                Example(o.Tick,"Restock",trace.Item,placed,x.Shelf.Price);
            }
            if (sold>0)
            {
                long paid=Math.Min(sold,trace.AwaitingSale);
                Stats.SoldAfter+=paid;
                trace.AwaitingSale-=paid;
                trace.Sold(o.Tick,sold,x.Revenue-trace.RevenueBefore);
                if (paid>0) Example(o.Tick,"SaleAfter",trace.Item,paid,x.Shelf.Price,x.Revenue-trace.RevenueBefore);
            }
            trace.AwaitingSale=Math.Min(x.Units,trace.AwaitingSale);
            trace.LastObservation=o.Tick;
            trace.SoldBefore=x.Sold;
            trace.RevenueBefore=x.Revenue;
            trace.Shelf=x.Units;
            trace.Listed=x.Shelf.Open;
            if (trace.Offered>=window) Stats.Stale+=x.Units;
        }
        foreach (var request in m.Demand)
        {
            if (request.Buyer==me.Value || request.Funded<=0) continue;
            var trace=Track(request.Item,o.Tick);
            trace.Funded=Math.Max(trace.Funded,request.Funded);
            trace.LastDemand=o.Tick;
            if (trace.Price==0) trace.Price=request.Ceiling;
        }
    }
}

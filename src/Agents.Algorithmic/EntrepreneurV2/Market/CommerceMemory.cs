using Simulation.Core;

namespace Agents.Algorithmic;

// Входящий запрос учитывается один раз, независимо от количества редакций.
// Результат расчётов учитывается отдельно и только при закрытии договора.
internal sealed record Contact(long Partner,string Item,bool Customer,long At,long Quantity,long Price,
    string Result,long Response,long Delivered=0,long Paid=0,long Duration=0,string Reason="");
internal sealed record BidLimit(string Item,long Seller,long Ceiling,long MaxTicks,long Have,long Until);

internal sealed class CommerceMemory
{
    public List<Contact> Contacts {get;init;}=[];
    public long SeenTick {get;set;}=-1;
    public long NextCard {get;set;}
    public long NextBid {get;set;}
    public long NextResponse {get;set;}
    public long Retry {get;set;}
    public BidLimit? Bid {get;set;}
    public GameAction? SideAction {get;set;}
    internal bool Valid() => Contacts.Count<=64 && Contacts.All(x=>x.Quantity>0 && x.Price>0 && x.At>=0 &&
        x.Partner>0 && x.Delivered>=0 && x.Delivered<=x.Quantity && x.Paid>=0) &&
        NextCard>=0 && NextBid>=0 && NextResponse>=0 && Retry>=0 && SeenTick>=-1 &&
        (Bid==null || Bid is {Seller:>0,Ceiling:>0,MaxTicks:>0});
    internal IEnumerable<Contact> History(long tick,string item,bool customers) =>
        Contacts.Where(c=>c.Item==item && c.Customer==customers && tick-c.At<=3600);

    internal void Observe(ControllerObservation o)
    {
        if (SeenTick==o.Tick) return;
        var me=o.Participant.Id;
        foreach (var n in o.Negotiations)
        {
            if (n.ClosedTick is not {} at || at<=SeenTick) continue;
            var t=n.Current.Terms;
            bool customer=me==t.Seller;
            long partner=customer?t.Buyer.Value:t.Seller.Value;
            long reply=(n.Revisions.Length>1?n.Revisions[1].Tick:at)-n.CreatedTick;
            var first=n.Revisions[0].Terms;
            string result=n.Reason==TradeReason.Withdrew?"Withdrawn":n.Status.ToString();
            BusinessMemory.Keep(Contacts,new(partner,t.ItemId,customer,at,first.Quantity,first.UnitPriceMinor,
                result,reply,Reason:n.Reason.ToString()),64);
            if (!customer) Bid=null;
        }
        foreach (var d in o.OwnDeliveryContracts)
        {
            if (d.NegotiationId==0 || d.ClosedTick is not {} at || at<=SeenTick) continue;
            bool customer=me==d.Supplier;
            long partner=customer?d.Buyer!.Value.Value:d.Supplier.Value;
            BusinessMemory.Keep(Contacts,new(partner,d.ItemId,customer,at,d.Quantity,d.UnitPriceMinor,
                d.Status,0,d.DeliveredQuantity,d.PaidMinor,at-d.CreatedTick),64);
        }
        SeenTick=o.Tick;
    }

    internal void Requested(Business b,TradeTerms t,BusinessDecision details,long latest=0)
    {
        Bid=new(t.ItemId,t.Seller.Value,details.Cost/t.Quantity,latest>0?latest:t.FulfillmentTicks,
            Business.Free(b.Store(t.Destination),t.ItemId),b.Tick+b.O.NegotiationRules.TtlTicks+1);
        NextBid=b.Tick+b.Settings.BlockedRetryTicks;
    }

    internal void Acknowledge(ControllerObservation o,CommandResult result)
    {
        if (result.Status==ResultStatus.Rejected)
        {
            if (SideAction?.Kind==ActionKind.ProposeTrade) Bid=null;
            Retry=o.Tick+5;
        }
        SideAction=null;
    }
}

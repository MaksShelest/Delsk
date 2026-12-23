using Simulation.Core;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

internal static partial class Broker
{
    // Покупатель сообщает желательный срок. Максимум и цена простоя остаются
    // частными. Стандартная встречная редакция становится новым предложением.
    internal static (long Desired,long Latest) Window(Business b,Line l,long eta,long wait,long units,
        long bid,SourceOffer? substitute,bool urgent)
    {
        long slack=Flow.Remaining(l);
        long step=b.Settings.DecisionIntervalTicks;
        long cap=Math.Min(CommerceV1.MaxLead,wait);
        if (substitute!=null)
        {
            long margin=l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
            long saving=(substitute.Price-bid)*units+substitute.Fees;
            if (margin>0 && urgent)
                cap=Math.Min(cap,slack+substitute.Ticks+Math.Max(0,saving)*Flow.Cycle(l)/margin);
        }
        long target=Math.Max(2*step,urgent?eta:Math.Max(slack,eta));
        return (Math.Min(cap,target),cap);
    }

    private static bool Outpriced(Business b,TradeTerms t,ControllerInventory dest)
    {
        long q=t.Quantity;
        var line=b.Lines.FirstOrDefault(l=>l.Input.Id==dest.Id && l.Recipe.Uses(t.ItemId));
        long penalty=0;
        if (line!=null)
        {
            var part=line.Recipe.Ingredients.First(i=>i.ItemId==t.ItemId);
            long slack=Flow.Remaining(line)+Free(dest,t.ItemId)/part.Quantity*Flow.Cycle(line);
            long margin=line.Margin-line.Recipe.Ingredients.Sum(x=>x.Quantity*b.Base(x.ItemId));
            penalty=Math.Max(0,margin)*Math.Max(0,t.FulfillmentTicks-slack)/Flow.Cycle(line);
        }
        var here=b.O.Participant.Position;
        long cost=t.UnitPriceMinor*q+penalty;
        bool Better(Cell pickup,long price,long work)
        {
            long ticks=b.Travel(here,pickup)+b.Travel(pickup,dest.Position)+work+Flow.Handling(b,q*b.Volume(t.ItemId));
            if (ticks>=1000000) return false;
            long waiting=penalty*Math.Min(ticks,t.FulfillmentTicks)/t.FulfillmentTicks;
            return q*price+Math.Max(waiting,OwnerCost.Estimate(b,ticks))<cost;
        }
        if (b.Room(b.Bag,t.ItemId)<q) return false;
        foreach (var x in b.O.Retail!.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==t.ItemId && x.CanOrder>=q).Take(b.Depth))
            if (Better(x.Position,x.Shelf.Price,1)) return true;
        if (b.O.ProductionContent is {} port && port.Imports.Any(x=>x.ItemId==t.ItemId && x.Remaining>=q) &&
            port.Rules.Imports.FirstOrDefault(x=>x.ItemId==t.ItemId) is {} listing &&
            Better(port.Terminal,listing.UnitPriceMinor,Flow.Handling(b,q*b.Volume(t.ItemId)))) return true;
        return false;
    }

    internal static GameAction Terms(Business b,TradeNegotiation n,long quantity,long time,long basis,
        long latestPrice,long release,long occupied=0)
    {
        var t=n.Current.Terms;
        var memory=b.Memory.Trade!;
        var stats=memory.Stats;
        long work=time-release;
        // Занятое до заказа время влияет на срок, но не оплачивается повторно.
        long priceOfTime=OwnerCost.Marginal(b,occupied,Math.Max(0,work-occupied));
        long normal=work+release;
        bool rush=normal>t.FulfillmentTicks && work<=t.FulfillmentTicks && release>0;
        long premium=rush ? Math.Max(0,priceOfTime-OwnerCost.Estimate(b,Math.Max(0,work-release))) : 0;
        // Не складываем стоимость двух способов выполнить один и тот же заказ.
        long opportunity=rush?priceOfTime:Math.Max(0,priceOfTime-OwnerCost.Estimate(b,Math.Min(work,release)));
        if (b.Forecast!=null) opportunity=Math.Max(opportunity,Math.Max(0,work-occupied));
        long floor=Economics.Ask(b,basis+opportunity+1,quantity);
        long price=Math.Max(t.UnitPriceMinor,floor);
        long lead=Math.Max(t.FulfillmentTicks,rush?work:normal);
        if (price>1000000000 || price*quantity*b.O.DeliveryRules.FineBasisPoints/10000>b.Cash-b.Reserve)
            return Reply(n,TradeReason.Reserve);
        if (lead>CommerceV1.MaxLead || floor>latestPrice*2)
        {
            stats.Declined++;
            memory.Example(b.Tick,"Decline",t.ItemId,quantity,basis+opportunity,t.UnitPriceMinor*quantity);
            return Reply(n,lead>CommerceV1.MaxLead?TradeReason.Unreachable:TradeReason.Cost);
        }
        bool accept=quantity==t.Quantity && price==t.UnitPriceMinor && lead==t.FulfillmentTicks;
        if (!accept && n.Current.Version>=b.O.NegotiationRules.MaxVersions) return Reply(n,TradeReason.NoAgreement);
        var offer=t with {Quantity=quantity,UnitPriceMinor=price,FulfillmentTicks=(int)lead};
        if (!accept && n.Revisions.Any(x=>TradeTerms.Same(x.Terms,offer))) return Reply(n,TradeReason.NoAgreement);
        if (lead>t.FulfillmentTicks)
        {
            stats.DeferredOffers++;
            memory.Example(b.Tick,"Later",t.ItemId,quantity,t.FulfillmentTicks,lead);
        }
        else if (rush && premium>0 && price>t.UnitPriceMinor)
        {
            stats.UrgentOffers++;
            stats.UrgentPremium+=Math.Min(premium,(price-t.UnitPriceMinor)*quantity);
            memory.Example(b.Tick,"Rush",t.ItemId,quantity,t.UnitPriceMinor,price);
        }
        memory.Quotes.RemoveAll(x=>x.Negotiation==n.Id);
        BusinessMemory.Keep(memory.Quotes,new(n.Id,rush?work:normal,opportunity,quantity*price,rush?0:release),8);
        return accept?Reply(n):Reply(n,lead>t.FulfillmentTicks?TradeReason.Deadline:
            quantity<t.Quantity?TradeReason.SmallerLot:TradeReason.Price,offer);
    }
}

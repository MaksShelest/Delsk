using Simulation.Core;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

internal static partial class Broker
{
    private static bool Trading(ControllerSettings s) =>
        s.TradeEnabled && s.NegotiationsEnabled!=false && s.FutureContractsEnabled;

    internal static bool Pending(ControllerObservation o,string item) =>
        o.Negotiations.Any(n=>n.Status==NegotiationStatus.Proposed && n.Current.Terms.Buyer==o.Participant.Id &&
            n.Current.Terms.ItemId==item) ||
        o.OwnDeliveryContracts.Any(d=>d.Buyer==o.Participant.Id && d.ItemId==item && d.ClosedTick==null);

    internal static GameAction? Next(ControllerObservation o,ControllerSettings settings,BusinessMemory memory,bool following,Intent? plan=null,int step=0)
    {
        var book=memory.Commerce!;
        var me=o.Participant.Id;
        bool free=!o.Participant.Busy && !following;
        var order=o.OwnDeliveryContracts.FirstOrDefault(d=>d.Supplier==me && d.NegotiationId!=0 && d.ClosedTick==null);
        if (book.Retry>o.Tick) return null;
        if (order!=null && free)
        {
            var b=new Business(o,settings,memory);
            if (memory.Trade is {} trade)
            {
                if (o.Tick>=trade.NextDispatch)
                {
                    order=o.OwnDeliveryContracts.Where(d=>d.Supplier==me && d.NegotiationId!=0 && d.ClosedTick==null)
                        .OrderBy(d=>d.DeadlineTick).ThenBy(d=>d.Id).First();
                    if (o.Tick>=book.NextResponse && o.Negotiations.FirstOrDefault(n=>n.Status==NegotiationStatus.Proposed &&
                        n.Current.Terms.Seller==me && n.Current.ProposedBy!=me && n.ExpiresTick>o.Tick &&
                        Routing.CanShare(b,order,n)) is {} shared && Trading(settings))
                    {
                        book.NextResponse=o.Tick+settings.DecisionIntervalTicks;
                        return Quote(b,shared,false);
                    }
                    if (Routing.Dispatch(b,order) is {} action) return action;
                }
            }
            else if (SingleDispatch(b,order) is {} dispatch) return dispatch;
        }
        if (o.Tick>=book.NextResponse && o.Negotiations.FirstOrDefault(n=>n.Status==NegotiationStatus.Proposed &&
                n.ExpiresTick>o.Tick && n.Current.ProposedBy!=me) is {} talk)
        {
            book.NextResponse=o.Tick+settings.DecisionIntervalTicks;
            if (!Trading(settings)) return Reply(talk,TradeReason.Disabled);
            var view=new Business(o,settings,memory);
            if (talk.Current.Terms.Buyer==me) return Consider(view,talk);
            if (order!=null && (memory.Trade==null || !Routing.CanShare(view,order,talk)) || o.Negotiations.Any(n=>n.Status==NegotiationStatus.Proposed &&
                n.Current.ProposedBy==me && n.Current.Terms.Seller==me)) return Reply(talk,TradeReason.Busy);
            // Переговоры остаются открытыми на время разгрузки. Не обещаем
            // будущие свободные места до подтверждения команды ядром.
            bool canWait=talk.ExpiresTick-o.Tick>2*settings.DecisionIntervalTicks;
            if (memory.Trade!=null && (memory.Trade.Route!=null || plan?.Project!=null))
                return canWait?null:Reply(talk,TradeReason.Busy);
            var reply=Quote(view,talk,!free,plan,step);
            if (canWait && (reply.TradeReason==TradeReason.NoRoom && (!free || memory.Trade!=null) ||
                memory.Trade!=null && reply.TradeReason==TradeReason.Busy)) return null;
            return reply;
        }
        // Если во время ожидания закончился запас, сравнение источников нужно повторить.
        // Отзываем только свою открытую редакцию. Новая закупка пройдёт на следующем решении.
        if (free && book.Bid is {} bid && o.Tick>=book.NextBid &&
            o.Negotiations.FirstOrDefault(n=>n.Status==NegotiationStatus.Proposed && n.Current.ProposedBy==me &&
                n.Current.Terms.Buyer==me && n.Current.Terms.ItemId==bid.Item &&
                n.Current.Terms.Seller.Value==bid.Seller && n.ExpiresTick>o.Tick) is {} pending)
        {
            bool open=o.Retail!.Cards.Any(c=>c.Seller==bid.Seller && c.Item==bid.Item && c.Terms.Mode==OrderMode.Preorder);
            if (!open) return Reply(pending,TradeReason.Disabled);
            if (bid.Have>0 && o.Inventories.FirstOrDefault(i=>i.Id==pending.Current.Terms.Destination) is {} input &&
                Free(input,bid.Item)==0 && o.ProductionContent is {} port &&
                port.Imports.Any(x=>x.ItemId==bid.Item && x.Remaining>0) &&
                port.Rules.Imports.Any(x=>x.ItemId==bid.Item && x.UnitPriceMinor<=o.Account.AvailableMinor-settings.CashReserveMinor))
                return Reply(pending,TradeReason.Deadline);
        }
        if (memory.Trade!=null && (following || o.Tick<memory.Trade.NextDispatch)) return null;
        if (settings.TradeEnabled && order==null && o.Tick>=book.NextCard &&
            o.Enterprises.Length>0 && o.TradingParticipants.Contains(me))
            return Publish(new(o,settings,memory));
        return null;
    }

    private static GameAction Reply(TradeNegotiation n,TradeReason reason=TradeReason.None,TradeTerms? counter=null) =>
        new(counter!=null ? ActionKind.CounterTrade : reason==TradeReason.None?ActionKind.AcceptTrade:ActionKind.RejectTrade,
            Terms:counter,NegotiationId:n.Id,NegotiationVersion:n.Current.Version,TradeReason:reason);

    internal static bool Request(Business b,Options options,Line line,ControllerInventory dest,string item,
        long load,long missing,long have,string why,bool urgent,long ceiling,SourceOffer? import,Func<long,long> benefit,bool manual=false)
    {
        var o=b.O;
        var book=b.Memory.Commerce!;
        if (!Trading(b.Settings) || b.Tick<book.NextBid || o.Retail is not {Cards.IsDefaultOrEmpty:false} retail ||
            o.Negotiations.Any(n=>n.Status==NegotiationStatus.Proposed && n.Current.Terms.Buyer==o.Participant.Id) ||
            o.OwnDeliveryContracts.Any(d=>d.ClosedTick==null && d.Buyer==o.Participant.Id) ||
            b.Lines.Any(x=>x.Product==item && x.Workshop.Enabled) || Pending(o,item) ||
            o.Enterprises.Any(x=>!x.SupplyPlans.IsDefault && x.SupplyPlans.Any(p=>p.ItemId==item))) return false;
        // Материалы для обслуживания могут попасть на вход цеха, откуда их использует штатный сервис.
        if (!o.Buildings.Any(x=>x.InputId==dest.Id))
        {
            if (why=="ShopMaterials") return false;
            dest=line.Input;
        }
        var hold=retail.Demand.FirstOrDefault(x=>x.Buyer==b.Actor && x.Item==item);
        if (hold is {UntilTick:0}) return false;
        long budget=b.Cash-b.Reserve-b.Lines.Sum(x=>x.BatchCost)+(hold?.Funded*hold?.Ceiling??0);
        long price=o.ProductionContent?.Rules.Imports.FirstOrDefault(r=>r.ItemId==item)?.UnitPriceMinor??0;
        if (price>0)
        {
            long landed=b.Forecast!=null && import!=null ? Flow.Ceil(import.Delivered,import.Units) : price;
            ceiling=Math.Min(ceiling,landed-1);
        }
        if (hold!=null) ceiling=Math.Min(ceiling,hold.Ceiling);
        if (budget<=0 || ceiling<=0) return false;
        bool input=why is "MissingInput" or "Buffer";
        var kind=input?TradeReason.Input:why.EndsWith("Materials",StringComparison.Ordinal)?TradeReason.Materials:TradeReason.Maintenance;
        var history=book.History(b.Tick,item,false).ToArray();
        long Rank(ProductCard c)
        {
            var past=history.Where(h=>h.Partner==c.Seller);
            long risk=past.Count(h=>h.Result=="Expired" && h.Duration>0)*c.Terms.Price/2;
            long discount=Math.Min(3,past.Count(h=>h.Result=="Fulfilled"))*c.Terms.Price/30;
            return c.Terms.Price+risk-discount+AlgorithmicController.Distance(o.Map,c.Position,dest.Position)/Math.Max(1,load);
        }
        foreach (var c in retail.Cards.Where(x=>x.Seller!=b.Actor && x.Item==item && x.Terms.Mode==OrderMode.Preorder)
            .OrderBy(Rank).ThenBy(x=>x.Seller).Take(b.Depth))
        {
            if (history.Any(h=>h.Partner==c.Seller && h.Result is "Expired" or "Rejected" or "Withdrawn" &&
                b.Tick-h.At<(h.Duration>0?b.Memory.Market!.Window:Math.Max(b.CrisisTicks,o.NegotiationRules.TtlTicks)*
                    Math.Min(4,history.Count(x=>x.Partner==c.Seller && x.Result=="Rejected")+1)))) continue;
            var last=history.LastOrDefault(h=>h.Partner==c.Seller && h.Result=="Fulfilled");
            long q=Math.Min(Math.Min(load,b.Room(dest,item)),Math.Min(c.Terms.Limit,budget/ceiling));
            if (hold!=null) q=Math.Min(q,hold.Funded);
            if (q<=0) continue;
            long max=Math.Min(ceiling,(benefit(q)-1)/q);
            if (manual && Sources(b,item,dest.Position).FirstOrDefault() is {} site)
            {
                long time=b.Travel(o.Participant.Position,site.Position)+b.Travel(site.Position,dest.Position)+
                    q*o.Map.HarvestTicksPerUnit+Flow.Handling(b,q*b.Volume(item));
                // При доступной собственной добыче учитываем стоимость времени владельца.
                long manualCost=Math.Min(time,CommerceV1.MaxLead)*b.Settings.BaseWageMinor;
                if (b.Forecast!=null)
                    manualCost=Math.Max(manualCost,OwnerCost.Estimate(b,Math.Min(time,CommerceV1.MaxLead)));
                max=Math.Min(max,manualCost/q);
            }
            if (max<=0 || c.Terms.Price>max || input && !Profitable(b,line,item,max)) continue;
            long walk=b.Travel(c.Position,dest.Position);
            if (walk>=1000000) continue;
            long eta=(last?.Duration??(c.Terms.LeadTicks+walk))+2*b.Settings.DecisionIntervalTicks;
            long wait=urgent && import!=null ? import.Ticks+Math.Max(0,q*(import.Price-c.Terms.Price))/
                Math.Max(1,Math.Max(0,line.Margin-line.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)))/Flow.Cycle(line)) : Math.Min(o.DeliveryRules.ContractTtlTicks,Math.Max(3*eta,b.CrisisTicks)+o.NegotiationRules.TtlTicks);
            if (eta>wait || eta>CommerceV1.MaxLead)
            {
                options.Assess(line,"RequestDelivery",item,"Deadline","Card",missing,q,c.Terms.Price,duration:eta);
                continue;
            }
            if (b.Forecast!=null && import!=null)
            {
                long rate=Math.Max(0,line.Margin-line.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)));
                var part=line.Recipe.Ingredients.FirstOrDefault(x=>x.ItemId==item);
                // Стройка и ремонт не останавливают текущую партию. Для сырья
                // простой начинается только после исчерпания комплектов на входе.
                long slack=Flow.Remaining(line)+(part==null ? 0 : have/part.Quantity*Flow.Cycle(line));
                long lag=!input || part==null ? 0 : Math.Max(0,eta-slack)*rate/Flow.Cycle(line);
                long delivered=import.Delivered*q/import.Units;
                max=Math.Min(max,(delivered-lag-1)/q);
                if (max<c.Terms.Price)
                {
                    options.Assess(line,"RequestDelivery",item,"FasterSource","Card",missing,q,c.Terms.Price,
                        duration:eta,opportunity:lag,profit:delivered-lag-q*c.Terms.Price);
                    continue;
                }
            }
            int deadline=(int)Math.Min(CommerceV1.MaxLead,wait);
            long bid=Math.Min(max,last?.Price??(b.Forecast!=null ? c.Terms.Price : Math.Min(b.Base(item),c.Terms.Price)));
            long latest=0;
            if (b.Memory.Trade!=null)
            {
                var window=Window(b,line,eta,deadline,q,bid,import,urgent);
                if (eta>window.Latest || window.Desired<=0) continue;
                latest=window.Latest;
                deadline=(int)window.Desired;
            }
            var terms=new TradeTerms(TradeKind.Purchase,new(c.Seller),o.Participant.Id,item,q,bid,
                Destination:dest.Id,FulfillmentTicks:deadline);
            // Сравниваем с альтернативой по верхней границе расходов. Лимит хранится
            // в собственном решении, контрагент получает только предлагаемую цену.
            if (b.Forecast!=null)
            {
                options.Assess(line,"RequestDelivery",item,"","Card",missing,q,bid,duration:eta,
                    profit:benefit(q)-max*q,capital:max*q);
            }
            options.Add(line,"RequestDelivery",why,item,missing,have,benefit(q),max*q,b.Settings.DecisionIntervalTicks,0,
                [new(ActionKind.ProposeTrade,Terms:terms,TradeReason:kind)],weight:b.Settings.ProductionWeight,latest:latest);
            return true;
        }
        return false;
    }

    private static bool Profitable(Business b,Line line,string item,long price)
    {
        long parts=line.Recipe.Ingredients.Sum(x=>x.Quantity*(x.ItemId==item?price:b.Base(x.ItemId)));
        return line.Margin>parts;
    }

    internal static GameAction Consider(Business b,TradeNegotiation n)
    {
        var t=n.Current.Terms;
        var bid=b.Memory.Commerce!.Bid;
        if (bid==null || bid.Item!=t.ItemId || bid.Seller!=t.Seller.Value || bid.Until<b.Tick)
            return Reply(n,TradeReason.NoAgreement);
        var dest=b.O.Inventories.FirstOrDefault(i=>i.Id==t.Destination);
        if (dest==null || b.Room(dest,t.ItemId)<t.Quantity) return Reply(n,TradeReason.NoRoom);
        if (Free(dest,t.ItemId)>bid.Have) return Reply(n,TradeReason.Covered);
        if (t.FulfillmentTicks>bid.MaxTicks) return Reply(n,TradeReason.Deadline);
        if (b.Memory.Trade!=null && Outpriced(b,t,dest)) return Reply(n,TradeReason.Price);
        long price=b.O.ProductionContent?.Rules.Imports.FirstOrDefault(i=>i.ItemId==t.ItemId)?.UnitPriceMinor??long.MaxValue;
        if (t.UnitPriceMinor>bid.Ceiling || b.Forecast==null && t.UnitPriceMinor>=price) return Reply(n,TradeReason.Price);
        var hold=b.O.Retail!.Demand.FirstOrDefault(x=>x.Buyer==b.Actor && x.Item==t.ItemId);
        if (b.Cash+(hold?.Funded*hold?.Ceiling??0)-b.Reserve<t.UnitPriceMinor*t.Quantity) return Reply(n,TradeReason.Reserve);
        return Reply(n);
    }
}

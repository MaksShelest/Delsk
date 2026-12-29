using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simulation.Core;

public sealed record ExportAllowance(long Starts, long Population, long Limit, long ReservedKit);
public sealed record KitDelivery(long Participant, string Item, long Quantity, long Inventory, string Hold);
public sealed record IndustrialKit(long Id, long Opened, long AcceptUntil, long Expires, long Budget,
    ImmutableArray<long> Participants, ImmutableArray<KitDelivery> Deliveries, string Status = "Open")
{
    public long Delivered(string item) => Deliveries.Where(d=>d.Item==item).Sum(d=>d.Quantity);
    [JsonIgnore] public bool Open => Status=="Open";
}
public sealed record KitIntent(long Participant,string Item);
public sealed record PublicKit(long Id, long AcceptUntil, long Expires, long Budget, string Status,
    ImmutableArray<long> Participants, ImmutableArray<KitPart> Parts, ImmutableArray<MaterialCost> Delivered)
{
    // Открытое заявление участника. Ни резервом, ни гарантией выпуска не является.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<KitIntent> Intentions { get; init; }
}

public sealed partial class SimulationEngine
{
    private ExchangeRules? Exchange => Policy?.Exchange;
    private const string KitHold = "automation-kit";

    private PublicKit? KitView()
    {
        if (_town?.Facts?.Kit is not {} kit || Exchange is not {} market) return null;
        var view=new PublicKit(kit.Id,kit.AcceptUntil,kit.Expires,kit.Budget,kit.Status,kit.Participants,market.Parts,
            [..market.Parts.Select(p=>new MaterialCost(p.Item,kit.Delivered(p.Item)))]);
        if (kit.Participants.IsEmpty) return view;
        var entries=EventsOfType("KitAccepted",kit.Id);
        List<KitIntent>? announced=null;
        foreach (long actor in kit.Participants)
            if (entries.LastOrDefault(x=>x.ActorId?.Value==actor)?.ItemId is {Length:>0} item)
                (announced??=[]).Add(new(actor,item));
        return announced==null?view:view with {Intentions=[..announced]};
    }

    private ExportAllowance BeginExchange(ExchangeRules market)
    {
        var facts=_town!.Facts!;
        if (facts.Kit is {Open:true} prior &&
            (Tick>=prior.Expires || prior.Participants.IsEmpty && Tick>=prior.AcceptUntil))
            CloseKit(prior,"Expired");
        long start=Tick-Tick%market.Period;
        long population=Tick==start ? _population : _demandPeriods[^1].Allowance!.Population;
        long limit=market.Scale(market.BudgetMinor,population,_actors.Count,Policy!.ReferencePopulation);
        long price=market.KitPrice();
        if (Tick==start)
        {
            facts.Kit=null;
            if (market.Kits && limit>=price)
            {
                var tx=_economy.Begin(Tick);
                tx.CreditExternal(_capital,price,"KitBudget");
                tx.HoldMoney(_capital,KitHold,price);
                tx.Commit();
                var kit=new IndustrialKit(_nextId++,Tick,Tick+market.AcceptanceTicks,Tick+market.Period,price,[],[]);
                facts.Kit=kit;
                Emit("KitPublished",entity:kit.Id,quantity:kit.Expires,money:price);
            }
        }
        return new(start,population,limit,facts.Kit is {Status:"Open" or "Paid"} ? price : 0);
    }

    // Доли в деньгах рассчитаны до округления партий. Неиспользованная часть
    // лимита остаётся следующим публикациям только в этих же 1000 тиках.
    private long[] AllocateExchange(ExportAllowance cap,long at, DemandCommodityView[] rows, long[] prices,
        IEnumerable<DemandPeriodView> earlier)
    {
        var rules=Exchange!;
        var previous=earlier.Where(p=>p.Tick>=cap.Starts && p.Tick<at).ToArray();
        long left=cap.Limit-cap.ReservedKit-previous.Sum(p=>p.MonetaryBudgetMinor);
        if (left<0) throw new InvalidOperationException("Export budget exceeded");
        long slots=(cap.Starts+rules.Period-at)/_config.CapitalDemand!.PeriodTicks;
        long funds=left/slots;
        var available=new long[rows.Length];
        var quantities=new long[rows.Length];
        var weights=new long[rows.Length];
        for (int i=0;i<rows.Length;i++)
        {
            var line=rules.Lines.Single(x=>x.Item==rows[i].ItemId);
            long limit=rules.Scale(line.Limit,cap.Population,_actors.Count,Policy!.ReferencePopulation);
            if (Living is {Components:true} && line.Item is "drive" or "prochip") continue;
            available[i]=limit-previous.Sum(p=>p.Goods[i].DemandQuantity);
            if (available[i]<0) throw new InvalidOperationException("Export quantity exceeded");
            int wave=Wave(at,_config.CapitalDemand.ItemWaveTicks,_commodityCycles[i].DemandPhase,
                EconomyRules.DemandWeightMinimumBasisPoints,EconomyRules.DemandWeightMaximumBasisPoints);
            weights[i]=checked(wave*Math.Min(available[i],(limit+slots-1)/slots)*prices[i]);
        }
        // Один отдельный компонент при закрытии окна приёма в комплект.
        // Средства выделяются из того же нераспределённого остатка периода.
        if (Living is {Components:true} && at==cap.Starts+rules.AcceptanceTicks)
        {
            // Только после возврата резерва комплекта. Обе позиции делят
            // остаток одного бюджета. В маленьком городе действует одиночный заказ.
            if ((rules.SeparateComponents || EconomyRules.Workshops?.IndustrialPace==5) && cap.ReservedKit==0)
            {
                var parts=rules.Parts.Select(p=>(index:Array.FindIndex(rows,r=>r.ItemId==p.Item),Quantity:rules.SeparateComponents?1:p.Quantity)).ToArray();
                if (parts.All(p=>p.index>=0) && parts.Sum(p=>prices[p.index]*p.Quantity)<=left)
                {
                    foreach (var p in parts) quantities[p.index]=p.Quantity;
                    return quantities;
                }
            }
            string item=cap.Starts/rules.Period%2==0 ? "prochip" : "drive";
            int chosen=Array.FindIndex(rows,r=>r.ItemId==item);
            if (chosen>=0 && prices[chosen]<=left)
            {
                quantities[chosen]=1;
                return quantities;
            }
        }
        long total=weights.Sum();
        if (total==0) return quantities;
        long balance=funds;
        for (int i=0;i<rows.Length;i++)
        {
            quantities[i]=Math.Min(available[i],(long)((Int128)funds*weights[i]/total/prices[i]));
            balance-=quantities[i]*prices[i];
        }
        // Независимая жеребьёвка неделимых остатков позволяет дорогим заказам
        // появляться в разных окнах. Повторная проверка не сдвигает поток цен.
        var random=new DeterministicRandom(unchecked(_config.Seed^((ulong)at*0x9E3779B97F4A7C15UL)^0xE6710UL));
        var order=Enumerable.Range(0,rows.Length).Select(i=>(i,draw:random.Next())).OrderBy(x=>x.draw).ToArray();
        bool changed;
        do
        {
            changed=false;
            foreach (var (i,_) in order)
                if (available[i]>quantities[i] && prices[i]<=balance)
                {
                    quantities[i]++; balance-=prices[i]; changed=true;
                }
        }while (changed);
        return quantities;
    }

    private void CloseKit(IndustrialKit kit,string status)
    {
        var tx=_economy.Begin(Tick);
        foreach (var d in kit.Deliveries) tx.ReleaseStock(d.Inventory,d.Hold);
        tx.DebitExternal(_capital,kit.Budget,"KitBudgetReturned",KitHold);
        tx.Commit();
        _town!.Facts!.Kit=kit with {Status=status,Deliveries=[]};
        Emit("Kit"+status,entity:kit.Id,quantity:kit.Deliveries.Sum(d=>d.Quantity),money:kit.Budget);
    }

    private ActionAccess KitAccess(ActorState actor, GameAction a)
    {
        bool supply=a.Kind==ActionKind.DeliverKit;
        var reach=supply ? ActionReach.AtLocation : ActionReach.Remote;
        if (_town?.Facts?.Kit is not {Open:true} kit || kit.Id!=a.ContractId || Tick>=kit.Expires)
            return new(reach,[],"NotAvailable");
        bool joined=kit.Participants.Contains(actor.Id);
        if (a.Kind==ActionKind.AcceptKit && !string.IsNullOrEmpty(a.ItemId) &&
            !Exchange!.Parts.Any(p=>p.Item==a.ItemId))
            return new(reach,[],"InvalidItem");
        if (a.Kind==ActionKind.AcceptKit)
            return new(reach,[],joined || kit.Participants.IsEmpty && Tick>=kit.AcceptUntil ? "NotAvailable" : "Allowed");
        if (!joined) return new(reach,[],"NotAvailable");
        if (!supply) return new(reach,[],"Allowed");
        var part=Exchange!.Parts.SingleOrDefault(p=>p.Item==a.ItemId);
        return new(reach,[ImportTerminal],actor.Position!=ImportTerminal ? "NotAtLocation" :
            actor.Job!=null || HasTransfer(actor.Id) || HasSale(actor.Id) ? "ParticipantBusy" :
            part==null || a.Quantity<=0 || a.Quantity>part.Quantity-kit.Delivered(part.Item) ? "InvalidQuantity" :
            _economy.Inventories[actor.Inventory].Free(a.ItemId)<a.Quantity ? "NoStock" : "Allowed");
    }

    private void HandleKit(ActorState actor,CommandEnvelope command)
    {
        var a=command.Action;
        var facts=_town!.Facts!;
        var kit=facts.Kit!;
        if (a.Kind==ActionKind.AcceptKit)
        {
            facts.Kit=kit with {Participants=kit.Participants.Add(actor.Id)};
            Emit("KitAccepted",actor.Id,kit.Id,a.ItemId??"",command:command.CommandId);
            return;
        }
        if (a.Kind==ActionKind.CancelKit)
        {
            var members=kit.Participants.Remove(actor.Id);
            if (members.IsEmpty) CloseKit(kit with {Participants=members},"Cancelled");
            else
            {
                var release=_economy.Begin(Tick);
                foreach(var d in kit.Deliveries.Where(d=>d.Participant==actor.Id)) release.ReleaseStock(d.Inventory,d.Hold);
                release.Commit();
                facts.Kit=kit with {Participants=members,Deliveries=[..kit.Deliveries.Where(d=>d.Participant!=actor.Id)]};
            }
            Emit("KitWithdrawn",actor.Id,kit.Id,command:command.CommandId);
            return;
        }
        RequireIdle(actor);
        RequireUncommitted(actor.Id,a.ItemId);
        // Личная доставка заканчивается на терминале. Освобождённую партию
        // поставщик забирает там же штатной командой перемещения.
        var tx=_economy.Begin(Tick);
        long next=_nextId;
        bool create=!_importPickups.TryGetValue(actor.Id,out var inv);
        if (create)
        {
            inv=new(next++);
            tx.CreateInventory(inv.Value,actor.Id,ImportTerminal,EconomyRules.FreeTrade ? 1000 : 1000000000);
        }
        string hold=$"kit:{kit.Id}:{next++}";
        tx.MoveStock(actor.Inventory,inv.Value,a.ItemId,a.Quantity);
        tx.ReserveStock(inv.Value,hold,a.ItemId,a.Quantity);
        var deliveries=kit.Deliveries.Add(new(actor.Id,a.ItemId,a.Quantity,inv.Value,hold));
        kit=kit with {Deliveries=deliveries};
        var parts=Exchange!.Parts;
        bool complete=parts.All(p=>kit.Delivered(p.Item)==p.Quantity);
        long Price(KitDelivery d)=>checked(d.Quantity*parts.Single(p=>p.Item==d.Item).Price);
        if (complete)
            foreach (var d in deliveries)
            {
                tx.ConsumeReserved(d.Inventory,d.Hold,d.Quantity);
                tx.Pay(_capital,_actors[d.Participant].Account,Price(d),"KitPayment",KitHold);
            }
        tx.Commit();
        _nextId=next;
        if (create) _importPickups.Add(actor.Id,inv);
        Emit("KitDeposited",actor.Id,kit.Id,a.ItemId,a.Quantity,reason:hold,command:command.CommandId);
        if (complete)
        {
            foreach (var d in deliveries)
            {
                _flows[d.Item].Exported+=d.Quantity;
                Emit("KitSale",d.Participant,kit.Id,d.Item,d.Quantity,Price(d));
            }
            kit=kit with {Status="Paid"};
            Emit("KitCompleted",entity:kit.Id,quantity:deliveries.Sum(d=>d.Quantity),money:kit.Budget);
        }
        facts.Kit=kit;
    }
}

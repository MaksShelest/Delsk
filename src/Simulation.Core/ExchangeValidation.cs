namespace Simulation.Core;

public static partial class ScenarioValidation
{
    private static void ValidateExchange(ScenarioDefinition s)
    {
        if (s.Economy?.Industry?.City?.Policy is not {} policy) return;
        if (policy.Institutions?.Basket.Any(n=>!s.Items.Any(x=>x.Id==n.Item))==true)
            throw new ArgumentException("Unknown institutional item");
        if (policy.Exchange is not {} rules) return;
        if (s.CapitalDemand is not {} d || d.PeriodTicks<1 || d.OrderTtlTicks!=d.PeriodTicks ||
            rules.Period%d.PeriodTicks!=0 || rules.AcceptanceTicks%d.PeriodTicks!=0 ||
            rules.Lines.Length!=s.Items.Length || rules.Lines.Any(l=>!s.Items.Any(i=>i.Id==l.Item)) ||
            s.Economy.ProductionContent is not {} content || rules.Parts.Any(p=>
            {
                var item=s.Items.SingleOrDefault(i=>i.Id==p.Item);
                if (item==null || !s.Recipes.Any(r=>r.OutputItem==p.Item)) return true;
                var supply=content.Imports.SingleOrDefault(i=>i.ItemId==p.Item);
                return supply!=null && p.Price>=(content.Trade is {} trade ?
                    trade.DeliveredPrice(item.BasePriceMinor,supply,-trade.PriceSwingPercent) : supply.UnitPriceMinor);
            }))
            throw new ArgumentException("Invalid exchange schedule, catalog or kit spread");
    }
}

public sealed partial class SimulationEngine
{
    private void VerifyAllowance(DemandPeriodView p)
    {
        if (Exchange is not {} market)
        {
            if (p.Allowance!=null) throw new InvalidOperationException("Unexpected industrial allowance");
            return;
        }
        var cap=p.Allowance ?? throw new InvalidOperationException("Missing industrial allowance");
        long start=p.Tick-p.Tick%market.Period;
        long population=_config.Population+EventsOfType("PopulationGrew").Where(x=>x.Tick<=start).Sum(x=>x.Quantity)
            -EventsOfType("PopulationDeclined").Where(x=>x.Tick<=start).Sum(x=>x.Quantity);
        long limit=market.Scale(market.BudgetMinor,population,_actors.Count,Policy!.ReferencePopulation);
        long price=market.KitPrice();
        bool returned=EventsOfType("KitExpired").Concat(EventsOfType("KitCancelled")).Any(e=>e.Tick>start && e.Tick<=p.Tick);
        long reserved=market.Kits && limit>=price && !returned ? price : 0;
        if (cap!=new ExportAllowance(start,population,limit,reserved) ||
            !AllocateExchange(cap,p.Tick,[..p.Goods],[..p.Goods.Select(g=>g.UnitPriceMinor)],_demandPeriods)
                .SequenceEqual(p.Goods.Select(g=>g.DemandQuantity)))
            throw new InvalidOperationException("Invalid industrial allowance");
    }

    private void ValidateKit(bool restoring)
    {
        var kit=_town?.Facts?.Kit;
        if (Exchange is not {} market)
        {
            if (kit!=null) throw new CheckpointException("UnexpectedKit");
            return;
        }
        long held=_economy.Accounts[_capital].Holds.GetValueOrDefault(KitHold);
        var cap=_demandPeriods[^1].Allowance!;
        if ((kit!=null)!=(market.Kits && cap.Limit>=market.KitPrice()) ||
            held!=(kit is {Open:true} ? market.KitPrice() : 0)) throw new CheckpointException("InvalidKitFunding");
        if (kit!=null)
        {
            if (kit.Opened!=cap.Starts || kit.Budget!=market.KitPrice() ||
                kit.AcceptUntil!=kit.Opened+market.AcceptanceTicks || kit.Expires!=kit.Opened+market.Period ||
                kit.Status is not ("Open" or "Paid" or "Expired" or "Cancelled") ||
                kit.Participants.IsDefault || kit.Deliveries.IsDefault ||
                kit.Participants.Any(x=>!_actors.ContainsKey(x)) || kit.Participants.Distinct().Count()!=kit.Participants.Length ||
                kit.Deliveries.Any(d=>!kit.Participants.Contains(d.Participant) || d.Quantity<=0 ||
                    !market.Parts.Any(p=>p.Item==d.Item) || _importPickups.GetValueOrDefault(d.Participant).Value!=d.Inventory ||
                    kit.Open && (!_economy.Inventories[d.Inventory].Reservations.TryGetValue(d.Hold,out var stock) ||
                    stock.Item!=d.Item || stock.Quantity!=d.Quantity)) ||
                market.Parts.Any(p=>kit.Delivered(p.Item)>p.Quantity) ||
                market.Parts.All(p=>kit.Delivered(p.Item)==p.Quantity)!=(kit.Status=="Paid") ||
                kit.Open && kit.Participants.IsEmpty && Tick>=kit.AcceptUntil ||
                !kit.Open && kit.Status!="Paid" && !kit.Deliveries.IsEmpty)
                throw new CheckpointException("InvalidKit");
        }
        if (!restoring) return;
        if (kit!=null)
        {
            var members=new List<long>();
            var deposits=new List<SimulationEvent>();
            string status="Open";
            foreach (var e in _events.Where(e=>e.EntityId==kit.Id))
                switch(e.Type)
                {
                    case "KitAccepted": members.Add(e.ActorId!.Value.Value); break;
                    case "KitDeposited": deposits.Add(e); break;
                    case "KitWithdrawn":
                        members.Remove(e.ActorId!.Value.Value);
                        deposits.RemoveAll(d=>d.ActorId==e.ActorId);
                        break;
                    case "KitExpired": status="Expired"; deposits.Clear(); break;
                    case "KitCancelled": status="Cancelled"; deposits.Clear(); break;
                    case "KitCompleted": status="Paid"; break;
                }
            if (status!=kit.Status || !members.SequenceEqual(kit.Participants) ||
                !deposits.Select(e=>(e.ActorId!.Value.Value,e.ItemId,e.Quantity,e.ReasonCode))
                    .SequenceEqual(kit.Deliveries.Select(d=>(d.Participant,d.Item,d.Quantity,d.Hold))))
                throw new CheckpointException("InvalidKitParticipants");
        }
        var sales=EventsOfType("KitSale");
        var done=EventsOfType("KitCompleted");
        if (kit!=null && (!EventsOfType("KitPublished").Any(e=>e.EntityId==kit.Id && e.Tick==kit.Opened)) ||
            done.DistinctBy(e=>e.EntityId).Count()!=done.Count ||
            done.Any(e=>e.AmountMinor!=market.KitPrice() || market.Parts.Any(p=>
                sales.Where(t=>t.EntityId==e.EntityId && t.ItemId==p.Item).Sum(t=>t.Quantity)!=p.Quantity)) ||
            sales.Any(e=>!done.Any(c=>c.EntityId==e.EntityId && c.Tick==e.Tick) ||
                !market.Parts.Any(p=>p.Item==e.ItemId && p.Price*e.Quantity==e.AmountMinor)) ||
            _economy.Entries("KitBudget").Sum(l=>l.AmountMinor)!=held+_economy.Entries("KitBudgetReturned").Sum(l=>l.AmountMinor)+
                done.Sum(e=>e.AmountMinor) ||
            !_economy.Entries("KitPayment").Select(l=>(l.Tick,l.CreditAccount,l.AmountMinor))
                .SequenceEqual(sales.Select(e=>(e.Tick,_actors[e.ActorId!.Value.Value].Account,e.AmountMinor))))
            throw new CheckpointException("InvalidKitHistory");
    }
}

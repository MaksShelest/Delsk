namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Производство даёт ограниченную практику. Дальнейший опыт приносит оплаченный
    // сбыт в пределах уже произведённого тем же владельцем количества. Это счётчик
    // результата, не резерв и не дополнительный физический запас.
    private Dictionary<(long,string),long> _practice = [];
    private Dictionary<(long Owner,string Item,string Industry),long> _uncredited = [];

    private sealed class SalesCredit(DevelopmentRules rules,
        Dictionary<(long Owner,string Item,string Industry),long> remaining)
    {
        public void Add(ExperienceGrant g)
        {
            var key=(g.Owner,g.ItemId,g.Industry);
            remaining[key]=checked(remaining.GetValueOrDefault(key)+g.Quantity);
        }

        public ExperienceGrant? Settle(SimulationEvent e)
        {
            if(e.Type is not ("ShelfSale" or "WholesaleSale" or "CapitalSaleSettled" or "KitSale") ||
               e.AmountMinor<=0 || e.Quantity<=0 || e.ActorId is not {} actor) return null;
            // Упаковку выпускают несколько отраслей. Одно событие получает только
            // одна из них в порядке каталога, оставшиеся единицы не дублируются.
            foreach(var sector in rules.Industries)
            {
                var key=(actor.Value,e.ItemId,sector.Id);
                long available=remaining.GetValueOrDefault(key);
                if(available<=0) continue;
                long units=Math.Min(available,e.Quantity);
                var product=sector.Products.First(p=>p.ItemId==e.ItemId);
                long xp=checked(product.XpPerUnit*units*rules.PaidFactor);
                remaining[key]-=units;
                return new(actor.Value,sector.Id,"Paid",e.Sequence,e.ItemId,units,xp,e.Tick);
            }
            return null;
        }
    }

    private void CreditIndustrialSales()
    {
        if(Development is not { PracticeLimit: >0 } rules) return;
        int end=_events.Count, first=end;
        while(first>0 && _events[first-1].Tick==Tick) first--;
        var book=new SalesCredit(rules,_uncredited);
        for(int i=first;i<end;i++)
        {
            var e=_events[i];
            if(e.Type=="ProductionCompleted")
            {
                for(int j=_experienceGrants.Count-1;j>=0 && _experienceGrants[j].Tick==Tick;j--)
                    if(_experienceGrants[j] is { Source:"Production" } g && g.SourceId==e.EntityId)
                    {
                        book.Add(g);
                        break;
                    }
            }
            else if(book.Settle(e) is {} paid) GrantExperience(paid);
        }
    }

    // Восстановление из проверяемого журнала не расширяет конверт сохранения.
    private void VerifyIndustrialSales(bool restore)
    {
        var practice=new Dictionary<(long,string),long>();
        var remaining=new Dictionary<(long,string,string),long>();
        var book=new SalesCredit(Development!,remaining);
        var batches=_experienceGrants.Where(g=>g.Source=="Production").ToDictionary(g=>g.SourceId);
        var payments=_experienceGrants.Where(g=>g.Source=="Paid").ToDictionary(g=>g.SourceId);
        foreach(var e in _events)
        {
            if(e.Type=="ProductionCompleted")
            {
                if(!batches.Remove(e.EntityId,out var g) || g.Owner!=e.ActorId?.Value || g.ItemId!=e.ItemId ||
                    g.Tick!=e.Tick || g.Quantity!=e.Quantity) throw new CheckpointException("InvalidPractice");
                var key=(g.Owner,g.Industry);
                var sector=Development!.Industries.FirstOrDefault(x=>x.Id==g.Industry) ??
                    throw new CheckpointException("InvalidPractice");
                var product=sector.Products
                    .FirstOrDefault(p=>p.ItemId==e.ItemId) ?? throw new CheckpointException("InvalidPractice");
                long before=practice.GetValueOrDefault(key);
                if(g.Xp!=Development.Practice(sector,product,g.Quantity,before))
                    throw new CheckpointException("InvalidPractice");
                practice[key]=before+g.Xp;
                book.Add(g);
            }
            else if(book.Settle(e) is {} expected && (!payments.Remove(e.Sequence,out var actual) || actual!=expected))
                throw new CheckpointException("InvalidPaidExperience");
        }
        if(batches.Count!=0 || payments.Count!=0) throw new CheckpointException("UnmatchedExperience");
        if(restore) { _uncredited=remaining; _practice=practice; }
    }
}

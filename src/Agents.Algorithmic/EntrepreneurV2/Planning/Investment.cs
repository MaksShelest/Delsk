using Simulation.Core;

namespace Agents.Algorithmic;

// Параметры ввода не заменяют горизонт окупаемости.
internal sealed record Commission(long Ready,long Owner,long FirstUse,long Baseline,long Increment,long Operating);
internal sealed record Reservation(string Key,long Since,long Due);
internal sealed record ProjectTiming(string Key,long Tick,long Horizon,long Outlay,long Minimum,long Ready,
    long Owner,long FirstUse,long Payback,long Latest,long Now,long After,long Review,long Without,string Decision);

internal sealed class RecoveryState(string mode)
{
    public string Mode { get; init; } = mode;
    public Reservation? Deferred { get; set; }
    public ProjectTiming? Last { get; set; }
    public long Evaluations { get; set; }
    public long Postponed { get; set; }
    public long Started { get; set; }
    public long Abandoned { get; set; }
    internal bool Valid() => Mode is "V2E6311" or "V2F6311" or "V2R6311" or "V5" or "V6" or "V7" or "V8" or "V9" &&
        (Deferred==null || Deferred.Since>=0 && Deferred.Due>=Deferred.Since && !string.IsNullOrEmpty(Deferred.Key)) &&
        Evaluations>=0 && Postponed>=0 && Started>=0 && Abandoned>=0;
}

internal static class Investment
{
    internal static long WorkingCapital(Business b) => b.WorkingReserve??=b.Reserve+2*b.Lines.Sum(x=>x.BatchCost)
        +(b.Plan==null?0:b.Lines.Sum(l=>l.Recipe.Ingredients.Sum(i=>Math.Max(0,i.Quantity-Business.Free(l.Input,i.ItemId))*b.Base(i.ItemId)))
            +b.Lines.DistinctBy(l=>l.Id).Sum(l=>l.Service?.Parts.Sum(p=>p.Due*b.Base(p.Item))??0))
        + (b.Cooperative ? CommittedBudget(b) : 0);

    // Свободный остаток после стройки должен выдержать закупки, которые
    // предприятие вправе выполнить без нового решения предпринимателя.
    private static long CommittedBudget(Business b)
    {
        long reserve=0;
        foreach(var l in b.Lines.DistinctBy(l=>l.Id))
            if(l.Plant.Delegation is {Policy:{Paused:false,Supply:true} policy} work)
                reserve+=Math.Max(0,policy.BudgetMinor-work.SpentMinor);
        return reserve;
    }

    // У всех строк один конец интервала. Общие поступления и расходы сокращаются.
    // Benefit — добавка Strategy после эксплуатационных расходов. Ввод вычтен ровно один раз.
    internal static ProjectTiming Compare(Business b,Intent candidate,Intent? operation)
    {
        var p=candidate.Project!;
        var plan=p.Entry!;
        long horizon=p.Horizon;
        long remaining=Math.Max(1,horizon-plan.Ready);
        long net=(long)((Int128)p.Forecast*(100-candidate.Details.RiskPercent)/100);
        if(b.Stage>=4)net-=b.TimeCost(plan.Owner);
        long payback=net<=0 ? long.MaxValue : plan.Ready+Flow.Ceil(p.Cost*remaining,net);
        long latest=Math.Max(0,horizon-payback);
        long next=Math.Max(b.Settings.DecisionIntervalTicks,operation?.Details.Duration??0);
        long review=Math.Max(next,b.Memory.StrategyAt-b.Tick);
        long minimum=b.Cash-p.Cost-WorkingCapital(b)+b.Reserve;
        long Value(long delay) => (long)((Int128)net*Math.Max(0,remaining-delay)/remaining)-p.Cost;
        var pending=b.Recovery!.Deferred;
        string key=candidate.Key+":"+p.Model;
        long since=pending?.Key==key?pending.Since:b.Tick;
        long due=since+Math.Min(latest,b.CrisisTicks);
        long loss=0;
        bool urgent=false;
        if (operation!=null)
        {
            var d=operation.Details;
            var l=b.Lines.FirstOrDefault(x=>x.Workshop.Id==d.Workshop);
            // Груз в руках, обязательная поставка и забитый выход важнее очередности вложений.
            urgent=b.Bag.OccupiedVolume>0 && operation.Goal is "SellCapital" or "SellCityGoods" or "DeliverInput" or "StowCargo" ||
                d.Constraint is "NoOutputSpace" or "NoBoxes" or "InterruptedTravel" ||
                b.O.OwnDeliveryContracts.Any(x=>x.Supplier==b.O.Participant.Id && x.UnprovidedQuantity>0 &&
                    x.DeadlineTick<=b.Tick+plan.Owner+next);
            if (operation.Goal=="HaulOutput" && l!=null)
            {
                long arrival=b.Tick+Math.Max(1,d.Duration-b.O.Map.TradeWindowTicks)+1;
                long expiring=b.Orders(d.Item).Where(o=> (o.CutoffTick??o.ExpiresAtTick) is {} end &&
                    end>=arrival && end<arrival+plan.Owner).Sum(o=>o.RemainingQuantity);
                loss=Math.Min(d.Benefit,expiring*l.Price);
            }
            if (d.Constraint=="MissingInput" && l!=null && !l.InProcess)
                loss=Math.Max(0,l.Margin)*Math.Min(plan.Owner,Flow.Cycle(l))/Flow.Cycle(l);
        }
        long now=Value(0)-loss,after=Value(next),later=Value(review);
        string decision=minimum<b.Reserve || plan.FirstUse>=horizon || Math.Max(now,after)<=0 ? "Decline" :
            urgent ? "Review" : after>now && (now<=0 || b.Tick<due) ? "After" : "Now";
        return new(key,b.Tick,horizon,p.Cost,minimum,plan.Ready,plan.Owner,plan.FirstUse,payback,due,
            now,after,later,0,decision);
    }
}

internal sealed partial class Options
{
    // Операционные оценки сравниваются только друг с другом. Вложения — по приросту
    // на общем горизонте. Отсрочку нельзя продлить повторной генерацией предложения.
    private Choice[] Projects(Choice[] operational,RecoveryState state)
    {
        if (!choices.Any(x=>x.Plan.Project!=null))
        {
            if (state.Deferred!=null && b.Tick>state.Deferred.Due)
            {
                state.Deferred=null;
                state.Abandoned++;
            }
            return operational;
        }
        Measure?.Invoke("investment",true);
        var best=choices.Where(x=>x.Plan.Project!=null)
            .Select(x=>(Choice:x,Plan:Investment.Compare(b,x.Plan,operational.FirstOrDefault()?.Plan)))
            .OrderByDescending(x=>x.Plan.Decision!="Decline")
            .ThenByDescending(x=>x.Plan.Key==state.Deferred?.Key)
            .ThenByDescending(x=>Math.Max(x.Plan.Now,x.Plan.After))
            .ThenBy(x=>x.Plan.Key,StringComparer.Ordinal).First();
        Measure?.Invoke("investment",false);
        var plan=best.Plan;
        state.Last=plan;
        state.Evaluations++;
        if (plan.Decision=="Now")
        {
            state.Started++;
            state.Deferred=null;
            return [best.Choice,..operational.Take(3)];
        }
        if (plan.Decision=="Decline")
        {
            state.Abandoned++;
            if (state.Deferred?.Key==plan.Key) state.Deferred=null;
        }
        else
        {
            state.Postponed++;
            if (state.Deferred?.Key!=plan.Key) state.Deferred=new(plan.Key,b.Tick,plan.Latest);
        }
        return operational;
    }
}

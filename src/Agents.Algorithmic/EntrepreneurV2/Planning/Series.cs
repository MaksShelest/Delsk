using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

// Количество комплектов до следующего экономичного посещения. Порог повторной
// заявки и величина пополнения различны. Заказ и приход остаются решениями Core.
internal static class Series
{
    internal static long Horizon(long cycle,long lead,long running,long samples)
    {
        long use=samples>0 ? Math.Min(100,100*running/samples) : 0;
        return Math.Clamp(2*lead+cycle+3*use,100,500);
    }

    internal static long Cycles(long cycle,long horizon,long running,long samples,long demand,long stockRoom,
        long funds,long safety,long ordered=0)
    {
        long expected=Ceil(horizon*running,Math.Max(1,samples)*cycle);
        long limit=Math.Min(demand,Math.Min(stockRoom,funds));
        // Поручение важнее прогноза, но не создаёт средств. Соседняя
        // линия уже могла получить часть того же заказа при распределении.
        long requested=Math.Max(expected+safety,Math.Min(ordered,Ceil(horizon,cycle)));
        return Math.Max(0,Math.Min(limit,requested));
    }

    internal static bool Repeated(Business b,Line l) => (b.Stable || b.Cooperative) && l.Paid>0 &&
        b.Memory.Sales.Count(x=>x.Item==l.Product && x.Units>0 && b.Tick/250-x.Period<6)>=2;

    internal static StockForecast Forecast(Business b,Line l,long committed,long demand,long funds)
    {
        long lead=2*b.Living!.ReviewTicks;
        foreach (var part in l.Recipe.Ingredients)
        {
            var history=b.Memory.Supplies.Find(x=>x.Plant==l.Id && x.Item==part.ItemId);
            if (history is {Trips:>0})
                lead=Math.Max(lead,history.MeanTicks+Ceil(history.AbsoluteError,history.Trips));
        }
        var h=b.Portfolio!.History.Find(x=>x.Id==l.Workshop.Id && x.Recipe==l.Recipe.Id);
        long volume=l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Volume(i.ItemId));
        long room=Math.Min(b.Room(l.Output,l.Product)/l.Recipe.OutputQuantity,l.Input.Capacity/Math.Max(1,volume));
        bool switching=b.Industry?.Focus is {} f && f.Plant==l.Id && f.Recipe!=l.Recipe.Id;
        long use=h is {Samples:>=5} ? Math.Min(100,100*(h.Running+h.Starved)/h.Samples) : 100;
        var mode=switching ? StockMode.Minimal : Repeated(b,l) ? StockMode.Series : StockMode.Standard;
        return StockForecast.Calculate(Cycle(l),lead,b.Living.ReviewTicks,mode,demand,room,funds,
            Ceil(committed-l.Held,l.Recipe.OutputQuantity),use);
    }

    internal static ProductionTarget? Instruction(Business b,Line l)
    {
        if (!b.PlansSeries(l) || !b.Batches.TryGetValue(l.Workshop.Id,out long target) || target<=0) return null;
        var f=Forecast(b,l,0,target,target);
        // Если закупка не длиннее обычного плеча, не сбрасываем очередь
        // перевозчика ради повторной записи той же политики.
        if (b.Stable && target<=f.Reorder) return null;
        return new(l.Recipe.Id,target,Math.Min(target,Math.Max(1,f.Reorder)),b.Tick+Math.Max(f.Horizon,b.Living!.StrategyTicks*2));
    }

    internal static long Plan(Business b,Line l,long committed,long demand,long funds)
    {
        var r=l.Recipe;
        var h=b.Portfolio!.History.Find(x=>x.Id==l.Workshop.Id && x.Recipe==r.Id);
        long cycle=Cycle(l);
        if(h is not {Samples:>=5} || l.Paid==0 || b.Industry?.Focus is {} f && f.Plant==l.Id && f.Recipe!=r.Id)
            return Math.Min(demand,Ceil(250,cycle));
        long lead=b.Living!.ReviewTicks*2;
        foreach(var part in r.Ingredients)
        {
            var history=b.Memory.Supplies.Find(x=>x.Plant==l.Id && x.Item==part.ItemId);
            if(history is {Trips:>0})
                lead=Math.Max(lead,history.MeanTicks+Ceil(history.AbsoluteError,history.Trips));
        }
        // Если все заняты, закладываем повторный осмотр очереди, но не весь
        // оборот автомобиля как потерянное время предпринимателя.
        if(!b.O.OwnLogistics.Any(x=>x.EnterpriseId==l.Plant.Id && x.Trip==null && x.InboundEnabled))
            lead+=b.Living.ReviewTicks;
        long horizon=Horizon(cycle,lead,h.Running,h.Samples);
        long orders=Ceil(committed-l.Held,r.OutputQuantity);
        long room=Math.Min(b.Room(l.Output,l.Product)/r.OutputQuantity,
            l.Input.Capacity/r.Ingredients.Sum(i=>i.Quantity*b.Volume(i.ItemId)));
        // Замеренная загрузка при нехватке материалов занижает расход
        // после подвоза. Пропущенные циклы учитываем лишь до оплаченного темпа.
        long starved=Ceil(h.Starved*horizon,h.Samples*cycle);
        long paid=Ceil(l.Paid*horizon,Math.Max(1,b.Memory.Economy!.Exposure(b.Tick))*r.OutputQuantity);
        return Cycles(cycle,horizon,h.Running,h.Samples,demand,room,funds,1+Math.Min(starved,paid),orders);
    }

    // Перевозка мелкого остатка оправданна, если не дожидаемся следующего
    // решения. Иначе сравниваем отдельный рейс с пополнением после расхода.
    internal static bool Wait(long missing,long batch,long stock,long untilEmpty,long lead,long review) =>
        missing<batch && stock>=batch && untilEmpty>lead+review;

    internal static bool Pressure(Business b,Line l)
    {
        if(l.Full) return true;
        long room=b.Room(l.Output,l.Product);
        long batch=l.Recipe.OutputQuantity;
        return l.Held>=batch*2 && room<=batch*(1+Ceil(b.Living!.ReviewTicks*2,Cycle(l)));
    }
}

using Simulation.Core;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

internal sealed partial class GrowthMemory
{
    // Открытая заявка и история её публикаций относятся к одному потоку.
    // Долгий заказ может присутствовать в нескольких соседних корзинах.
    // Не умножаем остаток на число снимков и не обещаем себе разовую сделку
    // после её закрытия. Окно для Evidence в ProductionPlan равно 250 тикам.
    internal static long OrderShare(long live,IReadOnlyList<ObservationWindow> history,
        Func<ObservationWindow,long> quantity,long rivals)
    {
        long recurring=history.Count(w=>quantity(w)>0)>=2 ? history.Sum(quantity)/history.Count : 0;
        return Ceil(Math.Max(live,recurring),1+rivals);
    }

    private static long LocalDemand(Business b,string item,MarketOutlook market,ObservationWindow[] history,
        long city,long arrival)
    {
        var retail=b.O.Retail!;
        long available=retail.InstitutionalOrders.Where(o=>o.Status=="Open" && o.Item==item && o.Deadline>arrival)
            .Sum(o=>Math.Min(o.Remaining,o.Held/Math.Max(1,o.Ceiling)));
        long municipal=OrderShare(available,history,w=>w.PublicNeed,market.Competitors);
        long privateNeed=retail.Demand.Where(d=>d.Buyer!=b.Actor && d.Item==item &&
            (d.UntilTick==0 || d.UntilTick>arrival)).Sum(d=>d.Funded);
        long business=OrderShare(privateNeed,history,w=>w.Components,market.Competitors);
        // В Forecast доля конкурентов и их свободная выкладка уже учтены.
        return municipal+business+Math.Max(city,market.Deadline>=arrival ? market.Spot : 0);
    }

    // Доход от экономии на прежнем объёме остаётся целиком. Вклад роста
    // выпуска зависит от того, как часто цех фактически перерабатывал сырьё.
    // Пустая полка при платёжеспособном спросе подкрепляет прогноз только
    // в пределах времени, когда не мешали дефицит сырья, штата и места.
    internal static long RealizableGain(long increment,long contribution,long current,long proposed,
        CapacityHistory? h,long shortages,long samples)
    {
        if (increment<=0 || contribution<=0 || proposed<=current) return increment;
        long speed=Math.Min(increment,(long)((Int128)contribution*(proposed-current)/proposed));
        if (h is not { Samples:>0 }) return increment-speed;
        long available=h.Samples-h.Starved-h.Full-h.Staff;
        long activity=h.Running+(available-h.Running)*shortages/Math.Max(1,samples);
        return increment-speed+(long)((Int128)speed*activity/h.Samples);
    }

    // Продолжение работы существующего завода не требует повторной покупки
    // всего выпуска. Для постройки учитываем подъезд к поставщикам в обе
    // стороны, фактическое число загрузок и погрузку недостающего объёма.
    private static long SetupTravel(Business b,Line line,IEnumerable<MaterialCost> parts)
    {
        long total=0;
        Cell plant=line.Input.Position;
        foreach (var group in parts.GroupBy(x=>x.ItemId))
        {
            long quantity=Math.Max(0,group.Sum(x=>x.Quantity)-Business.Free(line.Input,group.Key));
            if (quantity==0) continue;
            long size=b.Volume(group.Key);
            if (size>b.Bag.Capacity) return 1000000;
            var supplier=b.O.Retail!.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Open &&
                    x.Shelf.Item==group.Key && x.CanOrder>=quantity && x.Shelf.Price<=Import(b,group.Key))
                .OrderBy(x=>x.Shelf.Price).ThenBy(x=>x.Shelf.Shop).FirstOrDefault();
            var at=supplier?.Position??b.O.ProductionContent!.Terminal;
            long there=b.Travel(plant,at), back=b.Travel(at,plant);
            if (there>=1000000 || back>=1000000) return 1000000;
            total+=Ceil(quantity,b.Bag.Capacity/size)*(there+back)+2*Handling(b,quantity*size);
        }
        return total;
    }
}

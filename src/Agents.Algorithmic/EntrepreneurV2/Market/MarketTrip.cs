using Simulation.Core;

namespace Agents.Algorithmic;

internal sealed partial class Options
{
    // Короткое объявление можно дать перед длинной дорогой, если экономия
    // перекрывает задержку. Срочное снабжение и уже принятый план не прерываем.
    private Choice[] MarketTrip(Choice[] ranked)
    {
        var top=ranked[0];
        Choice[] Pick(Choice c)=>[c,..ranked.Where(x=>x!=c).Take(3)];
        if (top.Plan.Goal is "HaulOutput" or "Harvest" or "OwnSupply" &&
            top.Plan.Details.Constraint!="MissingInput" && top.Plan.Details.Duration>10 &&
            choices.Where(c=>c.Plan.Goal=="PublishNeed" && c.Plan.Steps[0].NeedUntilTick>b.Tick+20)
                .MaxBy(c=>c.Score) is {} request &&
            request.Plan.Details.Benefit>top.Score*b.Settings.DecisionIntervalTicks/100)
            return Pick(request);
        if (top.Plan.Goal!="HaulOutput" || b.O.ProductionContent is not {} port) return ranked;
        var sale=choices.FirstOrDefault(c=>c.Plan.Goal is "Trial" or "StockShelf" &&
            c.Plan.Details.Plant==top.Plan.Details.Plant && c.Plan.Details.Item==top.Plan.Details.Item);
        if (sale==null) return ranked;
        if (b.Forecast!=null)
        {
            // Отдельная проверка уже вычла время, риск и доступную альтернативу экспорта.
            return sale.Score>=top.Score || sale.Plan.Details.Benefit-sale.Plan.Details.Cost>=
                top.Plan.Details.Benefit*9/10 && sale.Plan.Details.Duration<=top.Plan.Details.Duration
                ? Pick(sale) : ranked;
        }
        var lot=sale.Plan.Steps[^1];
        long total=sale.Plan.Steps.First(x=>x.Kind==ActionKind.Transfer).Quantity;
        var store=b.Store(lot.Destination);
        long detour=Math.Max(0,sale.Plan.Details.Duration+b.Travel(store.Position,port.Terminal)
            +Flow.Handling(b,(total-lot.Quantity)*b.Volume(lot.ItemId))+b.O.Map.TradeWindowTicks-top.Plan.Details.Duration);
        long forecast=top.Plan.Details.Benefit*detour/Math.Max(1,top.Plan.Details.Duration+10);
        if (sale.Plan.Goal=="Trial") forecast=Math.Min(forecast,detour*b.Settings.BaseWageMinor);
        long premium=sale.Plan.Details.Benefit-sale.Plan.Details.Cost-
            lot.Quantity*top.Plan.Details.Benefit/Math.Max(1,top.Plan.Steps.First(x=>x.Kind==ActionKind.Transfer).Quantity);
        // Стоимость одной пробы ограничена долей свободного капитала, включая задержку экспорта.
        long allowance=sale.Plan.Goal=="Trial" ? sale.Plan.Details.Available-sale.Plan.Details.Cost : 0;
        if (forecast<=premium+allowance && detour<=b.CrisisTicks) return Pick(sale);
        return ranked;
    }
}

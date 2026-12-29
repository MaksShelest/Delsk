namespace Simulation.Core;

// Число комплектов, а не единиц сырья. Учитываем время до следующей
// возможности пополнения отдельно от объёма самого пополнения.
public readonly record struct StockForecast(long Horizon, long Capacity, long Reorder, long Target)
{
    public static StockForecast Calculate(long cycle, long lead, long review, StockMode mode, long demand,
        long room, long funds, long committed = 0, long usePercent = 100, long safety = 1)
    {
        if (cycle<=0 || lead<0 || review<=0 || safety<0) throw new ArgumentOutOfRangeException();
        long horizon = Math.Clamp(mode switch
        {
            StockMode.Minimal => lead+review,
            StockMode.Standard => 2*lead+4*review,
            StockMode.Extended => 3*lead+8*review,
            _ => 4*lead+12*review
        },100,500);
        long capacity = 1+(horizon-1)/cycle;
        long threshold = 1+(lead+review-1)/cycle+safety;
        // Исполнимый долгий договор может выходить за горизонт обычного запаса.
        long expected = Math.Max(threshold,(capacity*Math.Clamp(usePercent,0,100)+99)/100);
        long target = Math.Max(0, Math.Min(Math.Min(funds,room),
            Math.Max(committed, Math.Min(demand,expected))));
        return new(horizon,capacity,Math.Min(threshold,target),target);
    }
}

// Короткое поручение владельца применимо только к выбранному рецепту.
public sealed record ProductionTarget(string Recipe, long Batches, long Reorder, long Until);

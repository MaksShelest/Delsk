using Simulation.Core;

internal sealed record MeasuredCycle(long Route,long Actor,long Vehicle,long Start)
{
    public long? End { get; set; }
    public string Status { get; set; }="open";
    public bool Partial { get; set; }
    public long Wages { get; set; }
    public long Loaded { get; set; }
    public long Delivered { get; set; }
    public long Sold { get; set; }
    internal bool HasActivity => Wages!=0 || Loaded!=0 || Delivered!=0 || Sold!=0;

    // HaulClosed закрывает поручение, но при развороте может не быть
    // RouteCompleted. Выгрузка остатка дома не означает доставку по адресу.
    // Зарплата приходит и после события завершения в пределах того же тика.
    internal void Observe(SimulationEvent e,long tick)
    {
        switch (e.Type)
        {
            case "RouteWages": Wages+=e.AmountMinor; break;
            case "RouteLoaded": Loaded+=e.Quantity; break;
            case "RouteUnloaded": Delivered+=e.Quantity; break;
            case "RouteSold": Sold+=e.Quantity; break;
            case "RouteCompleted": End=tick; Status="completed"; break;
            case "HaulClosed" when End==null: End=tick; Status="interrupted"; break;
        }
    }

    internal static bool Close(Dictionary<long,MeasuredCycle> open,List<MeasuredCycle> history,long route,long tick)
    {
        if (!open.TryGetValue(route,out var cycle) || cycle.End!=tick) return false;
        open.Remove(route);
        bool completed=cycle.Status=="completed";
        if (completed || cycle.HasActivity) history.Add(cycle);
        return completed;
    }
}

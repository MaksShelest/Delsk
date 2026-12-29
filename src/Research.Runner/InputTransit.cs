using Simulation.Core;

internal static class InputTransit
{
    // У прямого рейса весь принятый груз зарезервирован в кузове. При
    // частичной погрузке или разгрузке считаем только фактический остаток.
    internal static long Direct(LogisticsTripView trip,InventoryId input,string item) =>
        trip.ItemId==item && trip.Freight is {} f && f.Destination==input &&
        trip.State is "Loading" or "Outbound" or "ReturningInput" or "Unloading" ? f.Cargo : 0;

    // Для маршрута есть только план разгрузок. Уже имеющийся груз делим
    // по порядку оставшихся адресов, без будущих закупок и повторного круга.
    internal static long Planned(RouteRun run,InventoryId input,string item,long aboard)
    {
        if (run.Paused || run.Homing || run.State=="Completed" || aboard<=0) return 0;
        long result=0;
        for (int i=run.Stop;i<run.Plan.Stops.Length && aboard>0;i++)
        {
            var actions=run.Plan.Stops[i].Actions;
            for (int j=i==run.Stop?run.Operation:0;j<actions.Length && aboard>0;j++)
            {
                var action=actions[j];
                if (action.Load || action.Item!=item) continue;
                bool current=i==run.Stop && j==run.Operation;
                long limit=current && run.Goal>0 ? Math.Max(0,run.Goal-run.Handled) :
                    action.Units>0 ? action.Units : aboard;
                long quantity=Math.Min(limit,aboard);
                if (action.Inventory==input.Value) result+=quantity;
                aboard-=quantity;
            }
        }
        return result;
    }
}

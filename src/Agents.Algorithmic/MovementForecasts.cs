using Simulation.Core;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
namespace Agents.Algorithmic;
public sealed partial class AlgorithmicController
{
    // Во время одного решения варианты повторяют одни и те же плечи маршрута.
    // Другая видимость, дорога, машина или такт дают другой объект наблюдения.
    private static readonly ConditionalWeakTable<ControllerObservation, ConcurrentDictionary<(Cell, Cell), long>> PersonalTimes = new();

    internal static long TravelTicks(ControllerObservation o,Cell source,Cell target)
    {
        if(o.Map.MovementSpeedDivisor==0)return (long)Distance(o.Map,source,target)*o.Map.MoveTicksPerCell;
        return PersonalTimes.GetOrCreateValue(o).GetOrAdd((source,target), static (leg, view) =>
            MovementTiming.TryPersonalTicks(view,leg.Item1,leg.Item2) ?? long.MaxValue/1000, o);
    }
    private static long FreightTicks(ControllerObservation o,LogisticsView? system,Cell source,Cell target)
    {
        if(o.Map.MovementSpeedDivisor==0)return (long)Distance(o.Map,source,target)*FreightCellEstimate(o);
        var vehicle=system is null?null:o.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==system.VehicleId);
        return MovementTiming.TryFreightTicks(o,source,target,vehicle?.Model,vehicle?.Vehicle.Id??0)??long.MaxValue/1000;
    }
}

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Только для агрегатора хоста. Проводка неизменяема, курсор принадлежит наблюдателю.
    internal LedgerEntry ResearchPosting(int index) => _economy.Ledger[index];

    internal (bool Loaded, bool Driving) ResearchCargo(ParticipantId id)
    {
        var vehicle = DrivenVehicle(id.Value);
        bool loaded = _economy.Inventories[_actors[id.Value].Inventory].Stock.Count > 0 ||
            vehicle is not null && VehicleCargo(vehicle).Stock.Count > 0;
        return (loaded, vehicle is not null);
    }

    // Для диагностики цеха с NoStaff проверяем состояние его собственной партии.
    // Зарезервированные под другую задачу запасы не считаются свободными.
    internal (string? Missing, bool OutputFull) ResearchShortage(long workshop)
    {
        var unit = ProductionUnit(workshop);
        if (unit.Batch is not null) return (null, false);
        var input = _economy.Inventories[unit.Input];
        foreach (var item in unit.Recipe.Ingredients)
            if (input.Free(item.ItemId) < item.Quantity) return (item.ItemId, false);
        var output = _economy.Inventories[unit.Output];
        return (null, output.Capacity - output.Occupied(_items) - output.Incoming <
            (Int128)unit.Recipe.OutputQuantity * _items[unit.Recipe.OutputItem].UnitVolume);
    }
}

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Только для агрегатора хоста. Проводка неизменяема, курсор принадлежит наблюдателю.
    // Покупка жителей уменьшает остаток, но не отменяет выплаченную зарплату.
    internal long ResearchPayrollMinor => checked(_economy.Accounts[_wages].Balance + _economy.WageTax + (_basket?.Paid ?? 0) + (_town?.Facts?.DurablePaid ?? 0));

    internal long? ResearchPublicJobs => _town?.Jobs.Sum();
    internal long? ResearchPublicPay => _town?.Salary.Sum();
    internal long? ResearchExpired => _town?.Expired;

    internal LedgerEntry ResearchPosting(int index) => _economy.Ledger[index];

    // Данные для окон исследования. Только чтение, без построения полной витрины транспорта.
    internal RoadCell? ResearchRoad(Cell cell) => _roads.GetValueOrDefault(cell);
    internal ImportStock? ResearchImport(string item) => _imports.GetValueOrDefault(item);
    internal long ResearchImportPrice(string item) => Content is null ? 0 :
        CurrentTerms().Imports.FirstOrDefault(x => x.ItemId == item)?.UnitPriceMinor ?? 0;
    internal (long Volume, long Capacity, bool Manual)? ResearchVehicle(long id)
    {
        if (!_vehicles.TryGetValue(id, out var vehicle) || _equipment.ContainsKey(id)) return null;
        var hold = VehicleCargo(vehicle);
        return (hold.Occupied(_items), hold.Capacity, vehicle.Driver != 0);
    }

    internal (bool Loaded, bool Driving, string Mode, long Units) ResearchCargo(ParticipantId id)
    {
        var vehicle = DrivenVehicle(id.Value);
        bool loaded = _economy.Inventories[_actors[id.Value].Inventory].Stock.Count > 0 ||
            vehicle is not null && VehicleCargo(vehicle).Stock.Count > 0;
        string mode=vehicle!=null ? _equipment.ContainsKey(vehicle.Id) ? "Machine" : "Car" :
            AttachedCart(id.Value) ? loaded ? "CartLoaded" : "CartEmpty" : loaded ? "WalkLoaded" : "WalkEmpty";
        return (loaded, vehicle is not null,mode, _economy.Inventories[_actors[id.Value].Inventory].Stock.Values.Sum());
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

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Только геометрия для наблюдения NPC и проверки уже выполняемого рейса.
    // Цена, доступность машины, право на товар, остатки и сроки сюда не входят.
    private readonly Dictionary<long, ServiceRoutes> _previewRoutes = [];
    private readonly HashSet<long> _checkedRoutes = [];
    private readonly record struct RouteKey(Cell From, Cell To, Cell Heading);

    private sealed class ServiceRoutes(OwnedVehicle vehicle, object walls, Dictionary<Cell,int> roads, HashSet<Cell> denied)
    {
        public readonly Dictionary<RouteKey, Cell[]> Paths = [];

        public bool Matches(SimulationEngine engine, OwnedVehicle car, HashSet<Cell> blocked)
        {
            if (vehicle.Owner != car.Owner || vehicle.ModelId != car.ModelId ||
                !ReferenceEquals(walls, engine._map.WallIdentity) || !denied.SetEquals(blocked) ||
                roads.Count != engine._roads.Count) return false;
            foreach (var (cell, level) in roads)
                if (engine.RoadLevel(cell) != level) return false;
            return true;
        }
    }

    private ServiceRoutes? PreviewRoutes(long id)
    {
        if (_controllerBatchView is null || !UsesAcceleratedMovement) return null;
        if (_checkedRoutes.Contains(id)) return _previewRoutes.GetValueOrDefault(id);
        _checkedRoutes.Add(id);
        return ValidatedRoutes(id);
    }

    private ServiceRoutes? ValidatedRoutes(long id)
    {

        // При работах и объездах доступ зависит от участника манёвра и границы района.
        // Не переносим такие пути между наблюдениями.
        if (_bypasses.Count != 0 || _roadWorks.Values.Any(w => w.Batch is not null))
        {
            _previewRoutes.Remove(id);
            return null;
        }

        // Правила, постоянные препятствия, коридоры, повороты и участки заданы
        // конфигурацией конкретного мира. Для изменяемых прав берём фактический
        // результат ControlCellAllowed на всех потенциально ограниченных клетках.
        var car = _vehicles[id];
        var denied = new HashSet<Cell>();
        if (UsesFreeVehicleControl)
        {
            var body = Body(car);
            void Check(Cell c) { if (!ControlCellAllowed(body, c)) denied.Add(c); }
            foreach (var plot in _plots.Values)
                if (plot.Owner.HasValue) Check(plot.Definition.Position);
            foreach (var site in _resources.Values)
                if (!site.Rules.Public) Check(site.Definition.Position);
            foreach (var stock in _dealerStock) Check(stock.Position);
            foreach (var other in _vehicles.Values)
                if (other.Id != id && StationaryExtractor(other)) Check(VehicleCargo(other).Position);
        }
        if (_previewRoutes.TryGetValue(id, out var saved) && saved.Matches(this, car, denied)) return saved;
        if (_previewRoutes.Count >= 8)
        {
            _previewRoutes.Clear();
            _checkedRoutes.Clear();
        }
        return _previewRoutes[id] = new(car, _map.WallIdentity, _roads.ToDictionary(p => p.Key, p => p.Value.Level), denied);
    }
}

using System.Collections.Immutable;
namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Только расчёты предыдущего шага, без зеркальных событий полки и рейса.
    public ImmutableArray<PaidSale> SalesAtBarrier(ParticipantId owner)
    {
        ImmutableArray<PaidSale>.Builder? rows = null;
        for (int i = _events.Count - 1; i >= 0 && _events[i].Tick == Tick; i--)
        {
            var e = _events[i];
            if (e.ActorId == owner && e.Quantity > 0 && e.AmountMinor > 0 &&
                e.Type is "ShopRevenue" or "DurablePurchase" or "ResidentPurchase" or "MunicipalFood" or
                    "WholesaleSale" or "InstitutionPurchase" or "KitSale" or "CapitalSaleSettled" or "ProvincialOutputPurchased" or "DeliveryReceived")
                (rows ??= ImmutableArray.CreateBuilder<PaidSale>()).Add(new(e.ItemId,e.Quantity,e.AmountMinor,e.Type));
        }
        return rows?.ToImmutable() ?? default;
    }

    // Только границы вычислений и счётчики. Часы и сбор статистики остаются в хосте.
    public event Action<string, long>? ObservationBoundary;
    public event Action<long, Cell, Cell, Cell, int>? ObservationRoute;

    private sealed record MovementNavigation(ImmutableArray<Cell> Corridor,ImmutableArray<Cell> Public,ImmutableArray<Cell> Restricted);
    private MovementNavigation? _controllerBatchNavigation;
    private MovementNavigation MovementNavigationSnapshot()
    {
        var layout=_config.Layout!;var plots=_plots.Values.Select(p=>p.Definition.Position).ToHashSet();
        var civic=layout.CivicObjects.SelectMany(s=>s.Footprint).ToHashSet();
        var available=layout.RoadCorridorCells.Where(c=>_map.Walkable(c)&&!plots.Contains(c)&&!civic.Contains(c)).ToArray();
        var legal=available.ToHashSet();var turns=layout.TurnCells.ToHashSet();var paved=_roads.Keys.ToHashSet();
        return new([..layout.RoadCorridorCells],[..available],[..layout.RoadCenterCells.Where(c=>!UsesFreeVehicleControl&&legal.Contains(c)&&!turns.Contains(c)&&RoadNeighbors(c).Count(paved.Contains)<3)]);
    }
    // Один публичный срез на барьер. Работы и трафик фильтруются в RoadsOf отдельно для каждого владельца.
    private ControllerMap? _controllerBatchMap;
    private ImmutableArray<PlotView>? _controllerBatchPlots;
    private RoadsState? _controllerBatchRoads;
    private ImmutableArray<Cell>? _controllerBatchWalls;
    private WorldView? _controllerBatchView;
    private ImmutableArray<CapitalOfferView>? _controllerBatchOffers;
    private CityEconomy? _controllerBatchEconomy;
    private ImmutableArray<MarketPricePoint>? _controllerBatchPrices,_controllerBatchHistory;
    private ImmutableArray<ResourceSiteView>? _controllerBatchResources;
    private (ImmutableArray<Cell> Anchors, ImmutableArray<Cell> Facing)? _controllerBatchParcels;
    /// <summary>Freeze one common read-only barrier, retaining the same per-actor allowlists.</summary>
    public ControllerObservation[] ObserveControllers(IEnumerable<(ParticipantId Actor,bool EconomicPlanning)> requests)
    {
        if(_stepping||_controllerBatchView is not null)throw new InvalidOperationException("Observation batch requires an idle barrier");
        var plan=requests.ToArray();
        try
        {
            ObservationBoundary?.Invoke("begin", 0);
            _controllerBatchView=Inspect();
            _controllerBatchPlots=[.._controllerBatchView.Plots];
            _controllerBatchRoads=InspectRoads();
            _controllerBatchWalls=BlockedCells();
            _controllerBatchOffers = _controllerBatchView.CapitalOffers.ToImmutableArray();
            ObservationBoundary?.Invoke("inspect", 0);
            _controllerBatchEconomy=PublicEconomy();
            ObservationBoundary?.Invoke("public-economy", 0);
            if(UsesAcceleratedMovement&&Roads is not null)_controllerBatchNavigation=MovementNavigationSnapshot();
            ObservationBoundary?.Invoke("navigation", 0);
            if (Development is not null) _controllerBatchParcels = ParcelAnchors();
            ObservationBoundary?.Invoke("parcels", 0);
            _controllerBatchPrices=PublicCapitalPrices(false);_controllerBatchHistory=PublicCapitalPrices(true);_controllerBatchResources=ResourceSites();
            ObservationBoundary?.Invoke("prices-resources", 0);
            var results = plan.Select(r=>ObserveController(r.Actor,r.EconomicPlanning)).ToArray();
            ObservationBoundary?.Invoke("end", 0);
            return results;
        }
        finally
        {_barrierDemand=null;_batchServiceSites=null;_checkedRoutes.Clear();_controllerBatchNavigation=null;_controllerBatchView=null;_controllerBatchRoads=null;_controllerBatchWalls=null;_controllerBatchMap=null;_controllerBatchPlots=null;_controllerBatchOffers=null;_controllerBatchEconomy=null;_controllerBatchPrices=null;_controllerBatchHistory=null;_controllerBatchResources=null;_controllerBatchParcels=null;}
    }
}

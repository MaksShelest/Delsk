using Simulation.Core;
using Simulation.Hosting;

/// <summary>Подробный режим хоста. Агрегаты не содержат инвентарей и текстов решений.</summary>
internal sealed class ObservationProfile
{
    private readonly SimulationEngine _engine;
    private readonly SessionMeasurements _parts = new();
    private SessionMeasurements.Mark _part, _quote, _route;
    private readonly HashSet<(long Vehicle, Cell From, Cell To, Cell Heading)> _keys = [];
    private readonly Dictionary<string,long> _first = [];
    private readonly List<object> _windows = [];
    private readonly long _start;
    private long _from, _visits, _searches, _hits, _quotes, _allowed, _eligible;
    private SessionMeasurements _window = new();
    private SessionMeasurements.Mark _barrier;

    public ObservationProfile(SimulationEngine engine)
    {
        _engine = engine;
        _from = _start = engine.Tick;
        engine.ObservationBoundary += Boundary;
        engine.ObservationRoute += Route;
    }

    private void Boundary(string phase, long actor)
    {
        if (phase == "begin")
        {
            if (actor == 0)
            {
                if (_engine.Tick - _from >= (_from - _start < 200 ? 10 : 100)) Flush();
                _barrier = _window.Start();
            }
            _part = _parts.Start();
            return;
        }
        if (phase == "search") { _route = _parts.Start(); return; }
        string name = actor == 0 ? phase : $"npc-{actor}-{phase}";
        if (phase == "eligible") { _eligible++; _first.TryAdd(name, _engine.Tick); return; }
        if (phase == "quote") { _quote = _parts.Start(); _quotes++; _first.TryAdd(name, _engine.Tick); return; }
        if (phase.StartsWith("result-", StringComparison.Ordinal))
        {
            if (phase == "result-Allowed") _allowed++;
            _parts.End(name, _quote);
            return;
        }
        if (phase == "end") { _window.End("batch", _barrier); return; }
        _parts.End(name, _part);
        _part = _parts.Start();
    }

    private void Route(long vehicle, Cell from, Cell to, Cell heading, int visited)
    {
        if (visited < 0) _hits++;
        else
        {
            _parts.End("search", _route);
            _visits += visited;
            _searches++;
        }
        if (_keys.Count < 4096) _keys.Add((vehicle, from, to, heading));
    }

    private void Flush()
    {
        var metrics = _window.Capture();
        if (metrics.Count == 0) return;
        _windows.Add(new { From = _from, To = _engine.Tick, Batch = metrics["batch"], Eligible = _eligible,
            Quotes = _quotes, Allowed = _allowed, Searches = _searches, Hits = _hits, Visits = _visits, DistinctKeys = _keys.Count });
        _from = _engine.Tick;
        _window = new();
        _keys.Clear();
        _eligible = _quotes = _allowed = _searches = _hits = _visits = 0;
    }
    public object Capture()
    {
        Flush();
        return new { Parts = _parts.Capture(), FirstTick = _first, Windows = _windows };
    }
}

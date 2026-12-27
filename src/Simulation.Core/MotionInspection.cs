namespace Simulation.Core;

// Только для исследовательского хоста. Наблюдения не являются входом контроллера.
internal readonly record struct MotionFrame(string Kind, long Id, long Owner, Cell Position, Cell? Next, Cell? Target,
    long Started, long Expected, long TripId, long Edge, int Bearing, int LaneX, int LaneZ,
    string Reason, string BlockerKind, long BlockerId, int Attempts, string Outcome);

public sealed partial class SimulationEngine
{
    // Только текущий тик. Никаких обращений к журналу, PRNG и создающему запись Traffic().
    private readonly Dictionary<(string Kind,long Id),(int Count,string Outcome)> _motionAttempts = [];
    private void MotionAttempt(string kind, long id, string outcome)
    {
        var key = (kind,id);
        _motionAttempts[key] = (_motionAttempts.GetValueOrDefault(key).Count + 1,outcome);
    }

    private (string Kind,long Id) MotionBlocker(Cell next, long actor, long vehicle)
    {
        if (!_map.Walkable(next)) return ("Terrain",0);
        if (NonBlockingTraffic)
        {
            foreach (var w in _roadWorks.Values)
                if (w.Vehicle!=vehicle && w.Batch?.Cell==next) return ("RoadWorks",w.Vehicle);
            return ("",0);
        }
        if (vehicle != 0)
        {
            foreach (var a in _actors.Values)
                if (a.Id != actor && DrivenVehicle(a.Id) is null && (a.Position == next ||
                    a.Job is { Kind:"Move",SegmentTicks:>0 } j && j.PathIndex+1 < j.Path.Length && j.Path[j.PathIndex+1] == next))
                    return ("Pedestrian",a.Id);
        }
        foreach (var v in RoadBodies())
            if (v.Id != vehicle && VehicleCargo(v).Position == next &&
                (vehicle == 0 || !ShareRoadCell(vehicle,v.Id,next))) return ("Vehicle",v.Id);
        foreach (var t in _traffic.Values)
            if (t.VehicleId != vehicle && (HasRoadProgress(t) && t.Index+1 < t.Path.Length && t.Path[t.Index+1] == next ||
                t.Steering is { ReservedCells.IsDefaultOrEmpty:false } s && s.ReservedCells.Contains(next)))
                return ("Vehicle",t.VehicleId);
        foreach (var stock in _dealerStock) if (stock.Position == next) return ("Dealer",stock.Id);
        foreach (var work in _roadWorks.Values) if (work.Batch?.Cell == next) return ("RoadWorks",work.Vehicle);
        return ("",0);
    }

    internal IEnumerable<MotionFrame> MotionFrames()
    {
        foreach (var actor in _actors.Values)
        {
            if (DrivenVehicle(actor.Id) is not null) continue;
            var job = actor.Job is { Kind:"Move" } j ? j : null;
            Cell? next = job is not null && job.PathIndex+1 < job.Path.Length ? job.Path[job.PathIndex+1] : null;
            var blocker = next is {} n && UsesFreeVehicleControl && PedestrianTrafficBlocked(n,actor.Id)
                ? MotionBlocker(n,actor.Id,0) : ("",0L);
            var (tries,outcome) = _motionAttempts.GetValueOrDefault(("Pedestrian",actor.Id));
            yield return new("Pedestrian",actor.Id,actor.Id,actor.Position,next,job?.Path[^1],
                job?.StartTick ?? 0,job is null ? 0 : job.CompletionTick-job.StartTick,
                job?.Id ?? 0,job?.SegmentTicks ?? 0,0,actor.OffsetX,actor.OffsetZ,
                blocker.Item1.Length > 0 ? "TrafficWaiting" : "",blocker.Item1,blocker.Item2,tries,outcome ?? "");
        }
        if (Roads is null) yield break;
        foreach (var body in RoadBodies())
        {
            var t = _traffic.GetValueOrDefault(body.Id);
            var at = VehicleCargo(body).Position;
            var line = VehicleLogistics(body.Id);
            var trip = line?.Trip is { State:"FetchingEmpty" or "Outbound" or "ReturningInput" or "ReturningEmpty" or "ReturningCargo" } f ? f : null;
            var job = body.Driver != 0 && _actors[body.Driver].Job is { Kind:"Move" } j ? j : null;
            Cell? next = t is not null && t.Index+1 < t.Path.Length ? t.Path[t.Index+1] : null;
            Cell? target = job?.Path[^1] ?? trip?.Path[^1] ?? t?.Resume ?? (next.HasValue ? t!.Path[^1] : null);
            long start = job?.StartTick ?? trip?.Freight?.StageStartedTick ?? Tick;
            long expected = job?.CompletionTick - start ?? (trip is not null ? trip.EndTick-start : 0);
            var reason = t?.Reason ?? "";
            if (line?.Reason is "NoStaff" or "NoMoney") reason = line.Reason;
            if (ExecutingService(body.Id) is {} service && _serviceRuns[service.Id] is {} run &&
                ServiceAutomatic(body.Id) && run.Stage is not ("Loading" or "Unloading" or "UnloadingReturn"))
            {
                target = ServiceTarget(service,run);
                start = run.StageStartedTick;
                if (run.Reason is "NoStaff" or "NoMoney") reason = run.Reason;
            }
            var blocker = next is {} n && !HasRoadProgress(t!) ? MotionBlocker(n,body.Driver,body.Id) : ("",0L);
            if (t is { YieldTo:>0, Reason:"YieldingInBay" }) blocker = ("Vehicle",t.YieldTo);
            var (tries,outcome) = _motionAttempts.GetValueOrDefault(("Vehicle",body.Id));
            var steering = t?.Steering;
            yield return new("Vehicle",body.Id,body.Owner.Value,at,next,target,start,expected,
                job?.Id ?? trip?.Id ?? 0,(t?.Progress ?? 0)*(long)MotionTimeScale + (t?.ProgressFraction ?? 0),
                steering?.Bearing ?? Bearing(body.FacingX,body.FacingZ),steering?.LaneX ?? 0,steering?.LaneZ ?? 0,
                reason,blocker.Item1,blocker.Item2,tries,outcome ?? "");
        }
    }
}

using Simulation.Core;

namespace Simulation.Hosting;

public sealed record MovementReport(long Tick, MovementStatus[] Objects);
public sealed record MovementStatus(string Kind, long Id, long Owner, Cell Position, Cell? Next, Cell? Target,
    long Started, long ExpectedTicks, long LastProgress, long WaitTicks, long MaxWait, long TotalWait,
    long Replans, long LastAttempt, string Reason, string BlockerKind, long BlockerId, string Resolution,
    long Conflicts, long Cycles, long Resolved, long Threshold, bool Warning, long LastConflict,
    string WorstReason, long WorstBlockerId, string WorstBlockerKind, long WorstTick, long Progress, long TripId,
    long WorstThreshold, long LongWait, long Edge = 0, int Bearing = 0, int LaneX = 0, int LaneZ = 0,
    long EpisodeAttempts = 0, bool InCycle = false, string Operation = "", long WaitSinceProgress = 0);

// Счётчики ограничены числом участников и машин. Восстанавливаются из отчёта, а не из состояния Core.
public sealed class MovementMonitor
{
    private readonly Dictionary<(string,long),MovementStatus> _states;
    private readonly Dictionary<(string,long),MotionFrame> _frames = [];
    private long _tick;

    public MovementMonitor(MovementReport? saved = null)
    {
        _states = saved?.Objects.ToDictionary(s => (s.Kind,s.Id)) ?? [];
        _tick = saved?.Tick ?? -1;
    }

    public MovementReport Capture() => new(_tick, [.._states.Values.OrderBy(x => x.Kind,StringComparer.Ordinal).ThenBy(x => x.Id)]);
    internal MovementStatus? Vehicle(long id) => _states.GetValueOrDefault(("Vehicle",id));
    internal IEnumerable<MovementStatus> Current => _states.Values;

    private bool Cycle(MotionFrame start)
    {
        var node = start;
        for (int i = 0; i < _frames.Count && node.BlockerId > 0; i++)
        {
            if (!_frames.TryGetValue((node.BlockerKind,node.BlockerId),out node) || node.Target is null) break;
            if (node.Id == start.Id && node.Kind == start.Kind) return true;
        }
        return false;
    }

    public void Sample(SimulationEngine engine)
    {
        if (engine.Tick <= _tick) return;
        _tick = engine.Tick;
        _frames.Clear();
        foreach (var frame in engine.MotionFrames()) _frames.Add((frame.Kind,frame.Id),frame);
        foreach (var (key,f) in _frames)
        {
            _states.TryGetValue(key,out var old);
            bool active = f.Target.HasValue;
            bool same = old is not null && active && old.Target == f.Target;
            bool moved = old is not null && (old.Position != f.Position ||
                (active || old.Target.HasValue) && (f.Edge > old.Edge || f.Bearing != old.Bearing ||
                f.LaneX != old.LaneX || f.LaneZ != old.LaneZ));
            bool economic = f.Reason is "NoMoney" or "NoStaff";
            long wait = active && !economic && !moved && same ? old!.WaitTicks + 1 : 0;
            long started = same ? old!.Started : active ? f.Started : 0;
            long expected = same ? old!.ExpectedTicks : Math.Max(0,f.Expected);
            // Ожидаемое время фиксируется в начале плеча. Отдельно даём запас на очередь и повороты.
            long threshold = same ? old!.Threshold : 12 + Math.Min(120,expected/2) +
                _frames.Values.Count(v => v.Target.HasValue && v.Next == f.Next)*2;
            // Повторная выдача оборванного задания открывает новый эпизод. Сохраняем
            // число реально проведённых в очереди тиков до физического продвижения.
            // Паузы между заданиями, ожидание денег и персонала сюда не входят.
            long stalled = moved ? 0 : (old?.WaitSinceProgress ?? 0) + (wait > 0 ? 1 : 0);
            bool cycle = wait > 0 && Cycle(f);
            long attempts = (wait > 0 ? old?.EpisodeAttempts ?? 0 : 0) + f.Attempts;
            string reason = !active ? "Idle" : economic ? f.Reason : moved ? "Moving" :
                cycle ? "MutualWait" : f.Reason is "YieldingInBay" or "YieldingToBay" ? "Yielding" :
                f.Reason is "WaitingForSafePath" or "ObstacleBraking" or "NoSafeVehiclePath" || f.Outcome == "NoPath" ? "NoPath" :
                attempts >= 3 ? "RepeatedReplan" : f.BlockerId != 0 || f.Reason is "TrafficWaiting" or "TurnSpaceOccupied" ? "TrafficWaiting" :
                wait > 0 ? "Blocked" : "Starting";
            bool worst = wait > (old?.MaxWait ?? 0);
            bool resumed = moved && old?.WaitTicks > 0;
            string resolution = resumed ? "Resumed" : old?.Target is not null && !active ?
                f.Position == old.Target ? "Arrived" : "Stopped" : f.Outcome != "" ? f.Outcome :
                wait == 1 ? "Waiting" : old?.Resolution ?? "";
            _states[key] = new(f.Kind,f.Id,f.Owner,f.Position,f.Next,f.Target,started,expected,
                moved ? _tick : old?.LastProgress ?? 0,wait,Math.Max(wait,old?.MaxWait ?? 0),
                (old?.TotalWait ?? 0)+(wait > 0 ? 1 : 0),(old?.Replans ?? 0)+f.Attempts,
                f.Attempts > 0 ? _tick : old?.LastAttempt ?? 0,reason,f.BlockerKind,f.BlockerId,resolution,
                (old?.Conflicts ?? 0)+(wait == 1 ? 1 : 0),(old?.Cycles ?? 0)+(cycle && old?.InCycle != true ? 1 : 0),
                (old?.Resolved ?? 0)+(resumed ? 1 : 0),threshold,wait >= threshold || wait > 0 && stalled >= 2*threshold,wait > 0 ? _tick : old?.LastConflict ?? 0,
                worst ? reason : old?.WorstReason ?? "",worst ? f.BlockerId : old?.WorstBlockerId ?? 0,
                worst ? f.BlockerKind : old?.WorstBlockerKind ?? "",worst ? _tick : old?.WorstTick ?? 0,
                (old?.Progress ?? 0)+(moved ? 1 : 0),f.TripId,worst ? threshold : old?.WorstThreshold ?? 0,
                (old?.LongWait ?? 0)+(wait == threshold ? 1 : 0),f.Edge,f.Bearing,f.LaneX,f.LaneZ,attempts,cycle,f.Reason,stalled);
        }
    }
}

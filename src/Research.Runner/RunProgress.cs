using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using Simulation.Hosting;
using Simulation.Core;

/// <summary>Лёгкий heartbeat исследования. Не читает экономику и не меняет Core.
/// Пока тик считается, файл обновляется, чтобы долгий шаг не выглядел как обрыв связи.
/// Author: Шелестов Максим Евгеньевич.</summary>
internal sealed class RunProgress : IDisposable
{
    private readonly string _path, _history, _directory;
    private readonly ActiveClock _active;
    private double _recorded = -5, _measured = -5;
    private long? _checkpointBytes;
    private long _requests, _resolved, _selected, _valid, _applied;
    private readonly Dictionary<string, long> _fallback = [];
    private readonly List<ControllerTurn> _pending = [];
    private object? _scale;
    private void Decision(ControllerTurn turn)
    {
        if (turn.Decision.ModelTrace is not { } trace) return;
        lock (_gate)
        {
            if (trace.Resolution == "Requested") _requests++;
            if (trace.Resolution is not ("ModelResolved" or "FallbackResolved")) return;
            _resolved++;
            if (trace.Evidence?.Parsed == true) _valid++;
            if (trace.Resolution == "ModelResolved")
            {
                _selected++;
                if (turn.CommandIds.Length > 0) _pending.Add(turn);
            }
            else _fallback[trace.ReasonCode] = _fallback.GetValueOrDefault(trace.ReasonCode) + 1;
        }
    }

    // Только поток мира читает результаты команд и размеры коллекций.
    public void Commit()
    {
        lock (_gate)
        {
            _pending.RemoveAll(turn =>
            {
                if (turn.CommandIds.Any(id => _session.Engine.Result(id)?.Status == ResultStatus.Accepted))
                {
                    _applied++;
                    return true;
                }
                return turn.CommandIds.All(id => _session.Engine.Result(id) != null);
            });
            if (_clock.Elapsed.TotalSeconds - _measured >= 5 || _session.Engine.Tick == _target)
            {
                _measured = _clock.Elapsed.TotalSeconds;
                var counts = _session.Engine.HistoryCounts;
                _scale = new { _session.Engine.Tick, Turns = _session.ControllerTurnCount, counts.Events, counts.Commands, counts.Postings };
            }
        }
    }
    private readonly GameSession _session;
    private readonly Func<object?> _modelQueue;
    private readonly ulong _seed;
    private readonly long _target, _start;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private readonly Timer _timer;
    private long _last = -1;
    private long _lastCompleted;
    private double _lastSeconds = -2;
    private double? _previousCpu;
    private string _status = "running";
    private bool _closed;
    private DateTimeOffset? _lastAdvancedAt;
    private double? _exportMilliseconds;
    private string? _lastSuccessfulAction, _checkpointWarning;
    private long? _checkpointTick;
    private object? _failure;
    public RunProgress(string directory, GameSession session, long target, ulong seed, Func<object?> modelQueue)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "run-progress.json");
        _directory = directory;
        _history = Path.Combine(directory, "performance.jsonl");
        File.WriteAllText(_history, "");
        _session = session;
        session.Measurements ??= new SessionMeasurements();
        session.ControllerDecided += Decision;
        _modelQueue = modelQueue;
        _seed = seed;
        _target = target;
        _start = _lastCompleted = session.Engine.Tick;
        _active = new(_start, target);
        Commit();
        session.TickCompleted += OnTickCompleted;
        Write(true);
        _timer = new Timer(_ => { try { Write(true); } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (ObjectDisposedException) { } }, null, 2000, 2000);
    }
    public void Write(bool force = false, string? status = null)
    {
        lock (_gate)
        {
            if (_closed) return;
            bool changed = status is not null && status != _status;
            if (status is not null) _status = status;
            long tick = Interlocked.Read(ref _lastCompleted);
            double since = _clock.Elapsed.TotalSeconds - _lastSeconds;
            bool moved = tick != _last;
            // Смена статуса сразу. Новый тик не чаще четырёх раз в секунду. Тот же тик — heartbeat раз в две секунды.
            if (!changed && !(moved && since >= 0.25) && !(since >= 2) && !(force && status is "completed" or "failed" or "cancelled" or "timeout")) return;
            double seconds = _clock.Elapsed.TotalSeconds;
            Persist(tick, seconds, changed);
            _last = tick;
            _lastSeconds = seconds;
        }
    }
    public void NoteExport(double milliseconds)
    {
        lock (_gate) { if (!_closed) { _exportMilliseconds = milliseconds; _lastSuccessfulAction = "artifacts-exported"; } }
    }
    public void NoteCheckpoint(long tick, long bytes)
    {
        lock (_gate) { _checkpointBytes = bytes; _checkpointTick = tick; _lastSuccessfulAction = "recovery-checkpoint-written"; }
    }
    public void NoteCheckpointWarning(string code)
    {
        lock (_gate) _checkpointWarning = code;
    }
    public void Finish(string status, string kind, string code, string message)
    {
        lock (_gate)
        {
            _failure = new { Kind = kind, Code = code, Message = message };
            try { Write(true, status); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
    private void Persist(long tick, double seconds, bool changed)
    {
        using var process = Process.GetCurrentProcess();
        if (tick != _last)
        {
            _lastAdvancedAt = DateTimeOffset.UtcNow;
            if (tick > _last && _last >= _start) _lastSuccessfulAction = "tick-committed";
        }
        double progressed = tick - _start;
        var rates = _active.Observe(seconds, tick, _status);
        long? Size(string name)
        {
            var file = new FileInfo(Path.Combine(_directory, name));
            return file.Exists ? file.Length : null;
        }
        double? recent = _status == "running" && _last >= _start && seconds > _lastSeconds
            ? (tick - _last) / (seconds - _lastSeconds) : null;
        double cpu = process.TotalProcessorTime.TotalSeconds;
        double? load = seconds > _lastSeconds ? (cpu - _previousCpu) / (seconds - _lastSeconds) : null;
        _previousCpu = cpu;
        var value = new
        {
            WorkerLimit = _session.Engine.ValidationWorkers, _session.Engine.ParallelChecks,
            CpuSeconds = cpu, CpuLoad = load, AllocatedBytes = GC.GetTotalAllocatedBytes(false),
            Version = 3, Status = _status, Phase = _status, Tick = tick, LastCompletedTick = tick, Target = _target, StartTick = _start,
            Percent = 100d * progressed / Math.Max(1, _target - _start), ElapsedSeconds = seconds,
            _active.BeforePause, _active.SimulationSeconds, _active.CheckpointSeconds, _active.ExportSeconds,
            ActiveSeconds = rates.Active, PauseSeconds = rates.Paused, ModelWaitSeconds = rates.Waiting,
            TicksPerSecond = rates.Average, TicksPerSecond30 = rates.Last30, TicksPerSecond60 = rates.Last60,
            EtaWindowSeconds = rates.Window, StalledSeconds = rates.Stalled, CheckpointBytes = _checkpointBytes,
            Phases = _session.Measurements?.Capture(), Scale = _scale,
            DataBytes = new { Samples = Size("economy-samples.jsonl"), Frames = Size("world-frames.jsonl"),
                Decisions = Size("live-decisions.jsonl"), Events = Size("live-events.jsonl") },
            Decisions = new { Requests = _requests, Resolved = _resolved, ValidIntents = _valid,
                RevalidatedSelections = _selected, AppliedDecisions = _applied, Fallbacks = _resolved - _selected,
                FallbackReasons = _fallback },
            RecentTicksPerSecond = recent,
            AverageTickMilliseconds = progressed > 0 && _active.SimulationSeconds > 0 ? Math.Round(_active.SimulationSeconds * 1000d / progressed, 3) : (double?)null,
            EstimatedRemainingSeconds = rates.Eta,
            LastAdvancedAt = _lastAdvancedAt, ExportMilliseconds = _exportMilliseconds,
            WorkingSetBytes = process.WorkingSet64, PeakWorkingSetBytes = process.PeakWorkingSet64,
            Seed = _seed.ToString(System.Globalization.CultureInfo.InvariantCulture), _session.Engine.ConfigHash, SimulationEngine.RulesVersion,
            LastSuccessfulAction = _lastSuccessfulAction, CheckpointTick = _checkpointTick,
            CheckpointWarning = _checkpointWarning, Failure = _failure, ModelQueue = _modelQueue(),
            _session.WaitingForModel, _session.Engine.WaitingForBallots, HeartbeatAt = DateTimeOffset.UtcNow,
            Scope = "Host wall time. Active excludes manual pauses. Tick rates use simulation seconds including model waits, excluding preflight, manual pauses, checkpoints and export. Phase totals overlap. Runtime counters sampled at heartbeat."
        };
        string json = JsonSerializer.Serialize(value, SimulationJson.Options);
        if (seconds - _recorded >= 5 || changed || _status is "completed" or "failed" or "cancelled" or "timeout")
        {
            File.AppendAllText(_history, json + "\n");
            _recorded = seconds;
        }
        File.WriteAllText(_path + ".tmp", json);
        // На Windows краткое чтение из Python может запретить замену открытого файла.
        // Повторяем только публикацию готового снимка. Постоянная ошибка остаётся видимой.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(_path + ".tmp", _path, true);
                return;
            }
            catch (Exception error) when (OperatingSystem.IsWindows() && attempt < 5 &&
                error is UnauthorizedAccessException or IOException && (error.HResult & 0xffff) is 5 or 32 or 33)
            {
                Thread.Sleep(10 * (attempt + 1));
            }
        }
    }
    public void Close()
    {
        lock (_gate) _closed = true;
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _session.ControllerDecided -= Decision;
            _session.TickCompleted -= OnTickCompleted;
            _timer.Dispose();
        }
    }
    private void OnTickCompleted(GameSession session) => Interlocked.Exchange(ref _lastCompleted, session.Engine.Tick);
    private int _disposed;
    public void Dispose() => Close();
}

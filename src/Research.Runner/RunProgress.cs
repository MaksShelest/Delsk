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
    private long? _checkpointBytes, _checkpointMs;
    private long _requests, _resolved, _selected, _valid, _applied;
    private readonly Dictionary<string, long> _fallback = [];
    private readonly List<ControllerTurn> _pending = [];
    private object? _scale;
    private object? _checkpointFault;
    private long _lastWindow=-1;
    public long? VerifiedTick => _checkpointTick;
    public void NoteFault(object fault) { lock (_gate) _checkpointFault=fault; }
    private void Decision(ControllerTurn turn)
    {
        if (turn.Decision.ModelTrace is null && turn.Decision.InvestmentId==null) return;
        lock (_gate)
        {
            if(turn.Decision.InvestmentId!=null&&turn.CommandIds.Length>0)_pending.Add(turn);
            if(turn.Decision.ModelTrace is not {} trace)return;
            if (trace.Resolution == "Requested") _requests++;
            if (trace.Resolution is not ("ModelResolved" or "FallbackResolved")) return;
            _resolved++;
            if (trace.Evidence?.Parsed == true) _valid++;
            if (trace.Resolution == "ModelResolved")
            {
                _selected++;
                if (trace.ReasonCode!="IntentAccepted"&&turn.Decision.InvestmentId==null&&turn.CommandIds.Length>0)_pending.Add(turn);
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
            if (_clock.Elapsed.TotalSeconds - _measured >= 5 || _session.Engine.Tick == _target || _session.Engine.Tick % 1000 == 0)
            {
                _measured = _clock.Elapsed.TotalSeconds;
                var counts = _session.Engine.HistoryCounts;
                _scale = new { _session.Engine.Tick, Turns = _session.ControllerTurnCount, counts.Events, counts.Commands, counts.Postings,
                    Cache = _session.Engine.HashCacheStatistics() };
            }
        }
    }
    private readonly GameSession _session;
    private readonly Func<object?> _modelQueue;
    internal Func<object?>? StrategyDecisions {get;init;}
    private readonly ulong _seed;
    private readonly long _target, _start;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private readonly Timer _timer;
    private long _last = -1;
    private long _lastCompleted;
    private double _lastSeconds = -2;
    private double? _previousCpu, _initialCpu, _peakCpu;
    private double _cpuAt;
    private string _status = "running";
    private bool _closed;
    private DateTimeOffset? _lastAdvancedAt;
    private double? _exportMilliseconds;
    private string? _lastSuccessfulAction, _checkpointWarning, _inspectionWarning;
    private long? _checkpointTick;
    private sealed record Recovery(long Tick, long Bytes, string Sha256, long PageBytes);
    private Recovery? _current, _previous;
    private string? _checkpointPath;
    private object? _failure;
    public RunProgress(string directory, GameSession session, long target, ulong seed, Func<object?> modelQueue, long checkpointInterval)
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
        _active = new(_start, target, checkpointInterval);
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
            bool window = tick != _lastWindow && (tick%1000==0 || tick==_target);
            if (!window && !changed && !(moved && since >= 0.25) && !(since >= 2) && !(force && status is "completed" or "failed" or "cancelled" or "timeout")) return;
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
    private static Recovery Identify(string path, long tick)
    {
        using var input = File.OpenRead(path);
        if (input.Length > CheckpointStore.MaximumPortableBytes) throw new CheckpointException("CheckpointTooLarge");
        return new(tick, input.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(input)),CheckpointStore.CheckPages(path));
    }
    public void NoteCheckpoint(long tick, string path,long? elapsedMs = null)
    {
        var proof = Identify(path, tick);
        lock (_gate)
        {
            _previous = path == _checkpointPath ? _current : null;
            _current = proof;
            _checkpointPath = path;
            _checkpointBytes = proof.Bytes + proof.PageBytes;
            _checkpointMs = elapsedMs;
            _checkpointTick = tick;
            _checkpointWarning = null;
            _lastSuccessfulAction = "recovery-checkpoint-written";
        }
    }
    public void NoteInspectionWarning(long tick, string code)
    {
        lock (_gate) _inspectionWarning = $"t{tick} · {code}";
    }
    public void NoteCheckpointWarning(string code)
    {
        // При ошибке ротации основной файл мог пропасть. Не приписываем его тик резервной копии.
        static bool Matches(string? path, Recovery? proof)
        {
            if (path is null || proof is null) return false;
            try { return proof == Identify(path, proof.Tick); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CheckpointException) { return false; }
        }
        var available = Matches(_checkpointPath, _current) ? _current :
            Matches(_checkpointPath + ".bak", _previous) ? _previous : null;
        lock (_gate)
        {
            _checkpointTick = available?.Tick;
            _checkpointBytes = available?.Bytes + available?.PageBytes;
            _checkpointMs = null;
            _checkpointWarning = code;
        }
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
        // Единица нагрузки — секунда CPU за секунду, не физическое ядро.
        _initialCpu ??= cpu;
        double? load = null;
        if (_previousCpu is null || seconds - _cpuAt >= .2)
        {
            if (_previousCpu.HasValue) {
                load = (cpu - _previousCpu.Value) / (seconds - _cpuAt);
                _peakCpu = Math.Max(load.Value, _peakCpu ?? 0);
            }
            _previousCpu = cpu;
            _cpuAt = seconds;
        }
        var value = new
        {
            ResearchMode = _session.ModeId, _session.PerTickHashes,
            WorkerLimit = _session.Engine.ValidationWorkers + (_session.PipelineHashes ? 1 : 0), _session.PipelineHashes, _session.IndexedHistory, _session.Engine.ParallelChecks,
            CpuSeconds = cpu, CpuLoad = load, CpuPeak = _peakCpu,
            CpuAverage = seconds > 0 ? (cpu - _initialCpu) / seconds : null, AllocatedBytes = GC.GetTotalAllocatedBytes(false),
            Version = 3, Status = _status, Phase = _status, Tick = tick, LastCompletedTick = tick, Target = _target, StartTick = _start,
            Percent = 100d * progressed / Math.Max(1, _target - _start), ElapsedSeconds = seconds,
            ServiceSeconds = Math.Max(0, rates.Active - _active.SimulationSeconds),
            _active.BeforePause, _active.SimulationSeconds, _active.CheckpointSeconds, _active.ExportSeconds,
            ActiveSeconds = rates.Active, PauseSeconds = rates.Paused, ModelWaitSeconds = rates.Waiting,
            TicksPerSecond = rates.Average, TicksPerSecond30 = rates.Last30, TicksPerSecond60 = rates.Last60,
            EtaWindowSeconds = rates.Window, StalledSeconds = rates.Stalled, CheckpointBytes = _checkpointBytes, CheckpointMs = _checkpointMs,
            Phases = _session.Measurements?.Capture(), Scale = _scale,
            Gc = new { Gen0=GC.CollectionCount(0), Gen1=GC.CollectionCount(1), Gen2=GC.CollectionCount(2),
                ManagedBytes=GC.GetTotalMemory(false), PauseMs=GC.GetTotalPauseDuration().TotalMilliseconds,
                LohBytes=GC.GetGCMemoryInfo().GenerationInfo.Length>3 ? GC.GetGCMemoryInfo().GenerationInfo[3].SizeAfterBytes : (long?)null },
            CheckpointFault = _checkpointFault,
            DataBytes = new { Samples = Size("economy-samples.jsonl"), Frames = Size("world-frames.jsonl"),
                Decisions = Size("strategy.jsonl") ?? Size("decisions.dag.zip") ?? Size("decisions.jsonl.gz") ?? Size("decisions.jsonl") ?? Size("live-decisions.jsonl"), Events = Size("events.jsonl") ?? Size("live-events.jsonl"), Ledger = Size("ledger.jsonl"), Commands = Size("commands.jsonl") },
            Decisions = StrategyDecisions?.Invoke() ?? new { Requests = _requests, Resolved = _resolved, ValidIntents = _valid,
                RevalidatedSelections = _selected, AppliedDecisions = _applied, Fallbacks = _resolved - _selected,
                FallbackReasons = _fallback },
            RecentTicksPerSecond = recent,
            AverageTickMilliseconds = progressed > 0 && _active.SimulationSeconds > 0 ? Math.Round(_active.SimulationSeconds * 1000d / progressed, 3) : (double?)null,
            EstimatedRemainingSeconds = rates.Eta, EtaTrend = _active.Trend, EtaBlocks = _active.Samples,
            EtaCheckpointSeconds = _active.SaveEstimate,
            LastAdvancedAt = _lastAdvancedAt, ExportMilliseconds = _exportMilliseconds,
            WorkingSetBytes = process.WorkingSet64, PeakWorkingSetBytes = process.PeakWorkingSet64,
            Seed = _seed.ToString(System.Globalization.CultureInfo.InvariantCulture), _session.Engine.ConfigHash, SimulationEngine.RulesVersion,
            LastSuccessfulAction = _lastSuccessfulAction, CheckpointTick = _checkpointTick,
            RecoveryFile = _current, RecoveryBackup = _previous,
            CheckpointWarning = _checkpointWarning, InspectionWarning = _inspectionWarning, Failure = _failure, ModelQueue = _modelQueue(),
            _session.WaitingForModel, _session.Engine.WaitingForBallots, HeartbeatAt = DateTimeOffset.UtcNow,
            Scope = "Host wall time. Active excludes manual pauses. Tick rates use simulation seconds including model waits, excluding preflight, manual pauses, checkpoints and export. Phase totals overlap. Runtime counters sampled at heartbeat."
        };
        string json = JsonSerializer.Serialize(value, SimulationJson.Options);
        if (tick != _lastWindow && (tick%1000==0 || tick==_target) || seconds - _recorded >= 5 || changed || _status is "completed" or "failed" or "cancelled" or "timeout")
        {
            File.AppendAllText(_history, json + "\n");
            _recorded = seconds;
            _lastWindow = tick;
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

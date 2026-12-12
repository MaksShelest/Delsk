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
    private readonly string _path;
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
        _session = session;
        _modelQueue = modelQueue;
        _seed = seed;
        _target = target;
        _start = _lastCompleted = session.Engine.Tick;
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
            if (!changed && !(moved && since >= 0.25) && !(since >= 2) && !(force && status is "completed" or "failed" or "cancelled")) return;
            double seconds = _clock.Elapsed.TotalSeconds;
            Persist(tick, seconds);
            _last = tick;
            _lastSeconds = seconds;
        }
    }
    public void NoteExport(double milliseconds)
    {
        lock (_gate) { if (!_closed) { _exportMilliseconds = milliseconds; _lastSuccessfulAction = "artifacts-exported"; } }
    }
    public void NoteCheckpoint(long tick)
    {
        lock (_gate) { _checkpointTick = tick; _lastSuccessfulAction = "recovery-checkpoint-written"; }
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
    private void Persist(long tick, double seconds)
    {
        using var process = Process.GetCurrentProcess();
        if (tick != _last)
        {
            _lastAdvancedAt = DateTimeOffset.UtcNow;
            if (tick > _last && _last >= _start) _lastSuccessfulAction = "tick-committed";
        }
        double progressed = tick - _start;
        double speed = seconds > 0 ? progressed / seconds : 0;
        double? recent = _status == "running" && _last >= _start && seconds > _lastSeconds
            ? (tick - _last) / (seconds - _lastSeconds) : null;
        var value = new
        {
            Version = 2, Status = _status, Phase = _status, Tick = tick, LastCompletedTick = tick, Target = _target, StartTick = _start,
            Percent = 100d * progressed / Math.Max(1, _target - _start), ElapsedSeconds = seconds,
            TicksPerSecond = speed,
            RecentTicksPerSecond = recent,
            AverageTickMilliseconds = progressed > 0 && seconds > 0 ? Math.Round(seconds * 1000d / progressed, 3) : (double?)null,
            EstimatedRemainingSeconds = speed > 0.05 && tick < _target ? Math.Round((_target - tick) / speed, 1) : (double?)null,
            LastAdvancedAt = _lastAdvancedAt, ExportMilliseconds = _exportMilliseconds,
            WorkingSetBytes = process.WorkingSet64, PeakWorkingSetBytes = process.PeakWorkingSet64,
            Seed = _seed.ToString(System.Globalization.CultureInfo.InvariantCulture), _session.Engine.ConfigHash, SimulationEngine.RulesVersion,
            LastSuccessfulAction = _lastSuccessfulAction, CheckpointTick = _checkpointTick,
            CheckpointWarning = _checkpointWarning, Failure = _failure, ModelQueue = _modelQueue(),
            _session.WaitingForModel, _session.Engine.WaitingForBallots, HeartbeatAt = DateTimeOffset.UtcNow,
            Scope = "Runner process memory and host elapsed time. TicksPerSecond is the run average; RecentTicksPerSecond covers the last heartbeat interval. The estimate uses the run average."
        };
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(value, SimulationJson.Options));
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
            _session.TickCompleted -= OnTickCompleted;
            _timer.Dispose();
        }
    }
    private void OnTickCompleted(GameSession session) => Interlocked.Exchange(ref _lastCompleted, session.Engine.Tick);
    private int _disposed;
    public void Dispose() => Close();
}

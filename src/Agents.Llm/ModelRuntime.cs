using System.Diagnostics;

namespace Agents.Llm;

/// <summary>Shared, bounded executor. Workers only publish immutable replies, never mutate a world.</summary>
public sealed class ModelRuntime : IDisposable
{
    private sealed class Work(ModelRequest request)
    {
        public ModelRequest Request { get; } = request;
        public long EnqueuedAt { get; } = Stopwatch.GetTimestamp();
        public CancellationTokenSource Cancellation { get; } = new();
        public bool Admitted, Started, Finished;
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    internal RequestMetrics? Metrics { get; set; }
    public void Measure() => Metrics = new();
    public object? Snapshot() { lock (_gate) return Metrics?.Snapshot(); }
    private readonly object _gate = new();
    private readonly ILocalModelAdapter _adapter;
    private readonly ModelRuntimeSettings _settings;
    private readonly long[] _actors;
    private readonly bool _advisory;
    private readonly bool _recordQueue;
    private readonly Dictionary<long, Work> _pending = [];
    private readonly List<Work> _waiting = [];
    private readonly Dictionary<long, ModelReply> _ready = [];
    private Dictionary<long, ModelReply> _frozen = [];
    private Work? _active;
    private string? _session;
    private long _epoch, _frozenTick = -1, _pumpedTick = -1;
    private long _ballotFrozen=-1,_ballotPumped=-1;
    public int BallotWaitMilliseconds => checked((_settings.QueueCapacity+2)*_settings.TimeoutMilliseconds);
    public void FreezeBallots(long barrier)
    { lock(_gate) { if(_ballotFrozen==barrier)return;_ballotFrozen=barrier;_frozen=new(_ready); } }
    public void PumpBallots(long barrier,long election)
    { lock(_gate) { if(_ballotPumped==barrier)return;_ballotPumped=barrier;_pumpedTick=-1;Pump(checked(election*30)); } }
    private bool _disposed;
    private ModelDrain? _drain;
    public bool Enabled { get; }
    public ModelRuntime(ILocalModelAdapter adapter, IEnumerable<long> actors, ModelRuntimeSettings? settings = null, bool enabled = true,
        bool advisory = false, bool recordQueue = false)
    {
        _settings = settings ?? new(); _settings.Validate(); _adapter = adapter; Enabled = enabled; _advisory = advisory;
        _recordQueue = recordQueue || advisory;
        _actors = actors.Distinct().Order().ToArray();
        if (_actors.Length is < 1 or > 64 || _actors.Any(a => a <= 0)) throw new ArgumentException("Invalid runtime actors");
    }
    public int ActiveRequests { get { lock (_gate) return _active is null ? 0 : 1; } }
    public bool HasReply(ModelRequest r) {lock(_gate)return r.SessionEpoch==_epoch && r.SessionId==_session && _ready.ContainsKey(r.ActorId);}
    public int WaitingRequests { get { lock (_gate) return _waiting.Count; } }
    public (int Active, int Waiting, int Ready, int Capacity) QueueStatus()
    {
        lock (_gate) return (_active is null ? 0 : 1, _waiting.Count, _ready.Count, _settings.QueueCapacity);
    }
    public void Bind(string session, long epoch)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is not null && _session != session || epoch < _epoch) throw new ArgumentException("Model runtime session mismatch");
            if (_session == session && _epoch == epoch) return;
            _session = session; _epoch = epoch;
            foreach (var work in _pending.Values) CancelWork(work);
            _pending.Clear(); _waiting.Clear(); _ready.Clear(); _frozen.Clear(); _frozenTick = _pumpedTick = -1;
            _ballotFrozen=_ballotPumped=-1;
            // An adapter that ignores cancellation still occupies the single physical slot.
        }
    }
    public bool Enqueue(ModelRequest request)
    {
        lock (_gate)
        {
            if (_disposed || request.SessionId != _session || request.SessionEpoch != _epoch ||
                !_actors.Contains(request.ActorId) || _pending.ContainsKey(request.ActorId)) return false;
            Metrics?.Created();
            var work = new Work(request); _pending.Add(request.ActorId, work); _waiting.Add(work);
            // Admission is resolved after every participant has submitted, not by caller order.
            return true;
        }
    }
    public ModelReply? Peek(ModelRequest request)
    {lock(_gate)return _pending.TryGetValue(request.ActorId,out var w) && w.Request==request ? _ready.GetValueOrDefault(request.ActorId):null;}
    public bool Retry(ModelRequest request)
    {
        lock(_gate)
        {
            if(!_pending.TryGetValue(request.ActorId,out var w) || w.Request!=request || !_ready.ContainsKey(request.ActorId) ||
                _waiting.Count>=_settings.QueueCapacity+(_active is null?1:0))return false;
            Cancel(request);return Enqueue(request);
        }
    }
    // The host may drain an already admitted queue while economic time is stopped.
    // This publishes replies only; Freeze/Read still delimit authoritative decisions.
    public void ProgressWaiting()
    {
        lock(_gate) StartNext();
    }

    private void StartNext()
    {
        if (_disposed || _active is not null) return;
        while (_waiting.Count > 0)
        {
            var work = _waiting[0];
            if (_advisory && !work.Admitted) return;
            _waiting.RemoveAt(0);
            if (_advisory && Math.Max(_frozenTick, _pumpedTick) >= work.Request.ExpiresTick)
            {
                _ready[work.Request.ActorId] = new(null, "DecisionExpired");
                continue;
            }
            _active = work;
            work.Started = true;
            _ = Task.Run(() => ExecuteAsync(work));
            return;
        }
    }
    public void Freeze(long tick)
    {
        lock (_gate)
        {
            if (_frozenTick == tick) return;
            _frozenTick = tick; _frozen = new(_ready);
        }
    }
    public ModelReply? Read(ModelRequest request)
    {
        lock (_gate) return request.SessionEpoch == _epoch && request.SessionId == _session &&
            _pending.TryGetValue(request.ActorId, out var work) && work.Request.DecisionId == request.DecisionId
                ? _frozen.GetValueOrDefault(request.ActorId) : null;
    }
    public void Pump(long tick)
    {
        lock (_gate)
        {
            if (_disposed || _pumpedTick == tick) return;
            _pumpedTick = tick;
            int offset = (int)(tick / 30 % _actors.Length);
            var ordered = _waiting.OrderByDescending(w=>w.Request.Trigger.StartsWith("investment:",StringComparison.Ordinal))
                .ThenBy(w => _advisory ? w.Request.ExpiresTick : w.Request.RequestedTick)
                .ThenBy(w => (Array.IndexOf(_actors, w.Request.ActorId) + _actors.Length - offset) % _actors.Length).ToArray();
            int admitted = _settings.QueueCapacity + (_active is null ? 1 : 0);
            _waiting.Clear(); _waiting.AddRange(ordered.Take(admitted));
            if (_advisory) foreach (var work in _waiting) work.Admitted = true;
            foreach (var rejected in ordered.Skip(admitted)) _ready[rejected.Request.ActorId] = new(null, "QueueFull");
            StartNext();
        }
    }
    public void Cancel(ModelRequest request)
    {
        lock (_gate)
        {
            if (!_pending.TryGetValue(request.ActorId, out var work) || work.Request != request) return;
            _pending.Remove(request.ActorId); _waiting.Remove(work); _ready.Remove(request.ActorId); _frozen.Remove(request.ActorId);
            CancelWork(work);
        }
    }
    private async Task ExecuteAsync(Work work)
    {
        var watch = Stopwatch.StartNew();
        double delay = Stopwatch.GetElapsedTime(work.EnqueuedAt).TotalMilliseconds;
        long queueMilliseconds = (long)delay;
        lock (_gate) Metrics?.Sent(work.Request, delay);
        // A badly behaved adapter can block even before returning its Task. It never runs on Step.
        var operation = Task.Run(() => _adapter.CompleteAsync(work.Request, work.Cancellation.Token));
        try
        {
            ModelReply reply;
            try { reply = await operation.WaitAsync(TimeSpan.FromMilliseconds(_settings.TimeoutMilliseconds)).ConfigureAwait(false); }
            catch (TimeoutException) { _ = work.Cancellation.CancelAsync(); reply = new(null, "HttpTimeout"); }
            catch (OperationCanceledException) { reply = new(null, "Cancelled"); }
            catch (Exception) { reply = new(null, "ModelUnavailable"); }
            if (reply.Text?.Length > 4096) reply = new(null, "ResponseTooLarge");
            reply = reply with { LatencyMilliseconds = watch.ElapsedMilliseconds,
                QueueMilliseconds = _recordQueue ? queueMilliseconds : null };
            lock (_gate)
            {
                bool publish = !_disposed && work.Request.SessionEpoch == _epoch &&
                    _pending.TryGetValue(work.Request.ActorId, out var current) && ReferenceEquals(work, current);
                Metrics?.Completed(reply, !publish, watch.Elapsed.TotalMilliseconds);
                if (publish) _ready[work.Request.ActorId] = reply;
            }
            // Timeout does not authorize a second physical inference while the first ignores cancellation.
            try { await operation.ConfigureAwait(false); } catch (Exception) { }
        }
        finally
        {
            lock (_gate)
            {
                work.Finished = true;
                if (ReferenceEquals(_active, work)) _active = null;
                if (!_pending.TryGetValue(work.Request.ActorId, out var current) || !ReferenceEquals(current, work))
                    work.Cancellation.Dispose();
                work.Done.TrySetResult();
                if (_advisory) StartNext();
            }
        }
    }
    private static void CancelWork(Work work)
    {
        if (!work.Started || work.Finished) work.Cancellation.Dispose();
        else _ = work.Cancellation.CancelAsync();
    }
    public ModelDrain Stop()
    {
        lock (_gate)
        {
            if (_drain is not null) return _drain;
            _disposed = true;
            _drain = new(_waiting.Count + (_active is null ? 0 : 1), _active?.Done.Task ?? Task.CompletedTask);
            if (_active is not null && !_pending.Values.Contains(_active)) CancelWork(_active);
            foreach (var work in _pending.Values) CancelWork(work);
            _pending.Clear(); _waiting.Clear(); _ready.Clear(); _frozen.Clear();
            return _drain;
        }
    }

    public void Dispose() => Stop();
}

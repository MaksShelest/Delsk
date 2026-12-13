/// <summary>Монотонные секунды с начала одной попытки. Пауза разрывает оба окна.</summary>
internal sealed class ActiveClock(long start, long target)
{
    private readonly Queue<(double Time, long Tick)> _history = new();
    private double _last, _paused, _waiting, _advanced, _sample = -1;
    private long _tick;
    private string _phase = "running";

    internal record Rates(double Active, double Paused, double Waiting, double? Average,
        double? Last30, double? Last60, double? Eta, int? Window, double Stalled);

    internal record Sample(long Tick, double? TicksPerSecond30, double? TicksPerSecond60);
    internal Sample? BeforePause { get; private set; }

    internal Rates Observe(double now, long tick, string phase)
    {
        if (phase == "paused" && _phase != "paused")
        {
            // Закрываем рабочий интервал до очистки окон. Второй переход имеет нулевую длительность.
            var final = Observe(now, tick, _phase);
            BeforePause = final.Last30.HasValue || final.Last60.HasValue
                ? new(tick, final.Last30, final.Last60) : null;
        }
        if (_phase == "paused") _paused += now - _last;
        if (_phase == "waiting-model") _waiting += now - _last;
        if (phase == "paused" || _phase == "paused" || now - _last > 5)
        {
            _history.Clear();
            _sample = -1;
        }
        if (_tick != tick || _history.Count == 0) _advanced = now;
        _tick = tick;
        _last = now;
        _phase = phase;
        double active = now - _paused;
        if (phase != "paused" && now - _sample >= .24)
        {
            _history.Enqueue((now, tick));
            _sample = now;
        }
        while (_history.TryPeek(out var first) && first.Time < now - 63) _history.Dequeue();
        double? Rate(int seconds)
        {
            double? result = null;
            foreach (var point in _history)
                if (now - point.Time >= seconds && now - point.Time <= seconds + 3)
                    result = (tick - point.Tick) / (now - point.Time);
            return result;
        }
        double? shortRate = Rate(30), longRate = Rate(60);
        bool moving = tick < target && now - _advanced < 5 && shortRate > 0 &&
            phase is "running" or "waiting-model" or "voting";
        return new(active, _paused, _waiting, active > 0 ? (tick - start) / active : null,
            shortRate, longRate, moving ? (target - tick) / (longRate ?? shortRate) : null,
            moving ? longRate.HasValue ? 60 : 30 : null, now - _advanced);
    }
}

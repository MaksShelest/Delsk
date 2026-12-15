/// <summary>Бюджет попытки измеряется по настенным часам. Скорости — по времени моделирования.</summary>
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
    internal double SimulationSeconds { get; private set; }
    internal double CheckpointSeconds { get; private set; }
    internal double ExportSeconds { get; private set; }

    private static bool Simulating(string phase) => phase is "running" or "waiting-model" or "voting";

    internal Rates Observe(double now, long tick, string phase)
    {
        if (phase == "paused" && _phase != "paused")
        {
            // Закрываем рабочий интервал до очистки окон. Второй переход имеет нулевую длительность.
            var final = Observe(now, tick, _phase);
            BeforePause = final.Last30.HasValue || final.Last60.HasValue
                ? new(tick, final.Last30, final.Last60) : null;
        }
        // Прошедший интервал принадлежит предыдущей фазе. При записи файлов
        // счётчик бюджета продолжает идти, а координаты обоих окон не меняются.
        double elapsed = now - _last;
        if (_phase == "paused") _paused += elapsed;
        if (_phase == "waiting-model") _waiting += elapsed;
        if (_phase == "checkpointing") CheckpointSeconds += elapsed;
        if (_phase == "exporting") ExportSeconds += elapsed;
        if (Simulating(_phase)) SimulationSeconds += elapsed;
        double time = SimulationSeconds;
        if (phase == "paused" || _phase == "paused" || elapsed > 5 && (Simulating(_phase) || tick != _tick))
        {
            _history.Clear();
            _sample = -1;
        }
        if (_tick != tick || _history.Count == 0) _advanced = time;
        _tick = tick;
        _last = now;
        _phase = phase;
        if (phase != "paused" && time - _sample >= .24)
        {
            _history.Enqueue((time, tick));
            _sample = time;
        }
        while (_history.TryPeek(out var first) && first.Time < time - 63) _history.Dequeue();
        double? Rate(int seconds)
        {
            double? result = null;
            foreach (var point in _history)
                if (time - point.Time >= seconds && time - point.Time <= seconds + 3)
                    result = (tick - point.Tick) / (time - point.Time);
            return result;
        }
        double? shortRate = Rate(30), longRate = Rate(60);
        bool moving = tick < target && time - _advanced < 5 && shortRate > 0 && Simulating(phase);
        return new(now - _paused, _paused, _waiting, time > 0 ? (tick - start) / time : null,
            shortRate, longRate, moving ? (target - tick) / (longRate ?? shortRate) : null,
            moving ? longRate.HasValue ? 60 : 30 : null, time - _advanced);
    }
}

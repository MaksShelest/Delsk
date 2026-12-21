/// <summary>Бюджет попытки измеряется по настенным часам. Скорости — по времени моделирования.</summary>
internal sealed class ActiveClock(long start, long target, long checkpointInterval = 0)
{
    private readonly Queue<(double Time, long Tick)> _history = new();
    private double _last, _paused, _waiting, _advanced, _sample = -1;
    private long _tick;
    private readonly CostTrend _cost = new(start);
    private int _saves;
    internal string? Trend { get; private set; }
    internal double? SaveEstimate { get; private set; }
    internal int Samples => _cost.Count;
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
        if (_phase == "checkpointing")
        {
            CheckpointSeconds += elapsed;
            if (phase != _phase) _saves++;
        }
        if (_phase == "exporting") ExportSeconds += elapsed;
        if (Simulating(_phase)) SimulationSeconds += elapsed;
        double time = SimulationSeconds;
        if (phase == "paused" || _phase == "paused" || elapsed > 5 && (Simulating(_phase) || tick != _tick))
        {
            _history.Clear();
            _sample = -1;
        }
        if (phase=="paused" || _phase=="paused") _cost.Reset(tick,time);
        else if (Simulating(_phase)) _cost.Observe(tick,time);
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
        double? eta=null;
        Trend=null;
        SaveEstimate=null;
        if (moving)
        {
            long left=target-tick;
            double seconds=_cost.Estimate(tick,left,1/(longRate ?? shortRate)!.Value);
            Trend=_cost.Trend;
            if (checkpointInterval>0 && _saves>0)
            {
                long future=(target-1)/checkpointInterval-tick/checkpointInterval;
                SaveEstimate=CheckpointSeconds/_saves*future;
                seconds+=SaveEstimate.Value;
            }
            if (double.IsFinite(seconds) && seconds>=0) eta=seconds;
        }
        return new(now - _paused, _paused, _waiting, time > 0 ? (tick - start) / time : null,
            shortRate, longRate, eta,
            moving ? longRate.HasValue ? 60 : 30 : null, time - _advanced);
    }
}

// Устойчивый наклон стоимости тика. Сортировки выполняются только на границе блока.
// Горизонт экстраполяции ограничен, устойчивый скачок нагрузки открывает новое окно.
internal sealed class CostTrend(long start)
{
    private readonly List<(double Tick,double Cost)> _blocks=[];
    private long _tick=start;
    private double _time, _base, _slope;
    private double _originTime;
    private long _originTick=start;
    public string? Trend { get; private set; }
    public int Count => _blocks.Count;

    public void Reset(long tick,double time)
    {
        _blocks.Clear();
        _originTime=time;
        _originTick=tick;
        _tick=tick;
        _time=time;
        Trend=null;
        _base=_slope=0;
    }

    private static double Median(IEnumerable<double> points)
    {
        var a=points.Order().ToArray();
        return (a[(a.Length-1)/2]+a[a.Length/2])/2;
    }

    public void Observe(long tick,double time)
    {
        if (tick-_tick<500 || time<=_time) return;
        double cost=(time-_time)/(tick-_tick);
        if (!double.IsFinite(cost)) return;
        _blocks.Add((_tick+(tick-_tick)*.5,cost));
        _tick=tick;
        _time=time;
        if (Count>20) _blocks.RemoveAt(0);
        if (Count>=5)
        {
            double prior=Median(_blocks.SkipLast(2).TakeLast(4).Select(b=>b.Cost));
            if (_blocks.TakeLast(2).All(b=>b.Cost>prior*1.45) || _blocks.TakeLast(2).All(b=>b.Cost<prior/1.45))
            {
                _blocks.RemoveRange(0,Count-2);
                _originTick=tick;
                _originTime=time;
            }
        }
        _base=Median(_blocks.TakeLast(3).Select(b=>b.Cost));
        _slope=0;
        Trend=null;
        if (Count<5) return;
        var slopes=new List<double>();
        for (int i=0;i<Count;i++)
            for (int j=i+1;j<Count;j++)
                slopes.Add((_blocks[j].Cost-_blocks[i].Cost)/(_blocks[j].Tick-_blocks[i].Tick));
        double slope=Median(slopes);
        double current=Median(_blocks.Select(b=>b.Cost+slope*(tick-b.Tick)));
        double noise=Median(_blocks.Select(b=>Math.Abs(b.Cost+slope*(tick-b.Tick)-current)));
        Trend="stable";
        if (Math.Abs(slope)*(tick-_blocks[0].Tick)<Math.Max(.06*_base,3*noise)) return;
        Trend=slope>0?"slowing":"faster";
        _base=Math.Clamp(current,.75*_base,1.3*_base);
        _slope=slope;
    }

    public double Estimate(long tick,long left,double recent)
    {
        if (Count<2) return recent*left;
        // Средняя ордината линейной функции равна значению в середине отрезка.
        double mean=_base+_slope*(tick-_tick+left*.5);
        double blend=Trend==null ? .6 : .85;
        double predicted=blend*Math.Clamp(mean,.5*_base,2.5*_base)+
                         (1-blend)*Math.Clamp(recent,.7*_base,1.4*_base);
        // Для короткой работы с малым числом блоков стартовая дисперсия велика.
        // Смешиваем со средним режима по ожидаемой длительности всего участка.
        if (_tick>_originTick)
        {
            double weight=Math.Clamp((_time-_originTime+left*_base-90)/120,0,1);
            double average=Math.Clamp((_time-_originTime)/(_tick-_originTick),.7*_base,1.4*_base);
            predicted=weight*predicted+(1-weight)*average;
        }
        return left*predicted;
    }
}

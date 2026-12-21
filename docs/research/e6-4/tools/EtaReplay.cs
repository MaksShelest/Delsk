// Воспроизведение измерений. Использует исходный CostTrend и ActiveClock из Runner.
using System.Text.Json;
using System.Globalization;

CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
var trends=new Dictionary<string,CostTrend>();
var clocks=new Dictionary<string,ActiveClock>();
var saves=new Dictionary<string,(int Count,double Last)>();
while (Console.ReadLine() is {} line)
{
    var p=JsonSerializer.Deserialize<Point>(line)!;
    if (!clocks.TryGetValue(p.Run,out var clock))
    {
        clocks[p.Run]=clock=new(p.Start,p.Target,p.Interval);
        trends[p.Run]=new(p.Start);
        saves[p.Run]=(0,0);
    }
    var trend=trends[p.Run];
    double? chosen,rate=p.Rate;
    if (p.Synthetic)
    {
        var times=clock.Observe(p.Now,p.Tick,p.Phase);
        rate=times.Eta.HasValue?times.Last60??times.Last30:null;
        chosen=times.Eta;
        if (p.Phase=="paused" && chosen.HasValue) throw new Exception("Прогноз во время паузы");
    }
    else
    {
        if(p.Phase=="paused") trend.Reset(p.Tick,p.Simulation);
        else trend.Observe(p.Tick,p.Simulation);
        var (n,previous)=saves[p.Run];
        if (p.Save>previous) saves[p.Run]=(++n,p.Save);
        long left=p.Target-p.Tick;
        double extra=n>0&&p.Interval>0?p.Save/n*((p.Target-1)/p.Interval-p.Tick/p.Interval):0;
        chosen=rate>0 && left>0?trend.Estimate(p.Tick,left,1/rate.Value)+extra:null;
    }
    if (chosen.HasValue && (!double.IsFinite(chosen.Value)||chosen<0)) throw new Exception("Прогноз вне допустимых границ");
    Console.WriteLine(JsonSerializer.Serialize(new{rate,chosen}));
}

internal record Point(string Run,long Start,long Target,long Interval,double Now,long Tick,string Phase,
    double Simulation,double Save,double? Rate,bool Synthetic);

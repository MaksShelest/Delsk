using Godot;
using Simulation.Hosting;
using System.Diagnostics;
using System.Text.Json;

public partial class Playfield
{
    private const string ResourcePath = "user://workers.cfg";
    private int _resourceMode, _requestedWorkers = 1;
    private readonly Latencies _frames = new(), _ticks = new();
    private long _priorFrame;

    // Время между вызовами кадра включает длинные остановки, даже если движок ограничил delta.
    private sealed class Latencies
    {
        private readonly double[] _recent = new double[600];
        private long _count;
        private double? _worst;
        public void Add(double ms)
        {
            _recent[_count++ % _recent.Length] = ms;
            if (!_worst.HasValue || ms > _worst) _worst = ms;
        }
        public void Clear() { _count = 0; _worst = null; }
        public double? P95()
        {
            int n=(int)Math.Min(_count,_recent.Length);
            if (n == 0) return null;
            var sorted=_recent[..n];
            Array.Sort(sorted);
            return sorted[(int)Math.Ceiling(n*.95)-1];
        }
        public object Read() => new { samples=_count, recentP95Ms=P95(), maximumMs=_worst };
    }

    private int GameWorkers() => ExecutionBudget.Workers(_resourceMode switch
    {
        2 => 2,
        3 => _requestedWorkers,
        _ => 1
    });

    private void StartResources()
    {
        _frames.Clear();
        _ticks.Clear();
        _priorFrame = 0;
        _session.Engine.ValidationWorkers = GameWorkers();
    }

    private void LoadResourcePreferences()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(ResourcePath) == Error.Ok)
        {
            _resourceMode=Math.Clamp(cfg.GetValue("cpu","mode",0).AsInt32(),0,3);
            _requestedWorkers=Math.Clamp(cfg.GetValue("cpu","workers",1).AsInt32(),1,2);
        }
    }

    private void ResourceControls(VBoxContainer body)
    {
        body.AddChild(TabletDesign.Heading(L("Производительность и ресурсы","Performance and resources"),19));
        string device(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
        var cpu=device(OS.GetProcessorName());
        var gpu=device(RenderingServer.GetVideoAdapterName());
        var row=new HFlowContainer();
        body.AddChild(row);
        var mode=new OptionButton{Name="ResourceMode"};
        foreach (string title in new[]{L("Авто","Auto"),L("Фоновый","Background"),
            L("Максимальная скорость","Maximum speed"),L("Вручную","Manual")}) mode.AddItem(title);
        mode.Select(_resourceMode);
        row.AddChild(mode);
        var workers=new OptionButton{Name="WorkerLimit"};
        workers.AddItem(L("Один работник","One worker"));
        workers.AddItem(L("До двух работников","Up to two workers"));
        workers.Select(_requestedWorkers-1);
        row.AddChild(workers);
        var details=new Label {AutowrapMode=TextServer.AutowrapMode.WordSmart};
        body.AddChild(details);
        void Describe()
        {
            workers.Disabled=_resourceMode!=3 || ExecutionBudget.Workers(2)==1;
            string ms(double? n) => n?.ToString("0.0") ?? "—";
            details.Text=$"{cpu} · CPU {System.Environment.ProcessorCount} · {gpu}\n"+
                L($"Работников до {GameWorkers()} · кадр / тик p95, мс ",$"Worker limit {GameWorkers()} · frame / tick p95, ms ")+
                $"{ms(_frames.P95())} / {ms(_ticks.P95())}\n"+
                L("Авто и фон используют один поток расчёта. На Android всегда один. Скорость времени не меняется.",
                  "Auto and background use one simulation worker. Android always uses one. Game time is unchanged.");
        }
        void Apply(long index)
        {
            _resourceMode=mode.Selected;
            _requestedWorkers=workers.Selected+1;
            if (_session is not null) _session.Engine.ValidationWorkers=GameWorkers();
            var cfg=new ConfigFile();
            cfg.SetValue("cpu","mode",_resourceMode);
            cfg.SetValue("cpu","workers",_requestedWorkers);
            Describe();
            if (cfg.Save(ResourcePath)!=Error.Ok) details.Text+=L(" Ошибка записи настроек."," Settings could not be saved.");
        }
        mode.ItemSelected+=Apply;
        workers.ItemSelected+=Apply;
        Describe();
        row.AddChild(GameUi.Button("ResourceReport",L("Сохранить измерения","Save measurements"),()=>{
            string path=ProjectSettings.GlobalizePath("user://performance.json");
            try
            {
                string result=JsonSerializer.Serialize(new {
                    os=OS.GetName(),cpu,gpu,available=System.Environment.ProcessorCount,
                    memoryLimitBytes=GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
                    mode=_resourceMode,requested=_requestedWorkers,limit=GameWorkers(),
                    parallelChecks=_session?.Engine.ParallelChecks, tick=_session?.Engine.Tick,
                    frames=_frames.Read(),tickFrames=_ticks.Read()
                });
                System.IO.File.WriteAllText(path,result);
                GD.Print("DELSK_PERFORMANCE "+result);
                Describe();
                details.Text+="\n"+path;
            }
            catch (Exception error) { details.Text+="\n"+error.Message; }
        }));
    }
}

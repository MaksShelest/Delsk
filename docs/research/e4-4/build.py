"""Изолированная сборка из корня репозитория. E44_DIR — отдельный каталог эксперимента."""
import os, shutil, subprocess, sys
from pathlib import Path

here = Path(__file__).resolve().parent
data = Path(os.environ["E44_DIR"]).resolve()
variant = sys.argv[1]
stage = data / ("src-" + variant)
stage.mkdir(parents=True)
for f in ("Directory.Build.props", "Directory.Build.targets", "global.json"):
    shutil.copy(f, stage)
for name in ("Research.Runner", "Simulation.Core", "Simulation.Hosting", "Agents.Algorithmic", "Agents.Llm"):
    shutil.copytree("src/"+name, stage/"src"/name, ignore=shutil.ignore_patterns("bin", "obj"))
runner = stage/"src/Research.Runner"
core = stage/"src/Simulation.Core"

def change(path, old, new):
    s = path.read_text()
    assert s.count(old) == 1, (path, old)
    path.write_text(s.replace(old, new))

def insert(anchor, extra, after=False):
    change(runner/"Program.cs", anchor, anchor+extra if after else extra+anchor)

shutil.copy(here/"Window.cs", runner)
insert("var watch = Stopwatch.StartNew();", 'Window.At("start"); ')
insert("var loaded = CheckpointStore.Load", 'Window.At("loading"); ')
insert("models.Restore(session, options);", 'Window.At("loaded"); ')
insert("models.Restore(session, options);", ' Window.At("restored");', True)
insert("while(session.Engine.Tick<target.Value)", '''
            long warmEnd=session.Engine.Tick+int.Parse(Environment.GetEnvironmentVariable("E44_WARM")!);
            Window.At("run",session.Measurements);
            ''')
insert('if (hostProfile && session.Engine.Tick - profileWindowStart >= 100) FinishProfileWindow();',
       '\n                if(session.Engine.Tick==warmEnd && prior<warmEnd) Window.At("warm",session.Measurements);', True)
insert('session.AdvanceTo(target.Value);', 'Window.At("steady",session.Measurements); ')
insert('diagnostics?.CaptureRecovery(path);', 'Window.At("save"); ')
insert('lastCheckpointTick = s.Engine.Tick;', ' Window.At("saved");', True)
insert('exportWatch.Stop();', ' Window.Finish(exportWatch.Elapsed.TotalMilliseconds);', True)

if variant != "base":
    from variants import patch
    patch(variant, core, runner, change)

project="src/Research.Runner"
if variant not in ("base","diag"):
    # Меняется только Core. Остальные DLL и код хоста идентичны baseline.
    shutil.copytree(data/"base",data/variant)
    project="src/Simulation.Core"

for args in (["restore", "--locked-mode", "--disable-parallel"],
             ["build","-c","Release","--no-restore","--disable-build-servers","-o",str(data/variant)]):
    subprocess.run(["dotnet", *args, "-m:1", project], cwd=stage, check=True, timeout=180)

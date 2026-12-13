"""Одна серия. Аргументы: сборка, начальный тик, метка, [режим]."""
import hashlib, json, os, shutil, subprocess, sys, tempfile, time
from pathlib import Path

variant, tick, label, *flags = sys.argv[1:]
data = Path(os.environ["E44_DIR"]).resolve()
build = data/variant
inputs = Path(os.environ["E44_INPUT"]).resolve()
warm, length = (100, 200) if "pair" not in flags and "single600" not in flags else (100, 600)
target = int(tick)+warm+length
source = inputs/f"t{tick}.json"
count = 2 if "pair" in flags else 1

def sha(path):
    with open(path, "rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()

def read(path):
    return json.loads(path.read_text())

def one(folder):
    folder.mkdir()
    cp = folder/"end.json"
    shutil.copyfile(source, cp)
    cmd = ["dotnet", str(build/"Research.Runner.dll"), "--script", "baseline", "--mode", "headless",
           "--load", str(source), "--recovery-seed", "42", "--output", str(folder/"out"), "--ticks", str(target),
           "--compress-controller-turns", "true", "--progress", "true", "--checkpoint", str(cp),
           "--inspection-checkpoints", "true", "--economy-sample", "true", "--economy-diagnostics", "true",
           "--research-human", "ballot-only", "--research-ballot", "self", "--research-continue-after-victory", "true"]
    if "profile" in flags:
        cmd += ["--host-profile", "true"]
    if "trace" in flags:
        cmd = ["dotnet-trace", "collect", "--profile", "dotnet-sampled-thread-time,gc-verbose", "--output", str(data/(label+".nettrace")),
               "--providers", "System.Runtime:0:4:EventCounterIntervalSec=1", "--"] + cmd
    return cmd, dict(os.environ, E44_STATS=str(folder/"stats.json"), E44_WARM=str(warm), E44_PROBE=str(folder/"probe.json"))

def rss(pid):
    try:
        for line in Path(f"/proc/{pid}/status").read_text().splitlines():
            if line.startswith("VmRSS:"):
                return int(line.split()[1])*1024
    except FileNotFoundError:
        pass
    return 0

def results(folder):
    out = folder/"out"
    result = read(folder/"stats.json")
    s = read(out/"summary.json")
    assert s["tick"] == target and s["status"] == "succeeded"
    result.update(state=s["stateHash"], controllers=s["controllerStateHash"], turns=s["controllerDecisionTurns"],
                  decisions=read(out/"decisions-storage.json")["sha256"], save=sha(folder/"end.json"),
                  files={f.name:sha(f) for f in sorted(out.iterdir()) if f.is_file()})
    if (folder/"probe.json").exists():
        result.update(probe=read(folder/"probe.json"))
    return result

result = dict(variant=variant, tick=int(tick), warm=warm, length=length, flags=flags, input=sha(source),
              binaries={f.name:sha(f) for f in sorted(build.glob("*.dll"))})
with tempfile.TemporaryDirectory(dir=data) as tmp:
    dirs = [Path(tmp)/str(i) for i in range(count)]
    jobs = [one(folder) for folder in dirs]
    start = time.monotonic()
    running, durations, peak = [], {}, 0
    try:
        for cmd, env in jobs:
            running.append(subprocess.Popen(cmd, env=env))
        while len(durations) < count:
            peak = max(peak, sum(rss(p.pid) for p in running))
            for p in running:
                if p.poll() is not None:
                    durations.setdefault(p.pid, time.monotonic()-start)
                    assert p.returncode == 0, p.returncode
            if time.monotonic()-start > 300:
                raise TimeoutError
            time.sleep(.05)
    finally:
        for p in running:
            if p.poll() is None:
                p.kill()
                p.wait()
    result.update(peakRssSum=peak, durations=list(durations.values()), runs=[results(f) for f in dirs])
    (data/(label+".json")).write_text(json.dumps(result))
    print(label, result["durations"], flush=True)

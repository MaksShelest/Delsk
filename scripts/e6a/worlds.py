"""Запуск отдельных независимых миров E6.A. Точка входа из корня репозитория."""
import argparse
import concurrent.futures
import json
from pathlib import Path
import subprocess
import time

RUNNER = "src/Research.Runner/bin/Release/net10.0/Research.Runner.dll"
TRACT, VALLEY = "long-tract-v3", "compact-valley-i6c8c"
# Карта, профиль, seed, NPC (ещё один алгоритмический игрок), горизонт
CASES = {
    "M1": (TRACT, 7, 42, 5, 7000), "M2": (TRACT, 8, 42, 5, 7000),
    "M3": (VALLEY, 7, 42, 5, 6500), "M4": (VALLEY, 8, 42, 5, 6500),
    "M5": (TRACT, 8, 314159, 5, 6000), "M6": (TRACT, 8, 42, 9, 6000),
}
def run(root, name):
    place = root / name
    place.mkdir(exist_ok=False)
    area, rev, seed, count, end = CASES[name]
    game = place / "game.json"
    game.write_text(json.dumps(dict(npcCount=count,difficulty="Medium",seed=seed)))
    cmd = ["dotnet", RUNNER, "--script", "baseline", "--scenario", f"scenarios/vnext/{area}.json",
           "--economy", str(root / "profiles" / f"real-v1-{rev}.json"), "--new-game", str(game),
           "--research-human","algorithmic","--research-continue-after-victory","true","--research-ballot","self",
           "--ticks",str(end),"--compress-controller-turns","true","--output",str(place/"run"),
           "--progress","true","--host-profile","true","--economy-diagnostics","true","--economy-sample","true"]
    start = time.monotonic()
    with (place / "runner.log").open("w") as out:
        print(name, "start", flush=True)
        status = subprocess.run(cmd, stdout=out, stderr=subprocess.STDOUT).returncode
        print(name, "exit", status, round(time.monotonic()-start,1), flush=True)
    if status:
        raise RuntimeError(f"{name} runner.log")
if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("root",type=Path)
    p.add_argument("names",nargs="+",choices=CASES)
    p.add_argument("--jobs",default=2,type=int,choices=(1,2))
    args = p.parse_args()
    with concurrent.futures.ThreadPoolExecutor(args.jobs) as pool:
        list(pool.map(lambda name: run(args.root,name),args.names))

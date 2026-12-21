"""Эксперименты E6.4. Из корня репозитория после сборки Runner в Release."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

DOC = Path(__file__).resolve().parents[1]
DLL = Path("src/Research.Runner/bin/Release/net10.0/Research.Runner.dll")
CFG = Path("config/vnext")


def read(path):
    return json.loads(path.read_bytes())


def save(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


PLAN = read(DOC / "data/design.json")
LEGACY = [i["industryId"] for i in read(CFG / "opening-industries.json") if i.get("legacy")]


def command(folder, arm, seed, ticks, players=8, scenario=None):
    version, mode, selection = PLAN["arms"][arm]
    game = dict(seed=seed, npcCount=players-1, difficulty=PLAN["difficulty"], specializationMode=mode)
    if selection == "legacy" and arm != "A":
        game["availableIndustries"] = LEGACY
    save(folder / "game.json", game)
    cfg = read(Path("scenarios/baseline-controllers.json"))
    cfg["generations"] = {str(i): PLAN["generation"] for i in range(1, players+1)}
    save(folder / "controllers.json", cfg)
    return ["dotnet", DLL, "--script", "baseline", "--scenario", scenario or PLAN["map"],
            "--new-game", folder / "game.json", "--economy", folder.parent / "profiles" / ("real-v" + version.replace(".", "-") + ".json"),
            "--ticks", str(ticks), "--controllers", folder / "controllers.json",
            "--research-human", "algorithmic", "--research-continue-after-victory", "true",
            "--research-ballot", "self", "--compress-controller-turns", "true", "--indexed-history", "true",
            "--output", folder / "run", "--progress", "true", "--host-profile", "true",
            "--economy-diagnostics", "true", "--economy-sample", "true", "--inspection-checkpoints", "true",
            "--checkpoint", folder / "recovery.json", "--checkpoint-on-cancel", "true",
            "--checkpoint-interval", str(PLAN["checkpoint"])]


def run(root, key):
    smoke = key == "smoke"
    replay = key in ("legacy7", "replay8")
    seed = 42 if smoke or replay else int(key[1:])
    ticks = 1200 if smoke else PLAN["horizon"]
    assert seed in PLAN["seeds"] and ticks <= PLAN["perRunLimit"]
    charged = sum(read(p)["ticks"] for p in root.glob("*/cost.json"))
    assert charged + ticks <= PLAN["limit"]
    folder = root / key
    folder.mkdir()
    cmd = command(folder, "A" if key=="legacy7" else "D" if smoke or replay else key[0],
                  seed, ticks, 7 if key=="legacy7" else 8)
    if key=="legacy7":
        game=read(folder/"game.json")
        del game["specializationMode"]
        save(folder/"game.json",game)
    revision = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    meta = dict(revision=revision, ticks=ticks, seed=seed, dlls={
        p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(DLL.parent.glob("*.dll"))})
    save(folder / "cost.json", meta)
    start = time.monotonic()
    with (folder / "log").open("w") as log:
        process = subprocess.Popen(cmd, stdout=log, stderr=subprocess.STDOUT,
                                   env=dict(os.environ, DELSK_COMMIT=revision, DELSK_WORKERS="2", DOTNET_PROCESSOR_COUNT="2"))
        peak = 0
        while process.poll() is None:
            try:
                line = Path(f"/proc/{process.pid}/status").read_text().split("VmHWM:")[1]
                peak = max(peak, int(line.split()[0]))
            except (FileNotFoundError, IndexError):
                pass
            time.sleep(.25)
    meta.update(peakKiB=peak or None, seconds=round(time.monotonic()-start, 3), exit=process.returncode)
    save(folder / "cost.json", meta)
    print(key, meta["seconds"], peak, process.returncode, flush=True)
    if process.returncode:
        raise SystemExit((folder / "log").read_text()[-1500:])


if __name__ == "__main__":
    root = Path(sys.argv[1]).resolve()
    if os.environ.get("E64_RUNNER"):
        DLL = Path(os.environ["E64_RUNNER"]).resolve()
    profiles = root / "profiles"
    if not profiles.exists():
        subprocess.run(["dotnet", DLL, "--export-i6c8-profiles", CFG / "economy.i4-mobile-equipment.json", profiles], check=True)
        shutil.copy(CFG / "balance.b1.json", profiles)
    for key in sys.argv[2:]:
        if key == "validate":
            folder = root / "check"
            folder.mkdir(exist_ok=True)
            for arm in PLAN["arms"]:
                subprocess.run(command(folder, arm, 42, 6000) + ["--validate-only", "true"], check=True)
        else:
            run(root, key)

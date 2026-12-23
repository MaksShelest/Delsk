"""Полные опыты. Запускать в новом OUT, из корня репозитория."""

from catalog import ROOT, Model, load, dump, goods
from pathlib import Path
import argparse
import shutil
import subprocess
import sys
import hashlib

SEEDS = (42, 100, 101, 137, 211)
APP = ROOT / "tools/E677/bin/Release/net10.0/E677.dll"
MATRIX = ROOT / "docs/research/e6-7-6/tools/matrix.py"


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def profile(out, arm, m):
    # Две проекции на выразимые в 1.14 изменения. Не регистрируются в каталоге.
    target = out / arm
    target.mkdir()
    file = target / "profile.json"
    source = load(out / "series/profiles/real-v1-14.json")
    source["id"] = "vnext-lab-custom-1"
    world = source["world"]
    for x in world["items"]:
        x["basePriceMinor"] = m.price[x["id"]]
    by_id = {r["id"]: r for r in m.base}
    for r in world["recipes"]:
        if r["id"] in by_id:
            edit = by_id[r["id"]]
            r.update(
                baseFullStaffTicks=edit["baseTicks"],
                outputQuantity=edit["q"],
                inputs=[dict(itemId=k, quantity=v) for k, v in edit["inputs"].items()],
            )
    if arm == "E":
        world["population"] = m.cfg["population"] // 10
        for x in world["rules"]["industry"]["city"]["consumer"]["basket"]:
            x["unitsPerHundred"], x["interval"] = m.cfg["basket"][x["item"]]
    dump(file, source)
    shutil.copyfile(ROOT / "config/vnext/balance.b1.json", target / "balance.b1.json")
    subprocess.run(
        ["dotnet", out / "run/Research.Runner.dll", "--refresh-projection-hash", file, file], check=True
    )
    edited = load(file)["world"]
    spec = {r["id"]: r for r in m.new}
    for r in edited["recipes"]:
        x = spec[r["id"]]
        assert (r["fullStaffTicks"], r["energyPerBatchMinor"], r["outputQuantity"], goods(r["inputs"])) == (
            x["ticks"],
            x["energy"],
            x["q"],
            x["inputs"],
        )
    return file


def run_projection(out, arm, n):
    # Сохранённые game и controllers полностью определяют старт, включая ротацию.
    source = out / f"series/run-D-{n}"
    target = out / arm / str(n)
    target.mkdir()
    cmd = load(source / "cost.json")["command"]
    for flag, value in [
        ("--output", target / "run"),
        ("--checkpoint", target / "recovery.json"),
        ("--economy", target.parent / "profile.json"),
    ]:
        cmd[cmd.index(flag) + 1] = str(value)
    assert cmd[cmd.index("--ticks") + 1] == "6000"
    rec = dict(command=cmd, ticks=6000, profile=digest(target.parent / "profile.json"))
    dump(target / "cost.json", rec)
    with (target / "log").open("w") as stream:
        result = subprocess.run(cmd, stdout=stream, stderr=subprocess.STDOUT)
    rec.update(exit=result.returncode)
    dump(target / "cost.json", rec)
    print(arm, n, result.returncode, flush=True)
    if result.returncode:
        raise RuntimeError((target / "log").read_text()[-1200:])


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("out", type=Path)
    parser.add_argument("stage", choices=["A", "B", "C", "E", "profiles", "replay"])
    args = parser.parse_args()
    out, stage = args.out.resolve(), args.stage
    if not __debug__:
        raise RuntimeError("Запускать без -O")
    if stage == "A":
        out.mkdir(parents=True, exist_ok=True)
        shutil.copytree(ROOT / "src/Research.Runner/bin/Release/net10.0", out / "run")
        subprocess.run([sys.executable, MATRIX, out / "series", *[f"run-D-{n}" for n in SEEDS]], check=True)
    elif stage == "B":
        assert not (out / "out").exists()
        subprocess.run(
            ["dotnet", APP, out / "series", out / "out", "catalog", *[f"City5:{n}" for n in SEEDS]],
            check=True,
        )
    elif stage == "replay":
        assert not (out / "out/B2-42.json").exists()
        subprocess.run(["dotnet", APP, out / "series", out / "out", "B2"], check=True)
        with (out / "replay.jsonl").open("x") as stream:
            subprocess.run(
                ["dotnet", APP, out / "series", out / "out", "replay-B2"], check=True, stdout=stream
            )
    elif stage == "profiles":
        for arm in "CE":
            profile(out, arm, Model())
    else:
        for n in SEEDS:
            assert load(out / f"series/run-D-{n}/cost.json")["exit"] == 0
            run_projection(out, stage, n)


if __name__ == "__main__":
    main()

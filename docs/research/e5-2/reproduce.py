"""Повторить измерения E5.2 на GameSession. Запускать после сборки Runner в Release."""
import argparse
import csv
import hashlib
import json
import subprocess
from collections import Counter
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
RUNNER = ROOT / "src/Research.Runner/bin/Release/net10.0/Research.Runner.dll"
MAP = {"C": "scenarios/vnext/compact-valley-i6c8c.json", "D": "scenarios/vnext/long-tract-v1.json"}
GROUPS = ("smoke", "short", "factors", "compare", "development", "late", "recording")


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def rows(name):
    with (HERE / name).open(encoding="utf-8", newline="") as src:
        yield from csv.DictReader(src)


def cases(group):
    # Карта, профиль, seed, число NPC, горизонт, политика и полнота записи.
    if group == "smoke":
        yield "C", "v1.1", 42, 3, 500, "ordinary", "detail"
    if group == "recording":
        for m in MAP:
            for recording in ("brief", "detail", "full"):
                yield m, "v1.1", 42, 3, 500, "ordinary", recording
    if group == "short":
        for m in MAP:
            for seed in (43, 44, 45, 46, 137):
                for count in ((3, 6, 10) if seed == 43 else (3,)):
                    yield m, "v1.1", seed, count, 1200, "ordinary", "detail"
                    if seed == 43:
                        yield m, "v1", seed, count, 1200, "ordinary", "detail"
    if group == "factors":
        for row in rows("factors.csv"):
            key = "test-" + "".join(row[k] for k in ("cart_enabled", "start_batches", "replenish", "invest"))
            yield row["map"], key, int(row["seed"]), int(row["npc"]), int(row["ticks"]), row["policy"], "detail"
    if group in ("compare", "development", "late"):
        for row in rows("comparison.csv" if group == "compare" else "development.csv"):
            ticks = int(row["ticks"])
            if group == "development" and ticks > 20000 or group == "late" and ticks <= 20000:
                continue
            yield row["map"], row["economy"], int(row["seed"]), int(row["npc"]), ticks, row["policy"], "detail"


def run(*args):
    subprocess.run(["dotnet", str(RUNNER), *map(str, args)], cwd=ROOT, check=True)


def profile(folder, key):
    if key in ("v1", "v1.1"):
        return folder / ("real-v1.json" if key == "v1" else "real-v1-1.json")
    target = folder / (key + ".json")
    if not target.exists():
        p = read(profile(folder, "v1.1"))
        p["id"] = "vnext-lab-custom-1"
        cart, stock, replenish, invest = map(int, key.removeprefix("test-"))
        p["world"]["rules"]["enterpriseSupply"].update(
            cartEnabled=bool(cart), startBatches=stock, replenish=bool(replenish), invest=bool(invest))
        draft = folder / (key + ".input.json")
        draft.write_text(json.dumps(p, ensure_ascii=False), encoding="utf-8")
        run("--refresh-projection-hash", draft, target)
    return target


def aggregate(result):
    expected = result["initialMoneyMinor"] + result["externalMoneyInMinor"] - result["externalMoneyOutMinor"]
    if expected != sum(a["balanceMinor"] for a in result["accounts"]):
        raise ValueError("Нарушен баланс денег мира")
    total = Counter()
    for actor, data in result["actors"].items():
        m = Counter(data["metrics"])
        if m["initial"] + m["in"] - m["out"] != m["cash"]:
            raise ValueError(f"Не сходится счёт участника {actor}")
        total.update(m)
    lines = sum(v for k, v in total.items() if k.startswith("line."))
    starved = total["line.NoInputs"] + total["starvedWithoutStaff"]
    def fraction(q):
        return round(100 * q / lines, 4) if lines else None
    return dict(batches=sum(e["completedBatches"] for e in result["enterprises"]),
                levels="/".join(str(e["level"]) for e in sorted(result["enterprises"], key=lambda e: e["ownerId"]["value"])),
                output=total["output"], paid_units=total["productUnits"], product=total["product"]/100,
                raw=total["raw"]/100, cash=total["cash"]/100, materials=total["ingredients"]/100,
                contribution=(total["product"] - total["ingredients"] - total["lineCost"])/100,
                work_pct=fraction(total["line.Working"]), starved_pct=fraction(starved), staff_ticks=total["staff"],
                loaded_trips=total["loadedTrips"], loaded_ticks=total["loadedTravel"],
                gap_mean_ticks=round(total["gapTicks"]/total["gaps"], 2) if total["gaps"] else None,
                carts=total["n.HandcartPurchased"], cycles=total["n.EquipmentCycleCompleted"],
                population=result["population"], employed=result["population"]-result["unemployed"],
                elapsed_s=result["ms"]/1000, peak_mib=result["peakMiB"],
                profile_sha=result["profileSha"], config_hash=result["configHash"],
                commands=result["commands"], state=result["hash"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("out", type=Path, help="Новый каталог. Предыдущие измерения не затираются.")
    parser.add_argument("groups", nargs="+", choices=GROUPS)
    parser.add_argument("--plan", action="store_true", help="Только показать план и число тиков")
    args = parser.parse_args()
    plan = list(dict.fromkeys(c for group in args.groups for c in cases(group)))
    print(len(plan), "миров,", sum(c[4] for c in plan), "тиков", flush=True)
    if args.plan:
        for case in plan:
            print(*case)
        return
    folder = args.out.resolve()
    folder.mkdir(parents=True, exist_ok=False)
    meta = dict(plan=plan, runner=digest(RUNNER), maps={m: digest(ROOT / path) for m, path in MAP.items()})
    (folder / "plan.json").write_text(json.dumps(meta, indent=2), encoding="utf-8")
    inputs = folder / "inputs"
    run("--export-i6c8-profiles", "config/vnext/economy.i4-mobile-equipment.json", inputs)
    if read(profile(inputs, "v1.1")) != read(HERE / "real-v1-1.json"):
        raise ValueError("Профиль Runner отличается от версии отчёта")
    signatures = {}
    with (folder / "summary.csv").open("x", encoding="utf-8", newline="") as f:
        writer = None
        for case in plan:
            m, key, seed, count, ticks, mode, recording = case
            path = folder / ("-".join(map(str, case)) + ".json")
            print(path.name, flush=True)
            economy = profile(inputs, key)
            run("--study-e52", MAP[m], economy, seed, count, ticks, mode, recording, path)
            result = read(path)
            row = dict(map=m, economy=key, seed=seed, npc=count, ticks=ticks, policy=mode, recording=recording,
                       **aggregate(result))
            if row["profile_sha"] != digest(economy):
                raise ValueError("Не совпадает хеш входного профиля")
            sig = (row["config_hash"], row["commands"], row["state"])
            if signatures.setdefault(case[:-1], sig) != sig:
                raise ValueError("Режим записи повлиял на ленту или мир")
            if writer is None:
                writer = csv.DictWriter(f, fieldnames=list(row))
                writer.writeheader()
            writer.writerow(row)
            f.flush()


if __name__ == "__main__":
    main()

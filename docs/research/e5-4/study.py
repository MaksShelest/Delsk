"""Матрица E5.4. Из корня репозитория. Все варианты через реальный экспорт и Runner."""
import argparse
import concurrent.futures
import json
from pathlib import Path
import subprocess
import time

MAPS = {"D": "long-tract-v2", "B": "compact-valley-i6c8c"}
STARTERS = {"saw_planks", "mill_flour", "crush_stone", "make_cheese"}
TRANSPORT = {"car0": (600, 60), "carA": (600, 100), "carB": (450, 100),
             "carC": (450, 120), "carD": (350, 100)}


def change(p, factors):
    p["id"] = "vnext-lab-custom-1"
    w = p["world"]
    rules = w["rules"]
    for key in factors.split("+"):
        if key.startswith("time"):
            for r in w["recipes"]:
                if r["id"] in STARTERS:
                    r["fullStaffTicks"] = (r["fullStaffTicks"] * int(key[4:]) + 99) // 100
        elif key in TRANSPORT:
            price, size = TRANSPORT[key]
            next(m for m in rules["fleet"]["models"] if m["id"] == "sputnik20").update(
                priceMinor=100 * price, capacityVolume=size)
        elif key == "farms":
            for resource in w["resources"]:
                changes = {"grain": (4, 8), "beet": (4, 8), "milk": (2, 6), "wood": (4, 30)}
                if resource["itemId"] in changes:
                    n, period = changes[resource["itemId"]]
                    resource["private"].update(regenerationQuantity=n, regenerationTicks=period)
                elif resource["itemId"] == "stone":
                    resource["private"]["capacity"] = 1800
        elif key == "quarry":
            for item in w["items"]:
                if item["id"] in ("stone", "gravel"):
                    item["unitVolume"] = 2
        elif key == "compact":
            for item in w["items"]:
                if item["id"] in ("grain", "flour", "wood", "plank", "stone", "gravel"):
                    item["unitVolume"] = 2
        elif key == "oldplanning":
            rules["enterpriseSupply"]["industrialPlanning"] = False
        elif key == "oldinvest":
            rules["enterpriseSupply"]["useLegacyInvestment"] = True
        elif key == "nobuffer":
            rules["enterpriseSupply"]["replenish"] = False
        elif key == "noassets":
            rules["enterpriseSupply"]["invest"] = False
        elif key == "noauto":
            rules["enterpriseSupply"]["mechanization"] = False
        elif key == "oldgrowth":
            w["labor"].pop("industrial")
        elif key == "calendar":
            w["labor"]["industrial"]["useCalendarGrowth"] = True
        elif key == "short":
            w["labor"]["industrial"].update(retentionTicks=0, attritionTicks=10)
        elif key == "long":
            w["labor"]["industrial"].update(retentionTicks=120, attritionTicks=300)
        elif key == "scarce":
            w["population"] = 6
        elif key.startswith("wage"):
            wage = int(key[4:])
            p["npc"]["baseWageMinor"] = wage
            for b in w["buildingTypes"]:
                if b["kind"] == "Production":
                    for level in b["levels"]:
                        level["wageMinor"] = wage
        elif key == "oldstaff":
            for r in w["recipes"]:
                if r["id"] in STARTERS:
                    r.update(requiredStaff=3 if r["id"] == "saw_planks" else 2, minimumStaff=1)
        elif key == "manual":
            w["harvestTicksPerUnit"] = 1
        elif key == "bulk":
            for item in w["items"]:
                if item["id"] in ("stone", "gravel"):
                    item["unitVolume"] = 3
        elif key in ("small", "perunit"):
            for r in w["recipes"]:
                if r["id"] in STARTERS:
                    r["outputQuantity"] = (r["outputQuantity"] + 1) // 2
                    r["inputs"][0]["quantity"] //= 2
                    r["fullStaffTicks"] = (r["fullStaffTicks"] + 1) // 2
                    if key == "perunit":
                        continue
                    for branch in rules["development"]["industries"]:
                        for product in branch["products"]:
                            if product["recipeId"].split("_v")[0] == r["id"]:
                                product["xpPerUnit"] = round(100 / r["outputQuantity"])
        elif key == "demand":
            w["capitalDemand"]["allocation"]["productionBudgetPercent"] = 75
        elif key == "trade":
            w["delivery"]["offerTtlTicks"] = 480
            w["market"]["auctionRoundTicks"] = 15
        else:
            raise ValueError(key)


def run(opt, design):
    key, profile, factors, seed, count, ticks, mode, region = design
    root = opt.out
    name = root / (key + ".json")
    args = ["dotnet", opt.dll]
    source = opt.profiles / (profile + ".json")
    if factors:
        doc = json.loads(source.read_text())
        change(doc, factors)
        edited = root / (key + ".edit")
        source = root / (key + ".profile")
        edited.write_text(json.dumps(doc, ensure_ascii=False))
        subprocess.run(args + ["--refresh-projection-hash", edited, source], check=True)
    cmd = args + ["--study-e53", f"scenarios/vnext/{MAPS[region]}.json", source, seed, count,
                  ticks, mode, "detail", name]
    if opt.trace:
        cmd.append(opt.trace)
    with name.with_suffix(".log").open("x") as log:
        print(" ".join(map(str, cmd)), file=log, flush=True)
        started = time.monotonic()
        result = subprocess.run(list(map(str, cmd)), stdout=log, stderr=subprocess.STDOUT, check=False)
        print(f"exit={result.returncode} total={time.monotonic()-started:.3f}", file=log)
    if result.returncode:
        print(key, "error, inspect log", flush=True)
        return False
    data = json.loads(name.read_text())
    m = [a["metrics"] for a in data["actors"].values()]
    busy = sum(a.get("line.Working", 0) for a in m)
    lines = sum(v for a in m for k, v in a.items() if k.startswith("line."))
    print(key, data["ms"], "ms", "load", round(100 * busy / max(1, lines), 1),
          [(a.get("n.ProductionCompleted"), a.get("product"), a.get("n.VehiclePurchased", 0),
            a.get("last.ProductionCompleted")) for a in m], flush=True)
    return True


def plan():
    for k in ["", "time150", "time200", "time300", "manual", "small", "bulk", "manual+bulk",
              "time150+manual", "demand", "trade", "carD"]:
        yield ("base-" + (k or "control"), "real-v1-1", k, 42, 3, 3000, "ordinary", "D")


    for k in ["farms", "farms+quarry", "farms+compact", "long+farms+compact", "long+farms", "short",
              "oldgrowth", "scarce", "wage4", "wage6", "oldstaff", "oldstaff+wage15", "oldstaff+time150",
              "wage4+long", "oldinvest", "oldplanning", "nobuffer", "noassets", "noauto"]:
        yield ("screen-" + k, "real-v1-2", k, 42, 3, 6000 if "farms" in k else 3000, "ordinary", "D")


    for k in ["", "manual", "car0", "carA", "carB", "carC", "calendar", "noassets", "nobuffer",
              "time150", "oldstaff+scarce", "demand", "trade", "manual+car0", "small"]:
        yield ("test-" + (k or "carD"), "real-v1-2", k, 42, 3, 6000, "ordinary", "D")

    for profile, ticks in [("real-v1-1", 3000), ("real-v1-2", 6000)]:
        yield (f"size-{ticks}", profile, "perunit", 42, 3, ticks, "ordinary", "D")

    for seed, count, ticks in [(42, 10, 10000), (43, 3, 20000), (42, 3, 30000), (42, 3, 10000),
                               (42, 6, 10000), (44, 3, 10000),
                               (45, 3, 10000), (46, 3, 10000), (137, 3, 10000)]:
        yield (f"D{seed}-{count}-{ticks}", "real-v1-2", "", seed, count, ticks, "ordinary", "D")
    for seed in [5911, 7907, 10009]:
        yield (f"H{seed}-3-10000", "real-v1-2", "", seed, 3, 10000, "ordinary", "D")
    for seed in [1889, 2333, 4109]:
        yield (f"Z{seed}-3-10000", "real-v1-2", "", seed, 3, 10000, "ordinary", "D")
    yield ("X10009-3-15000", "real-v1-2", "", 10009, 3, 15000, "ordinary", "D")
    yield ("B42-3-10000", "real-v1-2", "", 42, 3, 10000, "ordinary", "B")
    yield ("S42-3-10000", "real-v1-2", "", 42, 3, 10000, "strategic", "D")
    for number, roster in enumerate(["materials,food,woodworking", "food,woodworking,dairy",
                                     "woodworking,dairy,materials"], 1):
        yield (f"R{number}-3-10000", "real-v1-2", "", 42, 3, 10000, "ordinary@" + roster, "D")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--dll", type=Path, default=Path("src/Research.Runner/bin/Release/net10.0/Research.Runner.dll"))
    p.add_argument("--profiles", type=Path, required=True)
    p.add_argument("--out", type=Path, required=True)
    p.add_argument("--jobs", type=int, default=2)
    p.add_argument("--trace", type=int)
    p.add_argument("prefix", nargs="*")
    opt = p.parse_args()
    opt.out.mkdir(exist_ok=True, parents=True)
    rows = [r for r in plan() if not opt.prefix or r[0].startswith(tuple(opt.prefix))]
    if not rows:
        raise SystemExit("Нет таких серий")
    with concurrent.futures.ThreadPoolExecutor(opt.jobs) as pool:
        results = list(pool.map(lambda row: run(opt, row), rows))
    raise SystemExit(0 if all(results) else 1)

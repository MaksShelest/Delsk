"""Сводки E5.4. Сохраняет метод сопоставления E5.3, дополняет фактической работой."""
import argparse
import csv
import gzip
import json
import statistics
import sys
from collections import Counter
from pathlib import Path
from study import plan

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "e5-3"))
import analyze as previous

SOURCE = HERE / "observations.jsonl.gz"
PHASES = [0, 1000, 3000, 6000, 10000, 20000, 30000]
ACTIVITY = ("lineTicks advancedTicks workPoints fullStaffTicks productionStaffTicks staffTicks workingTicks "
            "productionWorkingTicks retainedTicks payrollMinor productionPayrollMinor energyMinor outputUnits "
            "batches starvedTicks ownerTravelTicks ownerLoadedTicks ownerDrivingTicks ownerHarvestTicks ownerSaleTicks "
            "ownerHandlingTicks equipmentTicks equipmentWorkTicks machineUnits manualUnits trips logisticsMinor "
            "serviceFundingMinor serviceRefundMinor externalSalesMinor internalSalesMinor importsMinor investmentMinor "
            "incomeMinor spendingMinor").split()


def save(name, rows):
    if not rows:
        return
    with (HERE / (name + ".csv")).open("w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=dict.fromkeys(k for row in rows for k in row), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)


def collect(directory, strict):
    packed = []
    expected = [r[0] for r in plan()]
    prior = ["p6-" + key for key in expected if key[0].isupper() and not key.startswith(("H", "Z", "X"))]
    prior += [f"p6-H{seed}-3-10000" for seed in (1889, 2333, 4109)]
    for key in ["control-1.1", *expected, "p3-42", "p3-43", "p4-42", "p4-43", "p5-42", "p5-43", *prior]:
        path = directory / (key + ".json")
        if not path.is_file():
            if strict:
                raise FileNotFoundError(path)
            continue
        doc = json.loads(path.read_text(encoding="utf-8"))
        d = previous.extract(key, doc)
        # В E5.3 работала одна линия. Enterprise.CompletedBatches — только головной цех.
        for plant, raw in zip(d["enterprises"], doc["enterprises"], strict=True):
            if raw.get("workshops"):
                plant["lines"] = {line["id"]: line["completedBatches"] for line in raw["workshops"]}
                assert plant["lines"][plant["id"]["value"]] == plant["completedBatches"]
                plant["completedBatches"] = sum(plant["lines"].values())
        # Для ранних запусков сводка прогресса также считала только головные линии.
        # Накопительные значения каждого участника уже опираются на события всех линий.
        for point in d["windows"]:
            point["batches"] = sum(x["batches"] for x in point["health"]["actors"])
        purchases = Counter()
        for deal in doc["marketAllocations"] + doc["deliveryContracts"]:
            if deal["buyer"] is not None:
                purchases[str(deal["buyer"]["value"])] += deal["paidMinor"]
        local = []
        for c in doc["deliveryContracts"]:
            if c["buyer"] is None:
                continue
            local.append(dict(run=key, buyer=c["buyer"]["value"], supplier=c["supplier"]["value"],
                **{k: c.get(k) for k in ("id", "itemId", "quantity", "unitPriceMinor", "createdTick", "deadlineTick",
                                         "closedTick", "status", "deliveredQuantity", "paidMinor", "fineMinor")}))
        accounts = Counter()
        for item in doc["accounts"]:
            accounts[item["kind"]] += item["balanceMinor"]
        assert sum(accounts.values()) == d["money"]
        d.update(industrial=doc.get("industrial"), electionResults=doc.get("electionResults"),
                 purchases=purchases, balances=accounts, local=local)
        packed.append(json.dumps(d, ensure_ascii=False, separators=(",", ":")))
    SOURCE.write_bytes(gzip.compress(("\n".join(packed)+"\n").encode(), mtime=0))


def pct(n, d):
    return round(100*n/d, 2) if d else None


def activity(data, blocks, owner=None):
    rows = [r for w in blocks for k, r in w["actors"].items() if owner is None or k == owner]
    if not rows:
        return {}
    a = {k: sum(row[k] for row in rows) for k in ACTIVITY}
    duration = blocks[-1]["endTick"]-blocks[0]["startTick"]
    a.update(progressPct=pct(a["advancedTicks"], a["lineTicks"]),
             technicalPct=pct(a["workPoints"], 100*a["lineTicks"]),
             starvationPct=pct(a["starvedTicks"], a["lineTicks"]),
             machinePct=pct(a["equipmentWorkTicks"], a["equipmentTicks"]),
             travelPct=pct(a["ownerTravelTicks"], duration*(data["count"] if owner is None else 1)),
             workingMean=round(a["workingTicks"]/duration, 3),
             retainedMean=round(a["retainedTicks"]/duration, 3))
    if owner is None:
        for k in ("populationTicks", "unemployedTicks", "openVacancyTicks", "fundedVacancyTicks"):
            a[k] = sum(w[k] for w in blocks)
        a.update(employmentPct=pct(a["workingTicks"], a["populationTicks"]),
                 rosterPct=pct(a["staffTicks"], a["populationTicks"]),
                 unemployedPct=pct(a["unemployedTicks"], a["populationTicks"]))
        # Штат на момент работы, безработица после пересмотра найма.
        net = a["populationTicks"] - a["unemployedTicks"] - a["staffTicks"]
        a["netRecruitment"] = net
        if all("netRecruitment" in block for block in blocks):
            assert net == sum(b["netRecruitment"] for b in blocks)
        else:
            assert abs(net) <= data["population"]
    lines = [l for row in rows for l in row.get("lines", {}).values()]
    if lines:
        for k in ["enabledTicks", "openOrderTicks", "openOrderAdvancedTicks", "contractTicks", "contractAdvancedTicks"]:
            a[k] = sum(l[k] for l in lines)
        a.update(enabledPct=pct(a["advancedTicks"], a["enabledTicks"]),
                 openOrderPct=pct(a["openOrderAdvancedTicks"], a["openOrderTicks"]),
                 contractPct=pct(a["contractAdvancedTicks"], a["contractTicks"]))
    for key in ("idleCauses", "missingItems"):
        counts = Counter()
        for row in rows:
            counts.update(row.get(key, {}))
        a.update({key+"."+k: v for k, v in sorted(counts.items())})
    return a


def analyze(d, people, worlds, periods, details):
    key = d["run"]
    rows = [previous.unit(d, int(k), a, cap) for (k, a), cap in zip(d["actors"].items(), d["capital"], strict=True)]
    world = previous.world(d, rows)
    windows = (d["industrial"] or {}).get("windows", [])
    for a in rows:
        owner = str(a["npc"])
        m = d["actors"][owner]["metrics"]
        a["aid"] = sum(v for k, v in m.items() if k.startswith("in.Provincial") and "Output" not in k)
        a["utilization"] = pct(a["working"], a["lineTicks"])
        a["paidPct"] = pct(a["sold"], a["output"])
        a["marketBuys"] = d["purchases"].get(owner, 0)
        a["outfits"] = m.get("n.WorkshopOutfitCompleted", 0)
        a["road"] = m.get("out.RoadPrincipal", 0)
        a["hiring"] = m.get("out.Hiring", 0)
        a["bids"] = m.get("n.MarketBuyRequested", 0) + m.get("n.BuyOfferPublished", 0)
        a["lots"] = m.get("n.MarketOfferPublished", 0)
        a["deliveries"] = m.get("n.DeliveryContractCreated", 0)
        a["investment"] = sum(m.get("out."+x, 0) for x in ("BuildingUpgrade", "WorkshopOutfit", "VehiclePurchase",
                                                           "HandcartPurchase", "ResourcePurchase"))
        s = activity(d, windows, owner)
        if s:
            assert s["batches"] == a["batches"] and s["outputUnits"] == a["output"], (key, owner)
            a.update(s)
        a["lastGap"] = d["ticks"]-a["lastBatch"]
    world.update(activity(d, windows))
    world.update({"balance."+k: v for k, v in d["balances"].items()})
    assert d["money"] == d["initialMoneyMinor"] + d["externalMoneyInMinor"] - d["externalMoneyOutMinor"]
    if key[0].isupper() or key.startswith("p6-"):
        assert world["payrollMinor"] == d["balances"]["WagesSink"], key
        assert world["internalSalesMinor"] == sum(d["purchases"].values()), key
    world.update(money=d["money"], initial=d["initialMoneyMinor"], inflow=d["externalMoneyInMinor"],
                 unemployed=d.get("unemployed"), outflow=d["externalMoneyOutMinor"], configHash=d["configHash"], profileSha=d["profileSha"])
    for k in ("operatingProxy", "available", "income", "spending", "change", "aid", "xp", "outfits", "investment",
              "deliveries", "road", "hiring", "marketBuys", "bids", "lots", "working", "lineTicks", "noInputs", "noStaff"):
        world[k] = sum(a[k] for a in rows)
    for i, j in zip(PHASES, PHASES[1:]):
        blocks = [w for w in windows if i <= w["startTick"] < j]
        if not blocks:
            continue
        start = {"run": key, "start": i, "end": blocks[-1]["endTick"]}
        periods.append({**start, **activity(d, blocks)})
        for a in rows:
            owner = str(a["npc"])
            details.append({**start, "npc": owner, "field": a["field"], **activity(d, blocks, owner)})
    people.extend(rows)
    worlds.append(world)


def specialists(people):
    for group, prefixes in [("ordinary", ("D", "H")), ("position", ("D42-3-10000", "R"))]:
        sample = [p for p in people if p["run"].startswith(prefixes) and p["run"].endswith("-3-10000")]
        for field in sorted(set(p["field"] for p in sample)):
            rows = [p for p in sample if p["field"] == field]
            for k in ("output sold sales paidPct batches utilization progressPct technicalPct aid income spending change "
                      "operatingProxy capital cash available xp II III IV V cars car machines machine trips machinePct "
                      "travelPct ownerLoadedTicks manualUnits machineUnits starvationPct noStaff lastGap internalSalesMinor "
                      "externalSalesMinor payrollMinor logisticsMinor importsMinor").split():
                values = [p[k] for p in rows if p.get(k) is not None]
                stats = [statistics.mean, statistics.median, min, max]
                yield dict(group=group, industry=field, worlds=len(set(x["run"] for x in rows)), n=len(rows),
                           key=k, observed=len(values), **{f.__name__: round(f(values), 2) if values else None for f in stats})


def development(d, workshops, levels):
    if not d.get("industrial") or not d["run"].startswith(("control", "D", "H", "R", "S", "B", "Z", "X", "p6-")):
        return
    for entry in d["industrial"]["upgrades"]:
        first = entry.get("firstFundedTick")
        levels.append(dict(run=d["run"], **entry, waitTicks=first-entry["startTick"] if first is not None else None))
    industry = d["industrial"]["windows"]
    for plant in d["enterprises"]:
        owner = str(plant["ownerId"]["value"])
        for line, batches in plant["lines"].items():
            samples = [(w, w["actors"][owner]["lines"][line]) for w in industry if line in w["actors"][owner]["lines"]]
            if not samples:
                continue
            total = Counter()
            for _, row in samples:
                total.update(row)
            workshops.append(dict(run=d["run"], actor=owner, enterprise=plant["id"]["value"],
                level=plant["level"], line=line, primary=int(line) == plant["id"]["value"], recipe=plant["recipeId"],
                firstWindowEnd=samples[0][0]["endTick"], batches=batches,
                sharePct=pct(batches, plant["completedBatches"]), **total,
                progressPct=pct(total["advancedTicks"], total["lineTicks"]),
                technicalPct=pct(total["workPoints"], 100*total["lineTicks"])))
        assert sum(r["batches"] for r in workshops if r["run"] == d["run"] and
                   r["enterprise"] == plant["id"]["value"]) == plant["completedBatches"]


def tables(strict):
    workshops, levels, deliveries = [], [], []
    prefix = {}
    people, worlds, periods, details = [], [], [], []
    for line in gzip.decompress(SOURCE.read_bytes()).splitlines():
        d = json.loads(line)
        analyze(d, people, worlds, periods, details)
        development(d, workshops, levels)
        deliveries.extend(d["local"])
        if d["run"] in ("D42-3-10000", "D42-3-30000", "H10009-3-10000", "X10009-3-15000"):
            prefix[d["run"]] = d["industrial"]["windows"][:10]
    lookup = {r["run"]: r for r in worlds}
    if strict:
        assert len(lookup) == len(worlds)
        assert prefix["D42-3-10000"] == prefix["D42-3-30000"]
        assert prefix["H10009-3-10000"] == prefix["X10009-3-15000"]
        assert sum(name.startswith("p6-") for name in lookup) == 17
        for key, _, _, seed, count, ticks, *_ in plan():
            r = lookup[key]
            assert (r["seed"], r["npcs"], r["ticks"]) == (seed, count, ticks)
            if key[0].isupper():
                assert r["profileSha"] == lookup["D42-3-10000"]["profileSha"]
        assert lookup["control-1.1"]["hash"] == "43fe99d7a6c9721881c08815264cecb3f7d95fc3ee39938ba0ea53ad1d8c4fce"
    for name, result in [("worlds", worlds), ("participants", people), ("periods", periods),
                         ("activity", details), ("local", deliveries), ("lines", workshops), ("development", levels),
                         ("industries", list(specialists(people)))]:
        save(name, result)
    print(len(worlds), "запусков,", sum(x["ticks"] for x in worlds), "тиков")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pack", type=Path, help="Каталог с именными результатами Runner")
    parser.add_argument("--strict", action="store_true")
    args = parser.parse_args()
    if args.pack:
        collect(args.pack, args.strict)
    tables(args.strict)

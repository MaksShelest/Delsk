"""Дерево решений одной сыроварни. Рабочий каталог и полное сохранение держим вне Git."""
import argparse
import base64
import csv
import gzip
import json
from collections import Counter
from hashlib import sha256
from pathlib import Path
from statistics import median_low
from tempfile import TemporaryDirectory
import subprocess

HERE = Path(__file__).resolve().parent
OLD = HERE.parent / "e5-4"
MAP = "scenarios/vnext/long-tract-v2.json"
STAGES = ("fetch", "harvest", "loaded", "unload", "otherTransfer", "otherMove", "waiting")


def run(folder, dll, branches):
    def invoke(*args):
        subprocess.run(["dotnet", dll, *args], check=True)

    profile = json.loads((OLD / "real-v1-2.json").read_text(encoding="utf-8"))
    profile["id"] = "vnext-lab-custom-1"
    profile["world"]["rules"]["enterpriseSupply"]["continuous"] = {
        "targetBatches": 0, "reviewTicks": 20, "safetyBatches": 1,
        "dispatchLoadPercent": 60, "localOrders": True}
    raw = folder / "control-dynamic.raw"
    final = folder / "control-dynamic.profile"
    save = folder / "control-dynamic.save"
    raw.write_text(json.dumps(profile), encoding="utf-8")
    invoke("--refresh-projection-hash", raw, final)
    invoke("--investment-e54", "supply", final, MAP, save, "42")
    invoke("--investment-e54", "run", save, folder / "dynamic.jsonl", branches, "10000")
    before = folder / "control-before.save"
    invoke("--investment-e54", "prepare", OLD / "real-v1-2.json", before, "42")
    invoke("--investment-e54", "run", before, folder / "before.jsonl", "E", "10000")


def rows(path, data):
    with path.open("w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=list(data[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(data)


def initial(save):
    package = json.loads(save.read_text(encoding="utf-8"))
    session = json.loads(gzip.decompress(base64.b64decode(package["payloadJson"])))
    w = json.loads(session["worldJson"])
    assert w["tick"] == 4000 and not any(w[field] for field in
        ["buyOffers", "marketOffers", "equipment", "logistics", "deliveryContracts"])
    assert len(w["enterprises"]) == 3 and not w["services"]["orders"]
    assert not w["fleet"]["vehicles"] and all(b["kind"] == "Production" for b in w["buildings"])
    assert sum(a["balance"] for a in w["accounts"]) == w["initialMoney"] + w["externalIn"] - w["externalOut"]
    assert sum(e["group"]["headcount"] for e in w["enterprises"]) + w["unemployed"] == w["population"]
    assert w["population"] == w["config"]["population"] and not any(
        ev["type"] in ("PopulationGrew", "WageEffective") for ev in w["events"])
    return w


def timeline(w, e):
    """Фазы для владельца с одной линией, одной компонентой и ручным подвозом."""
    owner = e["definition"]["ownerId"]
    raw = {2: "milk", 3: "stone", 4: "grain"}[owner]
    assert raw not in {r["itemId"] for r in w["config"]["economy"]["productionContent"]["imports"]}
    player = next(a for a in w["actors"] if a["id"] == owner)
    wallet = player["account"]
    cash = next(p["cashMinor"] for p in w["config"]["participants"] if p["id"] == owner)
    events = [ev for ev in w["events"] if (ev["actorId"] or {}).get("value") == owner]
    ticks = w["tick"]
    delta = Counter()
    for entry in w["ledger"]:
        delta[entry["tick"]] += entry["amountMinor"] * (
            int(entry["creditAccount"]["value"] == wallet) - int(entry["debitAccount"]["value"] == wallet))
    cmds = {c["commandId"]: c for c in w["commands"]}
    acted = {}
    finished = {ev["entityId"]: ev["tick"] for ev in events
                if ev["type"] in ("TransferCompleted", "MovementArrived", "HarvestCompleted")}
    sources = {tuple(n["position"].values()) for n in w["config"]["resourceNodes"] if n["itemId"] == raw}
    start = next(ev["tick"] for ev in events if ev["type"] == "ProductionSettingChanged")
    size = next(ev["quantity"] for ev in events if ev["type"] == "ProductionBatchStarted")
    premove = []
    stock, carried = Counter(), Counter()
    production = set()
    ends = {ev["entityId"]: ev["tick"] for ev in events if ev["type"] == "ProductionCompleted"}
    for ev in events:
        kind, t, item, count = ev["type"], ev["tick"], ev["itemId"], ev["quantity"]
        if kind == "ProductionBatchStarted":
            assert item == raw and count == size
            stock[t] -= count
            production.update(range(t, ends.get(ev["entityId"], ticks) + 1))
        if item == raw and ev["entityId"] == e["input"] and kind in ("ProvincialSupplyDelivered", "StockTransferred"):
            stock[t] += count
            if kind == "StockTransferred":
                carried[t] -= count
        if kind == "HarvestCompleted" and item == raw:
            carried[t] += count
        if t < start or kind not in ("TransferStarted", "HarvestStarted", "MovementStarted"):
            continue
        command = cmds[ev["commandId"]]
        target = command["action"]["target"]
        key = ("harvest" if kind == "HarvestStarted" else "unload" if kind == "TransferStarted" and item == raw
               else "otherTransfer" if kind == "TransferStarted" else "fetch" if tuple(target.values()) in sources
               else "otherMove")
        if key == "fetch":
            premove.append((t, command["issuedAtTick"], target))
        for tick in range(t + 1, finished.get(ev["entityId"], ticks) + 1):
            assert tick not in acted
            acted[tick] = key
    result = []
    on_hand = in_bag = 0
    open_gap = None
    short_since = None
    for tick in range(0, ticks + 1):
        in_bag += carried[tick]
        on_hand += stock[tick]
        cash += delta[tick]
        assert min(on_hand, in_bag, cash) >= 0
        if on_hand >= size or tick < start:
            short_since = None
        elif short_since is None:
            short_since = tick
        key = acted.get(tick, "waiting")
        if key == "otherMove" and in_bag > 0:
            key = "loaded"
        if tick < start or tick in production:
            open_gap = None
            continue
        reason = "inputs" if on_hand < size else "other"
        if open_gap is None or reason != open_gap["constraint"]:
            route = next((r for r in premove if r[0] >= tick or
                          not any(ev["type"] == "TransferCompleted" and ev["itemId"] == raw and
                                  r[0] < ev["tick"] < tick for ev in events)), None)
            open_gap = dict(owner=owner, item=raw, start=tick, end=tick, ticks=0, constraint=reason, kit=size,
                            shortSince=short_since or "", openingStock=on_hand, openingBag=in_bag, balanceMinor=cash,
                            ownerAtStart=key,
                            nextRouteIssued=route[1] if route else "", nextRouteStarted=route[0] if route else "",
                            sourceX=route[2]["x"] if route else "", sourceZ=route[2]["z"] if route else "",
                            **dict.fromkeys(STAGES, 0))
            result.append(open_gap)
        open_gap["end"] = tick
        open_gap["ticks"] += 1
        open_gap[key] += 1
    assert cash == next(a["balance"] for a in w["accounts"] if a["id"] == wallet)
    assert sum(r["ticks"] for r in result) + len(production) == ticks + 1 - start
    for inv_id, amount in [(e["input"], on_hand), (player["inventory"], in_bag)]:
        inv = next(i for i in w["inventories"] if i["id"] == inv_id)
        assert amount == sum(x["value"] for x in inv["stock"] if x["key"] == raw)
    runs = []
    for i, (depart, issued, target) in enumerate(premove):
        upper = premove[i+1][0] if i + 1 < len(premove) else ticks + 1
        segment = [ev for ev in events if depart <= ev["tick"] < upper]

        def at(kind, ordinal=0):
            found = [ev["tick"] for ev in segment if ev["type"] == kind and
                     (ev["itemId"] == raw or kind.startswith("Movement"))]
            return found[ordinal] if len(found) > ordinal else ""

        completed = at("TransferCompleted")
        amount = sum(ev["quantity"] for ev in segment if ev["type"] == "StockTransferred" and
                     ev["itemId"] == raw and ev["entityId"] == e["input"])
        runs.append(dict(owner=owner, item=raw, x=target["x"], z=target["z"], issued=issued, depart=depart,
                         arrival=at("MovementArrived"), harvest=at("HarvestStarted"), picked=at("HarvestCompleted"),
                         returnStart=at("MovementStarted", 1), destination=at("MovementArrived", 1),
                         unloading=at("TransferStarted"), done=completed, quantity=amount,
                         duration=completed-issued if completed else ""))
    assert sum(r["quantity"] for r in runs) == sum(ev["quantity"] for ev in events
        if ev["type"] == "StockTransferred" and ev["itemId"] == raw and ev["entityId"] == e["input"])
    recipe = next(x for x in w["config"]["recipes"] if x["id"] == e["recipeId"])
    good = next(x for x in w["config"]["items"] if x["id"] == raw)
    labor = Counter()
    wages = Counter()
    for ev in events:
        if ev["type"] == "EmploymentChanged":
            assert ev["phase"] == 5
            labor[ev["tick"]] += ev["quantity"]
        if ev["type"] == "WagesPaid":
            assert ev["phase"] == 4
            wages[ev["tick"]] += ev["amountMinor"]
    headcount = waiting = staff = paid = 0
    rate = e["definition"]["wageMinor"]
    for t in range(1, ticks + 1):
        active, remainder = divmod(wages[t], rate)
        assert not remainder and 0 <= active <= headcount
        staff += headcount
        paid += active
        waiting += headcount - active
        headcount += labor[t]
    assert headcount == e["group"]["headcount"] and staff == paid + waiting
    facts = dict(owner=owner, item=raw, kit=size, unitVolume=good["unitVolume"], base=good["basePriceMinor"],
                 capacity=e["definition"]["inputCapacity"], cycle=recipe["fullStaffTicks"], start=start,
                 active=len(production), completed=e["completed"], firstWork=min(wages), staff=staff, paid=paid,
                 wageMinor=rate, idle=waiting, peopleAtEnd=headcount)
    return result, runs, facts


def details(path):
    def typed(cell):
        return int(cell) if cell.isdecimal() else cell

    with path.open(newline="", encoding="utf-8") as file:
        return [{k: typed(v) for k, v in row.items()} for row in csv.DictReader(file)]


def stock_options(lines, trips):
    for line in lines:
        legs = [t for t in trips if t["owner"] == line["owner"] and t["done"]]
        lead = median_low(t["duration"] for t in legs)
        for option in (2, 4, 6, 8, 12, "lead"):
            target = option if option != "lead" else min(12, (lead + 20 - 1) // line["cycle"] + 3)
            units = min(target * line["kit"], line["capacity"] // line["unitVolume"])
            ticks = units // line["kit"] * line["cycle"]
            yield dict(**line, option=option, medianLead=lead, target=target, units=units,
                       assumedCost=units * line["base"], fullSpeedTicks=ticks,
                       covered=sum(t["duration"] <= ticks for t in legs), total=len(legs))


def captured(src, branches):
    sets = {}
    gaps, trips, lines = [], [], []
    checkpoint = None
    for name in ("dynamic", "before"):
        w = initial(src / f"control-{name}.save")
        sets[name] = [json.loads(line) for line in (src / f"{name}.jsonl").read_text(encoding="utf-8").splitlines()]
        for row in sets[name]:
            assert row["world"] == w["stateHash"] and row["configHash"] == w["configHash"]
        parts = [timeline(w, e) for e in sorted(w["enterprises"], key=lambda e: e["definition"]["ownerId"])]
        state = {k: v for k, v in w.items() if k not in ("config", "configHash", "stateHash")}
        if name == "dynamic":
            checkpoint = state
            for downtime, runs, facts in parts:
                gaps.extend(downtime)
                trips.extend(runs)
                lines.append(facts)
        else:
            assert state == checkpoint
            assert gaps == [x for g, _, _ in parts for x in g]
            assert trips == [x for _, t, _ in parts for x in t]
            assert lines == [f for _, _, f in parts]
    return dict(seed=w["config"]["seed"], map=MAP,
                dynamicSha256=sha256((src / "control-dynamic.profile").read_bytes()).hexdigest(),
                atChoice=dict(events=len(w["events"]), commands=len(w["commands"]), postings=len(w["ledger"]),
                              initial=w["initialMoney"], incoming=w["externalIn"], outgoing=w["externalOut"],
                              accounts=sum(a["balance"] for a in w["accounts"]),
                              population=w["population"], unemployed=w["unemployed"]),
                branches=branches, measurements=sets, lines=lines, gaps=gaps, trips=trips)


def summarize(data, folder):
    assert data["seed"] == 42 and data["map"] == MAP
    assert data["dynamicSha256"] == "05bcf0d30034da0b0bfc1075376d1c53f28a7798c5413d78cc10b12ab43b9430"
    start = data["atChoice"]
    assert start["initial"] + start["incoming"] - start["outgoing"] == start["accounts"]
    assert sum(x["peopleAtEnd"] for x in data["lines"]) + start["unemployed"] == start["population"]
    old = json.loads((OLD / "investment-state.json").read_text(encoding="utf-8"))
    assert sha256((OLD / "real-v1-2.json").read_bytes()).hexdigest() == old["profileSha256"]
    result = []
    with (OLD / "investments.csv").open(newline="", encoding="utf-8") as file:
        reference = {(row["branch"], int(row["ticks"])): row for row in csv.DictReader(file)}
    for name, selected in (("dynamic", data["branches"]), ("before", "E")):
        measurements = sorted(data["measurements"][name], key=lambda r: (r["branch"], r["elapsed"]))
        assert [(r["branch"], r["elapsed"]) for r in measurements] == [
            (b, t) for b in sorted(selected) for t in (1000, 3000, 5000, 10000)]
        if name == "before":
            assert measurements[0]["world"] == old["world"]
            assert measurements[0]["configHash"] == old["configHash"]
        for row in measurements:
            assert all(row[field] == old[field] for field in ["start", "controllers", "initial", "balanceMinor"])
            assert row["world"] == measurements[0]["world"] and row["configHash"] == measurements[0]["configHash"]
            assert row["cashChange"] == sum(row["receipts"].values()) - sum(row["payments"].values())
            assert row["change"] == row["capital"]["totalMinor"] - row["initial"]["totalMinor"]
            bond = row["payments"].get("DeliveryBond", 0) - row["receipts"].get("DeliveryBondReturn", 0)
            escrow = row["payments"].get("ServiceFunding", 0) - row["fee"]
            assert row["cashChange"] + bond + escrow == row["capital"]["moneyMinor"] - row["balanceMinor"]
            assert row["capital"]["totalMinor"] == sum(row["capital"][k] for k in (
                "moneyMinor", "stockMinor", "workInProgressMinor", "landMinor",
                "buildingsMinor", "equipmentMinor")) - row["capital"]["liabilitiesMinor"]
            assert 0 <= row["sold"] <= row["output"] + 28 and 0 <= row["minimum"]
            assert 0 <= row["freeTicks"] <= row["elapsed"]
            assert 0 <= row["dry"] <= row["elapsed"] * row["workshops"]
            supply = row.get("supply", {})
            assert supply.get("milkTrips", 0) <= row["trips"]
            assert supply.get("milkCost", 0) <= row["payments"].get("LogisticsWages", 0)
            cart = reference["A", row["elapsed"]]
            result.append(dict(rules=name, branch=row["branch"], ticks=row["elapsed"], output=row["output"],
                               sales=row["sold"], revenue=row["revenue"], capitalChange=row["change"],
                               cashChange=row["cashChange"], cashVsCart=row["cashChange"]-int(cart["cashChange"]),
                               capitalVsCart=row["change"]-int(cart["capitalChange"]),
                               free=row["freeTicks"], dry=row["dry"],
                               trips=row["trips"], inbound=row["inbound"], services=row["serviced"],
                               fee=row["fee"], bond=bond, serviceEscrow=escrow,
                               payroll=sum(v for k, v in row["payments"].items() if k.endswith("Wages")),
                               driversCost=row["payments"].get("LogisticsWages", 0),
                               **{k: supply.get(k, "") for k in ("drivers", "empty", "reserved",
                                  "stoppedWithStock", "maximum", "firstCycle", "firstDeparture", "firstReceipt",
                                  "milkTrips", "milkCost")},
                               **{k: supply["stages"].get(k, 0) if supply else "" for k in
                                  ("FetchingEmpty", "Loading", "ReturningInput", "Unloading")}))
            if row["branch"] in "ABDF":
                aliases = dict(sales="sold", services="serviced", driversCost="drivers", dry="noInputs")
                measured = ("output", "sales", "revenue", "capitalChange", "cashChange", "free",
                            "dry", "trips", "inbound", "services", "fee", "payroll", "driversCost")
                source = reference[row["branch"], row["elapsed"]]
                assert all(result[-1][k] == int(source[aliases.get(k, k)]) for k in measured)
    for line in data["lines"]:
        assert line["staff"] == line["paid"] + line["idle"]
        gaps = [r for r in data["gaps"] if r["owner"] == line["owner"]]
        assert sum(r["ticks"] for r in gaps) + line["active"] == 4001 - line["start"]
        for gap in gaps:
            assert gap["end"] - gap["start"] + 1 == gap["ticks"] == sum(gap[k] for k in STAGES)
            assert (gap["openingStock"] < gap["kit"]) == (gap["constraint"] == "inputs")
    for leg in data["trips"]:
        if leg["done"]:
            assert leg["quantity"] > 0 and leg["done"] - leg["issued"] == leg["duration"]
            steps = [leg[k] for k in ("issued", "depart", "arrival", "harvest", "picked",
                                      "returnStart", "destination", "unloading", "done")]
            assert sorted(steps) == steps
    rows(folder / "supply-gaps.csv", data["gaps"])
    rows(folder / "supply-trips.csv", data["trips"])
    rows(folder / "supply-targets.csv", list(stock_options(data["lines"], data["trips"])))
    rows(folder / "supply-cases.csv", result)


def city_samples(directory, out):
    """Два наблюдаемых мира 1.3. Не добавлять к числу запусков общей серии."""
    people, periods = [], []
    source = directory / "observations.jsonl.gz"
    archived = {}
    if source.exists():
        with gzip.open(source, "rt", encoding="utf-8") as file:
            for line in file:
                record = json.loads(line)
                if record["run"] in ("D42", "D43") and record["ticks"] == 10000:
                    assert record["seed"] not in archived
                    archived[record["seed"]] = record
    for seed in (42, 43):
        d = archived[seed] if source.exists() else json.loads(
            (directory / f"D{seed}.json.10000.json").read_text(encoding="utf-8"))
        assert (d["profile"], d["seed"], d["map"], d["count"], d["ticks"]) == (
            "real-economy-v1-3", seed, "long_tract_v3", 3, 10000)
        assert d["profileSha"] == "a540fe94e5b9dc17463925ddbc8d75e3cab44344e94fd59e2e177307b51397ef"
        roster = {r["actorId"]: r["industryId"] for r in d["startingSpecializationRoster"]}
        windows = d["industrial"]["windows"]
        assert [w["endTick"] for w in windows] == list(range(1000, 10001, 1000))
        local = [c for c in d["deliveryContracts"] if c["buyOfferId"]]
        receipts = d["trade"]["receipts"]
        for contract in local:
            accepted = [r for r in receipts if r["contract"] == contract["id"]]
            assert all(r["seller"] == contract["supplier"]["value"] and
                       r["buyer"] == contract["buyer"]["value"] for r in accepted)
            assert sum(r["amountMinor"] for r in accepted) == contract["paidMinor"]
            assert sum(r["quantity"] for r in accepted) == contract["deliveredQuantity"]
        for w in windows:
            filled = sum(x["staffTicks"] for x in w["actors"].values())
            assert w["populationTicks"] - w["unemployedTicks"] == filled + w["netRecruitment"]
            assert filled == sum(w["living"]["staffTicks"].values()) and w["living"]["errorMinor"] == 0
            assert 0 <= w["fundedVacancyTicks"] <= w["openVacancyTicks"]
        assert sum(x["payrollMinor"] for w in windows for x in w["actors"].values()) == d["ledgerReview"]["earned"]
        assert sum(a["metrics"].get("n.SupplyReordered", 0) for a in d["actors"].values()) == sum(
            w["living"]["reordered"] for w in windows)
        assert sum(x["trips"] for w in windows for x in w["actors"].values()) == sum(
            x["completedTrips"] for x in d["logistics"])
        assert {k for k in d["ledgerReview"]["reasons"] if "Wage" in k} == {"LogisticsWages", "Wages"}
        for owner, a in sorted(d["actors"].items()):
            metrics = a["metrics"]
            assert not metrics.get("action.SetWage", 0)
            assert metrics["money.LogisticsWagesPaid"] == metrics["out.LogisticsWages"]
            assert metrics["n.LogisticsWagesPaid"] * 5 == metrics["out.LogisticsWages"]
            assert sum(w["actors"][owner]["trips"] for w in windows) == metrics["n.LogisticsTripCompleted"]
            bought = [r for r in receipts if r["buyer"] == int(owner)]
            contracts = [c for c in local if c["buyer"]["value"] == int(owner)]
            assert sum(c["paidMinor"] for c in contracts) == sum(r["amountMinor"] for r in bought)
            paid = Counter()
            for contract in contracts:
                if contract["paidMinor"]:
                    paid[contract["buyOfferId"]] += contract["paidMinor"]
            manual = metrics["n.BuyOfferPublished"] - metrics["n.SupplyReordered"]
            assert manual == metrics.get("action.CreateBuyOffer", 0)
            automatic = max(0, len(paid) - manual)
            people.append(dict(seed=seed, owner=owner, industry=roster[int(owner)],
                               **{k: a["first"].get(k, "") for k in (
                                   "ProductionSettingChanged", "ProductionCompleted", "SupplyReordered",
                                   "VehiclePurchased", "EquipmentCycleCompleted", "LogisticsTripCompleted",
                                   "LogisticsInputReceived")},
                               automatic=metrics["n.SupplyReordered"], offeredMinor=metrics["money.SupplyReordered"],
                               manual=manual, paidOffers=len(paid), minimumAutoPaidOffers=automatic,
                               minimumAutoMinor=sum(sorted(paid.values())[:automatic]),
                               localContracts=len(contracts), fulfilled=sum(c["status"] == "Fulfilled" for c in contracts),
                               localPaidMinor=sum(r["amountMinor"] for r in bought),
                               driverCost=metrics["out.LogisticsWages"], driverTicks=metrics["n.LogisticsWagesPaid"],
                               **{k: sum(w["actors"][owner][k] for w in windows) for k in (
                                   "ownerTravelTicks", "ownerHarvestTicks", "trips", "machineUnits", "manualUnits",
                                   "lineTicks", "advancedTicks", "starvedTicks", "batches", "outputUnits",
                                   "productSalesUnits", "productSalesMinor", "payrollMinor", "logisticsMinor")}))
        assert sum(p["driverCost"] for p in people if p["seed"] == seed) == d["ledgerReview"]["reasons"]["LogisticsWages"]
        for group in (windows[:5], windows[5:]):
            staff = Counter()
            actors = Counter()
            for w in group:
                staff.update(w["living"]["staffTicks"])
                for actor in w["actors"].values():
                    actors.update({k: v for k, v in actor.items() if isinstance(v, int)})
            paid = actors["workingTicks"]
            assert actors["retainedTicks"] + paid == actors["staffTicks"] == sum(staff.values())
            assert actors["payrollMinor"] == 5 * paid
            periods.append(dict(seed=seed, start=group[0]["startTick"], end=group[-1]["endTick"], hashAt10000=d["hash"],
                                **{k: sum(w[k] for w in group) for k in (
                                    "populationTicks", "unemployedTicks", "openVacancyTicks", "fundedVacancyTicks")},
                                **{k: staff[k] for k in ("Production", "Extraction", "Logistics")},
                                **{k: actors[k] for k in (
                                    "staffTicks", "workingTicks", "productionWorkingTicks", "retainedTicks",
                                    "ownerTravelTicks", "trips", "lineTicks", "advancedTicks", "starvedTicks",
                                    "payrollMinor", "logisticsMinor")},
                                **{k: sum(w["living"][k] for w in group) for k in (
                                    "reordered", "vehicleTicks", "activeVehicleTicks", "volumeTicks", "capacityTicks")}))
    rows(out / "supply-city.csv", people)
    rows(out / "supply-labor.csv", periods)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("work", type=Path)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--city", action="store_true")
    parser.add_argument("--dll", type=Path)
    parser.add_argument("--branches", default="EABDF")
    parser.add_argument("--verify", action="store_true")
    args = parser.parse_args()
    args.work.mkdir(exist_ok=True, parents=True)
    evidence = "supply-evidence.json"
    if args.city:
        destination = args.out or args.work
        destination.mkdir(exist_ok=True, parents=True)
        city_samples(args.work, destination)
    elif args.verify:
        with TemporaryDirectory() as work:
            facts = json.loads((args.work / evidence).read_text(encoding="utf-8"))
            assert facts["branches"] == args.branches
            for key in ("gaps", "trips"):
                facts[key] = details(args.work / f"supply-{key}.csv")
            summarize(facts, Path(work))
            if (args.work / "observations.jsonl.gz").exists():
                city_samples(args.work, Path(work))
            for path in Path(work).glob("*.csv"):
                assert path.read_text(encoding="utf-8") == (args.work / path.name).read_text(encoding="utf-8")
    else:
        if args.dll:
            run(args.work, args.dll, args.branches)
        destination = args.out or args.work
        facts = captured(args.work, args.branches)
        destination.mkdir(exist_ok=True, parents=True)
        summarize(facts, destination)
        for key in ("gaps", "trips"):
            del facts[key]
        (destination / evidence).write_text(json.dumps(facts, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

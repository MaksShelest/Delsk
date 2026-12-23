"""Проверка сырых файлов Runner, City5 и B2. Не выполняет тиков."""

from catalog import ROOT, DATA, PREV, Model, load, read, write, payroll, dump
from engine import SEEDS, digest
from collections import Counter, defaultdict
from pathlib import Path
import sys
import json

sys.path.insert(0, str(ROOT / "tools/E677"))
import audit


def batches(events, spec):
    wage, energy, qty = 0, 0, 0
    rem, lines = {}, {}
    started = {}
    count = active = nominal = full = 0
    for e in events:
        k, v, p = e["type"], e["entityId"], e["amountMinor"]
        if k == "WorkshopBatchStarted":
            line = int(e["reasonCode"])
            lines[line] = started[v] = dict(r=spec[e["itemId"]], rate=p, inputs={}, active=0, energy=0)
        elif k == "ProductionBatchStarted":
            started[v]["inputs"][e["itemId"]] = e["quantity"]
        elif k == "WagesPaid" and v in lines and e["phase"] == 4:
            b = lines[v]
            expect, rem[v] = payroll(e["quantity"], 1, b["rate"], rem.get(v, 0))
            wage += abs(p - expect)
            b["active"] += 1
        elif k == "EnergyPaid":
            lines[v]["energy"] += p
        elif k == "ProductionCompleted":
            b = started.pop(v)
            r = b["r"]
            assert b["inputs"] == r["inputs"] and e["itemId"] == r["item"]
            qty += abs(e["quantity"] - r["q"])
            energy += abs(b["energy"] - r["energy"])
            active += b["active"]
            nominal += r["ticks"]
            full += int(b["active"] == r["ticks"])
            count += 1
    assert wage == energy == qty == 0
    return dict(
        batches=count,
        fullTimeBatches=full,
        nominalWork=nominal,
        paidTicks=active,
        errorPayroll=wage,
        errorUnits=qty,
        errorEnergy=energy,
    )


def reconcile_cash(state, control, n):
    # CapitalOf включает недоступные суммы. Сверяем каждый залог по номеру счёта.
    balance = {audit.ident(x["id"]): x["balanceMinor"] for x in state["accounts"]}
    held = Counter()
    for c in state["deliveryContracts"]:
        if c["buyer"]:
            held[audit.ident(c["buyer"])] += balance[audit.ident(c["escrowAccount"])]
        held[audit.ident(c["supplier"])] += balance[audit.ident(c["bondAccount"])]
    for p in state["marketAllocations"]:
        held[audit.ident(p["buyer"])] += balance[audit.ident(p["escrowAccount"])]
    if control:
        for actor in state["participants"]:
            k = audit.ident(actor["id"])
            cash = balance[audit.ident(actor["accountId"])]
            r = control[n, k]
            assert cash + held[k] == r["cash"], (n, k, cash, held[k], r["cash"])
            assert cash + held[k] - 30000 - r["cashGrants"] == r["cashChangeExGrants"]
            control[n, k] = dict(r, cash=cash, cashChangeExGrants=r["cashChangeExGrants"] - held[k])
    return held


def mark(m, state, firm):
    # Единая смета 1.14. Незавершёнка и товары без покупателя не создают доход.
    actor = firm["actor"]
    own = lambda x: audit.ident(x["ownerId"]) == actor
    builds = [x for x in state["buildings"] if own(x) and x["kind"] == "Production"]
    plant = 0
    for b in builds:
        for step in m.src["construction"]:
            if step["industry"] == b["typeId"] and step["level"] <= b["level"]:
                plant += step["cost"] + sum(m.src["price"][k] * q for k, q in step["materials"].items())
    slots = sum(len(x.get("workshops", [])) - 1 for x in state["enterprises"] if own(x))
    outfit = m.src["outfit"]
    plant += slots * (
        outfit["priceMinor"] + sum(m.src["price"][g["itemId"]] * g["quantity"] for g in outfit["materials"])
    )
    stock = sum(
        g["quantity"] * m.src["price"][g["itemId"]]
        for x in state["inventories"]
        if own(x)
        for g in x["stock"]
    )
    return plant, stock, sorted(x["typeId"] for x in builds)


def one(path, arm, n, m, details):
    b = arm == "B"
    case = f"City5-{n}" if b else f"D-{n}"
    d = load(path / "out/catalog.json")
    tables = defaultdict(list)
    meta = control = None
    reasons = Counter()
    folder = path / f"series/run-D-{n}"
    source = folder / "run"
    if arm in "CE":
        source = path / arm / str(n) / "run"
        w = load(source.parents[1] / "profile.json")["world"]
        d["items"] = w["items"]
        d["recipes"] = w["recipes"]
        for target, edited in zip(
            d["economy"]["productionContent"]["imports"], w["rules"]["productionContent"]["imports"]
        ):
            assert target["itemId"] == edited["itemId"]
            target["unitPriceMinor"] = edited["unitPriceMinor"]
    if b:
        base = path / "out" / case
        meta = load(base.with_suffix(".json"))
        assert meta["tick"] == 6000 and not meta["failure"]
        city = meta["community"]
        state = load(base.with_suffix(".state"))
        ledger = base.with_suffix(".ledger")
        stream = base.with_suffix(".events")
        world = meta["world"]
        tape = meta["commands"]
        for t in meta["time"].values():
            reasons.update({k[5:]: v for k, v in t.items() if k.startswith("line/")})
        fork = meta["trace"][-1]
        assert "prefix" in fork
    else:
        summary = load(source / "summary.json")
        assert summary["status"] == "succeeded" and load(source.parent / "cost.json")["exit"] == 0
        settings, diag, model, initial = audit.results.measure(source)
        assert (
            settings["seed"] == n
            and settings["movementSpeedMultiplier"] == 1
            and settings["researchMode"] == "fast"
        )
        assert all(x["kind"] == "entrepreneur-v9-market" for x in settings["controllers"])
        control = {(n, r["actor"]): r for r in model["businesses"]}
        city = diag["community"][-1]["city"]
        state = load(source / "final-state.json")
        stream = source / "events.jsonl"
        ledger = source / "ledger.jsonl"
        world = summary["stateHash"]
        tape = digest(source / "commands.jsonl")
        for u in diag["units"]:
            if u["kind"] == "workshop":
                reasons.update(u["ticksByReason"])
    assert state["tick"] == 6000 and city["error"] == 0
    events = list(audit.lines(stream))
    multi = {x["outputItem"] for x in d["recipes"] if len(x["inputs"]) > 1 and "_v" not in x["id"]}
    held = reconcile_cash(state, control, n)
    audit.reconcile(case, state, events, audit.lines(ledger), tables, city, multi, d, meta, control)
    amounts = tables["ledger"][0]
    row = tables["worlds"][0]
    counts = batches(events, {r["id"]: r for r in (m.new if arm in "CE" else m.old)})
    sha = dict(world=world, commands=tape, ledger=digest(ledger), events=digest(stream))
    if arm in "AB" and n in SEEDS[:3]:
        ref = next(
            r
            for r in read(PREV / ("runs.csv" if b else "replication.csv"))
            if (r["run"] == case if b else r["seed"] == str(n))
        )
        assert all(ref[k] == v for k, v in sha.items()), case
        if not b:
            assert ref["controller"] == summary["controllerStateHash"]
        old = next(r for r in read(PREV / "worlds.csv") if r["run"] == case)
        assert all(json_equal(v, old[k]) for k, v in row.items())
    details["hashes"].append(
        dict(
            arm=arm,
            seed=n,
            config=state["configHash"],
            **sha,
            controllers=None if b else summary["controllerStateHash"],
            prefix=fork["prefix"] if b else None,
            runner=load(folder / "cost.json")["dlls"]["Research.Runner.dll"],
            game=digest(folder / "game.json"),
            options=digest(folder / "controllers.json"),
            profile=digest(
                path / arm / "profile.json" if arm in "CE" else path / "series/profiles/real-v1-14.json"
            ),
        )
    )
    details["flows"].append(dict(arm=arm, seed=n, **{k: v for k, v in amounts.items() if k != "run"}))
    for label in ("output", "sales", "raw", "routeToShop"):
        for item, qty in row[label].items():
            details["goods"].append(dict(arm=arm, seed=n, kind=label, item=item, qty=qty))
    details["idle"].append(dict(arm=arm, seed=n, **reasons))
    stable = 0
    for firm in tables["firms"]:
        a = firm["actor"]
        plant, stock, portfolio = mark(m, state, firm)
        # Земля, техника и тележки в этих сериях оплачиваются по прежним ценам.
        firm.update(held=held[a], plant114=plant, stock114=stock, portfolio=portfolio)
    owner = {audit.ident(x["accountId"]): audit.ident(x["id"]) for x in state["participants"]}
    hard = Counter()
    for line in audit.lines(ledger):
        if line["reason"] in ("HandcartPurchase", "VehiclePurchase", "ParcelPurchase", "ResourcePurchase"):
            hard[owner[audit.ident(line["debitAccount"])]] += line["amountMinor"]
    for firm in tables["firms"]:
        a = firm["actor"]
        lower = firm["afterAllAid"] + firm["held"] + (firm["plant114"] + hard[a]) * 55 // 100
        stable += lower
        firm.update(fixedOther=hard[a], conservative=lower)
    for k in ("firms", "consumers", "trades"):
        for x in tables[k]:
            if k == "trades":
                assert x["seller"] != x["buyer"]
            x.pop("run")
            details[k].append(dict(arm=arm, seed=n, **x))
    trades = tables["trades"]
    net = city["income"] - amounts["ResidentIncomeTax"]
    spent = row["residents"] + row["residentImports"]
    assert spent == city["paid"]
    balances = Counter()
    for x in state["accounts"]:
        balances[x["kind"]] += x["balanceMinor"]
    assert net - spent == balances["WagesSink"]
    details["money"].append(
        dict(
            arm=arm,
            seed=n,
            initial=state["initialMoneyMinor"],
            moneyIn=row["moneyIn"],
            moneyOut=row["moneyOut"],
            **balances,
            total=sum(balances.values()),
            error=city["error"],
        )
    )
    return dict(
        arm=arm,
        seed=n,
        ticks=row["ticks"],
        population=city["residents"],
        privateJobs=city["privateJobs"],
        net=net,
        spend=spent,
        spendPct=100 * spent / net,
        satisfiedPct=100 * (row["localUnits"] + row["importedUnits"]) / row["demand"],
        localPct=100 * row["localUnits"] / row["demand"],
        importPct=100 * row["residentImports"] / spent,
        b2bPct=100 * row["b2b"] / (row["residents"] + row["exports"] + row["b2b"]),
        sellerCount=len({x["seller"] for x in trades}),
        buyerCount=len({x["buyer"] for x in trades}),
        unitsB2B=sum(x["units"] for x in trades),
        activePct=100 * reasons["Working"] / sum(reasons.values()) if reasons else None,
        products=len(row["output"]),
        multi=sum(row["multi"].values()),
        beforeInvestment=row["cashExSupport"] + row["investment"],
        **{
            k: row[k]
            for k in "exports imports residentImports residents b2b transactions links repeats demand localUnits importedUnits cashExSupport investment capitalExSupport".split()
        },
        escrow=held.total(),
        capital114haircut=stable,
        **counts,
    )


def json_equal(a, b):
    return str(a) == b or (isinstance(a, dict) and a == json.loads(b))


def main(path, dest=DATA, arms="ABCE", seeds=SEEDS):
    assert __debug__
    details = defaultdict(list)
    m = Model()
    for n in seeds:
        for arm in arms:
            rec = one(path, arm, n, m, details)
            details["runs"].append(rec)
            print(arm, n, rec["beforeInvestment"], round(rec["localPct"], 2), flush=True)
    if "A" in arms and "B" in arms:
        for n in seeds:
            assert len({x["config"] for x in details["hashes"] if x["seed"] == n and x["arm"] in "AB"}) == 1
    rep = load(path / "replay.jsonl")
    fast = load(path / "out/B2-42.json")
    assert (
        rep["ledger"]
        and rep["events"]
        and rep["world"] == fast["world"]
        and rep["count"] == fast["tick"] == 1500
    )
    budget = sum(x["ticks"] for x in details["runs"]) + rep["count"] + fast["tick"]
    assert budget <= 150000 and max(x["ticks"] for x in details["runs"]) <= 7000
    dest.mkdir(exist_ok=True, parents=True)
    for k, rows in details.items():
        write(dest / f"engine_{k}.csv", rows)
    dump(
        dest / "budget.json",
        dict(ticks=budget, cityRuns=len(details["runs"]), B2fast=fast["tick"], replay=rep),
    )


if __name__ == "__main__":
    main(Path(sys.argv[1]), Path(sys.argv[2]) if len(sys.argv) > 2 else DATA)

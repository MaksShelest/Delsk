"""Сводки, подбор и проверка на отложенных условиях."""

from collections import Counter, defaultdict
from itertools import product
from catalog import write, DATA, Model
from city import Block, Reject, GOV, RES, EXT
from chains import pct


def experiment(m, arm, n, owners, sc, details=None, blocks=6):
    state = None
    funds = Counter()
    actors = Counter()
    sales = Counter()
    units = Counter()
    needs = Counter()
    links = Counter()
    deals = Counter()
    loss = Counter()
    income = load_sum = staff = 0
    case = dict(arm=arm, population=n, owners=owners, **sc)
    for h in range(1, blocks + 1):
        block = Block(m, arm, n, owners, h, sc, state)
        try:
            state = block.execute()
        except Reject as err:
            return dict(**case, status=str(err), failedAt=h)
        flow = state["flow"]
        cash = state["cash"]
        funds.update(flow)
        income += block.net
        staff += sum(state["people"].values())
        sales.update(state["sold"])
        needs.update(block.need)
        links.update(state["links"])
        deals.update(state["bets"])
        delta = sum(cash[a] - block.opening[a] for a in block.assets)
        loss.update(block.fail)
        load_sum += sum(block.line_ticks(a) for a in block.sectors)
        for a in block.assets:
            actors[a] += cash[a] - block.opening[a]
        for (a, b, k), v in state["links"].items():
            units[k] += v
        if details is None:
            continue

        def add(table, **row):
            details[table].append(dict(arm=arm, block=h, **row))

        for a in block.assets:
            add(
                "firms",
                firm=a,
                assets=block.fixed[a],
                cash=cash[a],
                minCash=state["low"][a],
                change=cash[a] - block.opening[a],
                ownerTicks=state["owner"][a],
                truckTicks=state["haul"][a],
                lineTicks=block.line_ticks(a) if a in block.sectors else None,
                crew=sum(v for (z, k), v in state["people"].items() if z == a),
            )
        for k in m.vol:
            add(
                "physical",
                item=k,
                opening=sum(q for (z, i), q in block.start.items() if i == k),
                output=state["made"][k],
                imported=state["buy"][k],
                process=state["business"]["process", k],
                service=state["business"]["service", k],
                pack=state["business"]["pack", k],
                demand=block.need.get(k, 0),
                local=state["sold"]["retail", k],
                residentImport=state["sold"]["import", k],
                exported=state["sold"]["exports", k],
                use=state["consume"][k],
                closing=sum(q for (z, i), q in state["inv"].items() if i == k),
            )
        for (a, b, k), qty in state["links"].items():
            add(
                "sales",
                seller=a,
                buyer=b,
                item=k,
                units=qty,
                payments=state["bets"][a, b, k],
                gross=qty * m.price[k],
            )
        add(
            "macro",
            **flow,
            netIncome=block.net,
            businessCash=sum(cash[a] for a in block.assets),
            businessChange=delta,
            households=cash[RES],
            town=cash[GOV],
            city=sum(cash.values()) - cash[EXT],
            externalNet=block.opening[EXT] - cash[EXT],
            assets=sum(block.fixed.values()),
            committedStock=sum(m.price[i] * q for (a, i), q in state["inv"].items()),
            contractOwner=",".join(block.labels),
            contractGain=state["business"]["contract", "gain"],
            contractB2B=state["business"]["contract", "b2b"],
            residual=sum(cash.values()) - sum(block.opening.values()),
        )
    sold = funds["retail"] + funds["exports"] + funds["b2b"] + funds["contracts"]
    spent = funds["retail"] + funds["consumerImports"]
    local = sum(sales["retail", k] for k in needs)
    imp = sum(sales["import", k] for k in needs)
    savings = income - spent
    externalOut = funds["consumerImports"] + funds["businessImports"] + funds["serviceFreight"]
    externalOther = funds["contracts"] + funds["remote"] + funds["jobReimbursement"]
    treasury = cash[GOV] - m.cfg["finance"]["treasuryMinor"]
    assert treasury + savings + actors.total() == funds["exports"] + externalOther - externalOut
    return dict(
        **case,
        status="ok",
        netIncome=income,
        spend=spent,
        spendPct=pct(spent, income),
        demand=needs.total(),
        localUnits=local,
        importedUnits=imp,
        satisfiedPct=pct(local + imp, needs.total()),
        localPct=pct(local, needs.total()),
        importPct=pct(funds["consumerImports"], spent),
        b2bPct=pct(funds["b2b"], sold),
        b2b=funds["b2b"],
        transactions=deals.total(),
        repeats=deals.total() - len(deals),
        units=links.total(),
        sellers=len({a for a, b, k in deals}),
        buyers=len({b for a, b, k in deals}),
        loadPct=pct(load_sum, 1000 * blocks * (len(block.sectors) + bool(block.extra))),
        staff=staff / blocks,
        firmChange=actors.total(),
        worst=min(actors.values()),
        negative=sum(x < 0 for x in actors.values()),
        fundsPerMinute=actors.total() * 60 / (blocks * 1000 * 100 * owners),
        treasuryChange=treasury,
        savings=savings,
        moneyChange=treasury + savings + actors.total(),
        assets=sum(block.fixed.values()),
        exports=funds["exports"],
        contracts=funds["contracts"],
        importsPaid=externalOut,
        exportToHoldCity=max(0, externalOut - externalOther),
        exportToHoldFirms=max(0, externalOut + savings + treasury - externalOther),
        failures=dict(loss),
    )


def distance(x):
    """Суммарный недобор или превышение в процентных пунктах. Убытки видны отдельно."""
    if x["status"] != "ok":
        return 10000
    return sum(
        max(0, a - x[k], x[k] - b)
        for k, a, b in [
            ("satisfiedPct", 90, 100),
            ("localPct", 70, 90),
            ("spendPct", 60, 70),
            ("importPct", 10, 25),
            ("b2bPct", 20, 35),
            ("loadPct", 40, 70),
        ]
    )


def run(m, dest):
    details = defaultdict(list)
    experiments = [experiment(m, a, 80 if a < "E" else 200, 10, {}, details) for a in "CDEFGHI"]
    assert all(x["status"] == "ok" for x in experiments)
    write(dest / "experiments.csv", experiments)
    for name, rows in details.items():
        write(dest / f"city_{name}.csv", rows)
    # Настройка только на срезе публикаций 42. Ранжирование без доступа к отложенным условиям.
    grid = []
    for n, volume, external, priority in product(
        (100, 150, 200, 300), (70, 85, 100), (25, 50, 80), ("normal", "bulk")
    ):
        sc = dict(basketPct=volume, export=external, priority=priority)
        x = experiment(m, "H", n, 10, sc, blocks=3)
        grid.append(dict(**x, distance=distance(x)))
    grid.sort(key=lambda x: (x["distance"], x.get("negative", 10), -x.get("firmChange", 0)))
    write(dest / "search.csv", grid)
    win = grid[0]
    hold = []
    for seed, leg, owners in product((100, 101), (7, 16, 25), (8, 10, 12)):
        for mode in ("default", "selected"):
            chosen = mode == "selected"
            sc = dict(
                seed=seed,
                leg=leg,
                cells=2 * leg - 6,
                **({k: win[k] for k in ("basketPct", "export", "priority")} if chosen else {}),
            )
            x = experiment(m, "H", win["population"] if chosen else 200, owners, sc)
            hold.append(dict(**x, mode=mode, distance=distance(x)))
    write(dest / "validation.csv", hold)
    cases = []
    for k, options in dict(
        population=[80, 100, 150, 200, 300, 400],
        owners=[6, 8, 12, 15],
        cash=[15000, 30000, 60000],
        export=[0, 25, 75, 100],
        imports=[25, 50, 75],
        local=[False],
        localService=[True],
        priority=["bulk", "value"],
        jobs=["all", "off"],
        leg=[6, 16, 25],
    ).items():
        for v in options:
            sc = {} if k in ("population", "owners") else {k: v}
            x = experiment(m, "H", v if k == "population" else 200, v if k == "owners" else 10, sc)
            cases.append(dict(**x, vary=k, value=v, distance=distance(x)))
    write(dest / "sensitivity.csv", cases)
    # Сравнение прибыли каждого владельца, включая проигравших от местной кооперации.
    result = []
    for flag in (True, False):
        rows = defaultdict(list)
        experiment(m, "H", 200, 10, dict(local=flag), rows)
        for r in rows["firms"]:
            result.append(dict(local=int(flag), **r))
    write(dest / "independence.csv", result)
    # Дополнительная проверка снабжения ТО без обязательных местных закупок.
    service = defaultdict(list)
    experiment(m, "H", 200, 10, dict(localService=True), service)
    for name in ("sales", "firms"):
        write(dest / f"service_{name}.csv", service[name])


if __name__ == "__main__":
    run(Model(), DATA)

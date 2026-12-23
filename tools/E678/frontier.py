"""Непрерывная релаксация потоков за 6000 тиков. Расчёты LP не записывают деньги в книгу."""

import numpy as np
from scipy.optimize import linprog
from catalog import PREV, read, write, Model, DATA, up, parts


def frontier(m, n, seed, quota, loadCap, goal="fair", pay=100, volume=100, mobile=0):
    cfg = m.cfg
    recipes = m.base
    rows = {r["id"]: r for r in recipes}
    sectors = list(dict.fromkeys(r["industry"] for r in recipes))
    demand = {k: up(n * a, 100) * (60 // b) * volume / 100 for k, (a, b) in cfg["basket"].items()}
    public = [(n * x + 50) // 100 for x in cfg["publicJobs"]]
    publicPay = sum(q * r * 60 for q, r in zip(public, cfg["publicRate"]))
    offers = {
        r["item"]: int(r["offered"]) * quota / 100
        for r in read(PREV / "market.csv")
        if int(r["run"][2:]) == seed
    }
    terms = {r["itemId"]: r for r in m.src["terminal"]}
    vars = []

    def add(key):
        vars.append(key)

    for k in rows:
        add(("recipe", k))
    for k in m.vol:
        for i in ("buy", "sell", "retail", "external", "raw"):
            add((i, k))
    add(("fair", "all"))
    e = np.eye(len(vars))
    ref = dict(zip(vars, e))

    def var(kind, k):
        return ref[kind, k]

    z = np.zeros(len(vars))
    eq = []
    constraints = []

    def le(a, b):
        constraints.append((a, b))

    def equal(a, b):
        eq.append((a, b))

    labour = z.copy()
    wages = z.copy()
    output = {k: z.copy() for k in m.vol}
    inputs = {k: z.copy() for k in m.vol}
    loads = {k: z.copy() for k in sectors}
    cost = z.copy()
    for r in recipes:
        b = var("recipe", r["id"])
        output[r["item"]] += r["q"] * b
        loads[r["industry"]] += r["ticks"] * b
        labour += r["staff"] * r["ticks"] * b
        wages += 3.33 * r["staff"] * r["ticks"] * b
        cost += r["energy"] * b
        for k, q in r["inputs"].items():
            inputs[k] += q * b
    for a, t in loads.items():
        le(t, 6000 * loadCap / 100)
        le(var("fair", "all") * 6000 - t, 0)
    # Подготовлены восемь линий IV, технический расход точный в среднем за серию.
    service = parts(4, cfg)
    retail = imports = consumer = volumeLocal = volumeAny = exports = 0 * z
    for k in m.vol:
        raw, buy, sell, local, abroad = [var(i, k) for i in ("raw", "buy", "sell", "retail", "external")]
        if k not in m.resources:
            le(raw, 0)
        else:
            rig = next(
                r for r in m.src["rigs"] if k in [x["itemId"] for x in r["levels"][0]["outputByResource"]]
            )
            x = rig["levels"][0]
            ratio = x["cycleTicks"] / next(a["quantity"] for a in x["outputByResource"] if a["itemId"] == k)
            labour += ratio * raw
            wages += 5 * ratio * raw
            le(
                raw,
                sum(
                    (c + 6000 // period * reg) * sites
                    for item, _, c, reg, period, _, sites in m.src["nodes"]
                    if item == k
                ),
            )
        fixed = service.get(k, 0) * len(sectors) * 6000 * 0.005 / 500 + (
            mobile if k in ("lubricant", "spare") else 0
        )
        need = inputs[k] + service.get(k, 0) * 0.995 / 500 * sum(loads.values())
        # Покупка из столицы допускается только для преобразования или прямого потребления.
        equal(output[k] + raw + buy - sell - local - need, fixed)
        le(buy - need, fixed)
        le(local + abroad, demand.get(k, 0))
        le(buy + abroad, terms[k]["package"] * 6)
        le(sell, offers.get(k, 0))
        exports = exports + sell * m.bid[k]
        imports = imports + buy * m.ask[k]
        retail = retail + local * m.price[k]
        consumer = consumer + abroad * up(m.ask[k] * 104, 100)
        volumeLocal = volumeLocal + local
        volumeAny = volumeAny + local + abroad
    le(exports, 16 * 6 * m.src["exchange"]["bootstrapBaseBudgetMinor"])
    le(labour, (n - sum(public)) * 6000)
    # Допускаем даже десять оплачиваемых водителей без вычета их из штата.
    # Это завышает доход жителей и ослабляет ограничение, делая проверку мягче.
    budget = 0.95 * 0.65 * pay / 100
    le(retail + consumer - budget * wages, budget * (publicPay + 10 * 5 * 6000))
    profit = (exports + retail) * 0.95 - imports - wages - cost
    le(-profit, 0)
    total = sum(demand.values())
    if goal in ("fair", "targets"):
        le(-volumeAny, -0.9 * total)
        le(-volumeLocal, -0.7 * total)
        le(volumeLocal, 0.9 * total)
        le(0.75 * consumer - 0.25 * retail, 0)
        le(0.1 * retail - 0.9 * consumer, 0)
    if goal == "targets":
        le(-var("fair", "all"), -0.4)
    objective = {"coverage": volumeAny, "profit": profit, "local": volumeLocal}.get(goal, var("fair", "all"))
    result = linprog(
        -objective,
        A_ub=np.stack([a for a, b in constraints]),
        b_ub=[b for a, b in constraints],
        A_eq=np.stack([a for a, b in eq]),
        b_eq=[b for a, b in eq],
        bounds=(0, None),
        method="highs",
    )
    row = dict(
        seed=seed,
        n=n,
        offeredPct=quota,
        maxLoad=loadCap,
        objective=goal,
        pay=pay,
        volume=volume,
        mobile=mobile,
        status=result.status,
    )
    if not result.success:
        assert result.status == 2, result.message
        return row
    vals = result.x
    assert max(abs(a @ vals - b) for a, b in eq) < 1e-4 and max(a @ vals - b for a, b in constraints) < 1e-4
    return dict(
        **row,
        coverage=100 * (volumeAny @ vals) / total,
        local=100 * (volumeLocal @ vals) / total,
        spending=(consumer + retail) @ vals,
        profitUpper=profit @ vals,
        export=exports @ vals,
        importPurchases=imports @ vals,
        minLoad=min(t @ vals / 60 for t in loads.values()),
        **{s: t @ vals / 60 for s, t in loads.items()},
    )


def run(m, dest):
    rows = []
    for seed in (42, 100, 101):
        for n in (80, 100, 150, 200, 300, 400):
            for goal in ("coverage", "fair", "targets", "profit"):
                rows.append(frontier(m, n, seed, 50, 70, goal))
        for quota, cap, mobile, volume in [
            (100, 70, 0, 100),
            (100, 100, 0, 100),
            (100, 70, 120, 100),
            (100, 70, 300, 100),
            (100, 70, 600, 100),
            (50, 70, 120, 70),
            (0, 70, 0, 100),
        ]:
            for goal in ("fair", "targets", "coverage"):
                rows.append(frontier(m, 200, seed, quota, cap, goal, mobile=mobile, volume=volume))
    write(dest / "frontier.csv", rows)


if __name__ == "__main__":
    run(Model(), DATA)

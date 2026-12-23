"""Инженерные сметы. Не симуляция перемещений и не обещание покупателя."""

from collections import Counter
from catalog import up, total, goods, write, read, PREV, parts, payroll


def payback(cost, earned, duration):
    return up(cost * duration, earned) if earned > 0 else None


def pct(n, d):
    return 100 * n / d if d else None


def tax(gross, rate, carry=0):
    return divmod(gross * rate + carry, 100)


def gross_for(net, rate, carry=0):
    return ((net - 1) * 100 + carry) // (100 - rate) + 1 if net > 0 else 0


def trip(q, v, leg, capacity=50, rate=10):
    full, tail = divmod(q, capacity // v)
    trips = full + bool(tail)
    work = 2 * (full * up((capacity // v) * v, rate) + up(tail * v, rate))
    return trips, work, work + 2 * leg * trips


def fixed(m, r, price):
    steps = [x for x in m.src["construction"] if x["industry"] == r["industry"] and x["level"] <= r["level"]]
    tech = [x for x in m.src["modernization"] if x["version"] <= r["version"]]
    site = m.src["parcelCells"] * m.src["plot"]
    build = sum(x["cost"] + total(x["materials"], price) for x in steps)
    tools = sum(x["priceMinor"] + total(goods(x["materials"]), price) for x in tech)
    outfit = m.src["outfit"]
    extra = outfit["priceMinor"] + total(goods(outfit["materials"]), price)
    return dict(
        site=site,
        construction=build,
        modernization=tools,
        secondLine=extra,
        slots=steps[-1]["slots"],
        commission=sum(x["ticks"] for x in steps + tech),
        xpRequired=max(
            ([0] + m.src["expansion"])[r["level"] - 1], (0, 600, 3000, 12000, 40000)[r["technology"] - 1]
        ),
        fixed=site + build + tools,
    )


def unit_rows(m, old=False):
    cfg = m.cfg
    price, bid, ask = (
        (m.src["price"], m.src["export"], m.src["importAsk"]) if old else (m.price, m.bid, m.ask)
    )
    pub = Counter()
    for x in read(PREV / "market.csv"):
        pub[x["item"]] += int(x["offered"])
    for r in m.old if old else m.new:
        k, q, t = r["item"], r["q"], r["ticks"]
        costs = m.cost(r, price, old)
        # Для страны без местного поставщика нужен импорт по полной цене.
        costs["material"] += sum(
            (ask[i] - price[i]) * v for i, v in r["inputs"].items() if i in cfg["importOnly"]
        )
        cap = fixed(m, r, price)
        spend = sum(costs.values())
        rate = cfg["tax"]["retail"] if k in cfg["basket"] else cfg["tax"]["b2b"]
        money = q * price[k]
        duty = tax(money, rate)[0]
        profit = money - duty - spend
        exp = bid[k] * q
        x = exp - tax(exp, cfg["tax"]["retail"])[0] - spend
        # Предельная оценка резерва для двух полных циклов с предоплатой.
        work = 2 * spend
        capital = cap["fixed"] + work
        u = cfg["designLoad"]
        per = profit * 60 * u / (10000 * t)
        target = cfg["targetMinor"][m.category[k]] / 100
        cycle_count = 10 * u // t
        volume = total(r["inputs"], m.vol) + q * m.vol[k]
        shadow = up(cap["fixed"] * cfg["finance"]["holdingBpPer1000"] * t, 100000 * u)
        owner = cfg["logistics"]["dispatch"] * up(volume * cycle_count, 100)
        floor = up(gross_for(spend, rate), q)
        yield dict(
            id=r["id"],
            industry=r["industry"],
            item=k,
            tier=m.category[k],
            version=r["version"],
            level=r["level"],
            technology=r["technology"],
            ticks=t,
            staff=r["staff"],
            workerTicks=t * r["staff"],
            minimum=r["minimum"],
            inputVolume=total(r["inputs"], m.vol),
            outputVolume=q * m.vol[k],
            capacity=r["capacity"],
            q=q,
            **costs,
            **cap,
            working=work,
            minimumCash=cap["fixed"] + spend,
            capital=capital,
            expansionCash=cap["secondLine"] + cap["modernization"] + work if cap["slots"] > 1 else None,
            storageCharge=0,
            occupation=shadow,
            rate=rate,
            price=price[k],
            breakEven=floor,
            minSold=up(gross_for(spend + 1, rate), price[k]),
            gross=money,
            tax=duty,
            profit=profit,
            unitProfit=profit / q,
            exportProfit=x,
            perMinute=per,
            exportMinute=x * 60 * u / (10000 * t),
            target=target,
            gap=per - target,
            capitalAdjusted=(profit - shadow) * 60 * u / (10000 * t),
            returnPct=pct(profit, spend),
            roc1000=pct(profit * cycle_count, capital),
            paybackTicks=payback(cap["fixed"], profit * cycle_count, 1000),
            capacity1000=(1000 // t) * q,
            necessary1000=up(round(1000 * target * 100), 60 * profit) * q if profit > 0 else None,
            design1000=cycle_count * q,
            posted114Per1000=pub[k] / 18,
            ownerDispatch1000=owner,
            perOwnerMinute=profit * cycle_count * 60 / (100 * owner) if owner else None,
            constraint="storage"
            if max(total(r["inputs"], m.vol), q * m.vol[k]) > r["capacity"]
            else "owner"
            if owner > 1000
            else "margin"
            if profit <= 0
            else "market"
            if pub[k] < 18 * cycle_count * q
            else "staff/inputs",
        )


def sources(m, r, mode, count=12):
    """Целые лоты и общий склад промежуточного выпуска. Линии одной отрасли используют одну смену."""
    p = m.price
    cfg = m.cfg
    leg = cfg["logistics"]["legWalk"]
    stock, work, levels, haul, buys, gathered = map(lambda _: Counter(), range(6))
    direct, opportunity, hand, extraction_time = 0, 0, 0, 0
    plants = {}
    best = {}
    for y in m.base:
        if (
            y["item"] not in best
            or sum(m.cost(y, p).values()) * best[y["item"]]["q"]
            < sum(m.cost(best[y["item"]], p).values()) * y["q"]
        ):
            best[y["item"]] = y

    def make(x, n):
        nonlocal direct, opportunity, hand, extraction_time
        s = x["industry"]
        work[s] += x["ticks"] * n
        costs = m.cost(x, p)
        direct += (
            n * (costs["energy"] + costs["service"]) + payroll(x["staff"], x["ticks"] * n, m.src["wage"])[0]
        )
        levels[s] = max(levels[s], x["level"])
        plants[s] = max(plants.get(s, x), x, key=lambda a: a["version"])
        for k, units in x["inputs"].items():
            q = units * n
            if mode == "integrated" and k in best:
                y = best[k]
                cycles = up(max(0, q - stock[k]), y["q"])
                if cycles:
                    make(y, cycles)
                stock[k] += cycles * y["q"] - q
                if s != y["industry"]:
                    haul[k, "local"] += q
                continue
            raw = k in m.resources
            use_own = raw and mode in ("own", "integrated")
            if raw:
                travel = trip(q, m.vol[k], int(m.resources[k]["walk"]))[2] + 2 * q
                if mode == "mixed":
                    use_own = travel * cfg["Xminor"] < 60 * p[k] * q
            if use_own:
                hand += travel
                extraction_time += travel
                gathered[k] += q
                opportunity += q * m.bid[k] * 95 // 100
            else:
                port = mode == "import" or k in cfg["importOnly"]
                direct += q * (m.ask if port else p)[k]
                buys[k] += q
                haul[k, "port" if port else "local"] += q

    make(r, count)
    q = r["q"] * count
    item = r["item"]
    haul[item, "out"] += q
    freight = 0
    for (k, key), qty in haul.items():
        v = m.vol[k]
        if mode == "specialist":
            freight += qty * v * cfg["logistics"]["feeMinorPerVolume"]
            hand += up(qty * v, 100) * cfg["logistics"]["dispatch"]
        else:
            hand += trip(qty, v, dict(out=14, local=leg, port=29)[key])[2]
    duration = max(hand, max(work.values()))
    cap = sum(fixed(m, dict(x, level=levels[s]), p)["fixed"] for s, x in plants.items())
    cap += 3000 if mode != "specialist" else 0
    gross = q * p[item]
    rate = 5 if item in cfg["basket"] else 1
    margin = gross - tax(gross, rate)[0] - direct - freight
    alt = up(hand * cfg["Xminor"], 60)
    # Вменяется лучшая из двух альтернатив времени на добычу и экспорта тех же ресурсов, не обе.
    return dict(
        id=r["id"],
        mode=mode,
        cycles=count,
        soldIfCleared=q,
        work=dict(work),
        personal=hand,
        elapsed=duration,
        inventory={k: v for k, v in stock.items() if v},
        purchased=dict(buys),
        harvest=dict(gathered),
        foregoneExport=opportunity,
        direct=direct,
        freight=freight,
        capital=cap,
        firstSeriesCash=direct + freight + cap,
        cashProfit=margin,
        ownerShadow=alt,
        afterTime=margin - alt,
        afterBestAlternative=margin
        - max(alt, opportunity + up((hand - extraction_time) * cfg["Xminor"], 60)),
        perWorldMinute=margin * 60 / (100 * duration),
        perPersonalMinute=margin * 60 / (100 * hand) if hand else None,
        payback=payback(cap, margin, duration),
        bottleneck="owner" if hand >= max(work.values()) else max(work, key=work.get),
    )


def intervals(m, unit):
    # Один продавец и один покупатель. Поставка до ворот, покупатель оплачивает ожидание.
    best = {}
    for x in unit:
        if x["version"] != 1:
            continue
        cash = sum(x[k] for k in ("material", "payroll", "energy", "service", "packing"))
        k = x["item"]
        best[k] = min(best.get(k, 10**9), up(cash, x["q"]))
    cfg = m.cfg
    for r in m.new:
        for use, material in [("recipe", r["inputs"]), ("maintenance", parts(r["level"], cfg))]:
            for k, n in material.items():
                v = m.vol[k]
                cost = m.cost(r, m.price)
                normal = sum(cost.values()) + sum(
                    (m.ask[j] - m.price[j]) * a for j, a in r["inputs"].items() if j in cfg["importOnly"]
                )
                surplus = (
                    r["q"] * m.price[r["item"]] * (95 if r["item"] in cfg["basket"] else 99) // 100 - normal
                )
                if use == "maintenance":
                    surplus *= cfg["service"]["interval"] // r["ticks"]

                def quote(cycles):
                    q = n * cycles
                    ownTicks = None
                    if k in m.resources:
                        ownTicks = q * 2 + trip(q, v, int(m.resources[k]["walk"]))[2]
                    ownCost = up(ownTicks * cfg["Xminor"], 60) if ownTicks else None
                    rawCost = up((2 * q + 2 * up(q * v, 10)) * cfg["Xminor"], 60)
                    sellerCost = best[k] * q if k in best else rawCost if ownTicks else None
                    delivered = up(trip(q, v, cfg["logistics"]["legWalk"])[2] * cfg["Xminor"], 60)
                    exp = max(0, q * m.bid[k] * 95 // 100 - up(trip(q, v, 29)[2] * cfg["Xminor"], 60))
                    wait = up(cfg["logistics"]["wait"] * cfg["Xminor"], 60)
                    imported = q * m.ask[k] + up(trip(q, v, 29)[2] * cfg["Xminor"], 60)
                    ownProduction = (
                        (
                            best[k] * q
                            + up(
                                cfg["targetMinor"][m.category[k]]
                                * min(up(q, y["q"]) * y["ticks"] for y in m.base if y["item"] == k),
                                60,
                            )
                        )
                        if k in best
                        else None
                    )
                    need = (
                        up(gross_for(max(sellerCost, exp) + delivered + 1, 1, 99), q)
                        if sellerCost is not None
                        else None
                    )
                    room = (surplus + m.price[k] * n) * cycles
                    ceiling = min([imported, room] + [x for x in (ownCost, ownProduction) if x is not None])
                    high = (ceiling - wait - 1) // q
                    ok = need is not None and need <= high
                    mid = (need + high) // 2 if ok else None
                    return dict(
                        id=r["id"],
                        item=k,
                        use=use,
                        repeated=int(cycles > 1),
                        q=q,
                        production=sellerCost,
                        exportNet=exp,
                        substituteImport=imported,
                        substituteHarvest=ownCost,
                        substituteMake=ownProduction,
                        room=room,
                        wait=wait,
                        delivery=delivered,
                        low=need,
                        high=high,
                        viable=int(ok),
                        price=mid,
                        rate=1,
                        sellerGain=(mid * q * 99 // 100 - max(exp, sellerCost) - delivered) if ok else None,
                        buyerGain=ceiling - wait - mid * q if ok else None,
                    )

                minimum = next((x * n for x in range(1, 31) if quote(x)["viable"]), None)
                for repeats in (1, 12):
                    yield dict(**quote(repeats), minLotWithin30=minimum)


def graph(m, dest):
    edges = []
    for r in m.base:
        for role, materials in [("process", r["inputs"]), ("service", parts(r["level"], m.cfg))]:
            for k, v in materials.items():
                edges.append(dict(source=k, target=r["item"], recipe=r["id"], role=role, units=v))
    write(dest / "graph.csv", edges)
    reach = {k: set() for k in m.vol}
    for x in edges:
        reach[x["source"]].add(x["target"])
    for k in reach:
        for other in reach:
            if k in reach[other]:
                reach[other].update(reach[k])
    write(
        dest / "nodes.csv",
        [
            dict(
                item=k,
                suppliers=sorted({r["industry"] for r in m.base if r["item"] == k}),
                direct=len({x["target"] for x in edges if x["source"] == k}),
                reachable=len(reach[k]),
                cycle=sorted(a for a in reach[k] if k in reach[a]),
            )
            for k in sorted(reach)
        ],
    )


def run(m, dest):
    rows = list(unit_rows(m))
    write(dest / "chains115.csv", rows)
    write(dest / "chains114.csv", unit_rows(m, True))
    write(
        dest / "sources.csv",
        (
            sources(m, r, mode)
            for r in m.new
            for mode in ("own", "local", "import", "mixed", "integrated", "specialist")
        ),
    )
    write(dest / "trade.csv", intervals(m, rows))
    graph(m, dest)

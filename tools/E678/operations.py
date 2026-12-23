"""Дискретные проверки коротких операций и дальние прогнозы при явном спросе."""

from itertools import product
from catalog import payroll, up, total, parts, write, Model, DATA, goods
from chains import payback, pct, trip, tax, gross_for, unit_rows


def contract(t, carry=0):
    # Начисляем по целым минутам. Вложение времени и перемещение не перекрываются.
    if t < 60 or t % 60:
        raise ValueError("Нужны целые минуты")
    gross = gross_for(t * 1000 // 60, 5, carry)
    duty, rem = tax(gross, 5, carry)
    return gross, duty, gross - duty, rem


def municipal(m):
    for walk, duration in product((0, 10, 20, 40), (60, 120, 180, 240, 300, 600, 900)):
        gross, fee, net, rem = contract(duration)
        count = 6000 // (duration + 2 * walk)
        carry = 0
        levies = reimb = 0
        for _ in range(count):
            g, f, _, carry = contract(duration, carry)
            reimb += g
            levies += f
        yield dict(
            roundTrip=walk * 2,
            ticks=duration,
            gross=gross,
            tax=fee,
            net=net,
            perMinute=net * 60 / 100 / (duration + walk * 2),
            count=count,
            tenOwnersInflow=10 * reimb,
            tenOwnersTreasury=10 * levies,
            tenOwnersCash=10 * count * net,
        )


def extraction(m):
    for k, row in m.resources.items():
        v = m.vol[k]
        legs = int(row["walk"])
        for rig in m.src["rigs"]:
            if k not in goods(rig["levels"][0]["outputByResource"]):
                continue
            for tier, mode in [
                (0, "hand"),
                (0, "cart"),
                (1, "rigCart"),
                (1, "rigTruck"),
                (2, "rigCart"),
                (2, "rigTruck"),
            ]:
                automatic = mode == "rigTruck"
                if automatic and not row["truck"]:
                    yield dict(item=k, mode=mode, tier=tier, status="noMeasuredRoute")
                    continue
                x = rig["levels"][tier - 1] if tier else None
                n = goods(x["outputByResource"])[k] if x else 1
                cap = 100 if automatic else 20 if mode == "hand" else 50
                chunk = cap // v
                h = int(row["truck"]) if automatic else legs
                rights = int(row["rights"]) if x else 0
                vehicle = 35000 if automatic else 3000 if cap == 50 else 0
                asset = rights + vehicle + (x["priceMinor"] if x else 0)
                for priceKind, price in [("local", m.price[k]), ("export", m.bid[k])]:
                    for horizon in (1000, 5000, 10000, 25000):
                        site = next(y for y in m.src["nodes"] if y[0] == k and y[1] == (not bool(tier)))
                        limit = site[2] + horizon // site[4] * site[3]
                        # Расчёт с верхним пределом по фактическому пополнению одного участка.
                        leg = h + (12 if automatic else 29) if priceKind == "export" else h
                        fixedTicks = 60 if x else 0
                        trips, work, travel = trip(chunk, v, leg, cap, 25 if automatic else 10)
                        block = travel + (0 if x else 2 * chunk)
                        top = max(0, (horizon - fixedTicks) // block) * chunk
                        top = min(top, limit)
                        if x:
                            top = min(top, ((horizon - fixedTicks) // x["cycleTicks"]) * n)
                        q = top // n * n
                        trips, handling, travel = trip(q, v, leg, cap, 25 if automatic else 10)
                        machine = q // n * x["cycleTicks"] if x else 0
                        crew = x["minimumCrew"] if x else 0
                        wage = crew * machine * (x["wageMinor"] if x else 0)
                        dist = (
                            trips * 2 * (int(row["cells"]) + (17 if priceKind == "export" else 0))
                            if automatic
                            else 0
                        )
                        drivers = 5 * travel if automatic else 0
                        personal = fixedTicks + (trips * 5 if automatic else travel) + (0 if x else 2 * q)
                        gross = price * q
                        due = tax(gross, 5 if priceKind == "export" else 1)[0]
                        maintenance = (dist // 500 + machine // 1000) * (
                            m.price["lubricant"] + m.price["spare"]
                        )
                        op = gross - due - wage - drivers - dist - maintenance
                        assert max(personal, machine + fixedTicks, travel) <= horizon and q <= limit
                        yield dict(
                            item=k,
                            mode=mode,
                            tier=tier,
                            status="conditional",
                            channel=priceKind,
                            horizon=horizon,
                            units=q,
                            limit=limit,
                            volume=v,
                            routeLeg=leg,
                            capacity=cap,
                            handling=handling,
                            trips=trips,
                            travel=travel,
                            owner=personal,
                            machineTicks=machine,
                            workers=crew + int(automatic),
                            rig=x["priceMinor"] if x else 0,
                            rights=rights,
                            vehicle=vehicle,
                            capital=asset,
                            working=wage + drivers + dist + maintenance,
                            driver=drivers,
                            road=dist,
                            maintenance=maintenance,
                            payroll=wage,
                            gross=gross,
                            tax=due,
                            profit=op,
                            afterPurchase=op - asset,
                            existing=op,
                            afterTime=op - up(personal * 1000, 60),
                            worldMinute=op * 60 / 100 / horizon,
                            ownerMinute=op * 60 / 100 / personal if personal else None,
                            unitProfit=op / q if q else None,
                            payback=payback(asset, op, horizon),
                            breakEven=up(gross_for(gross - due - op, 5 if priceKind == "export" else 1), q)
                            if q
                            else None,
                            usedPct=pct(q * v, trips * cap),
                            bottleneck="deposit" if limit <= q + n else "transport/time",
                        )


def forecasts(m):
    # Одни и те же постоянные цены во всех горизонтах. Остатки не считаются выручкой.
    charges = m.cfg["finance"]
    for r, x in zip(m.new, unit_rows(m)):
        for established in (False, True):
            for soldPct in (40, 70, 100):
                for horizon in (100, 300, 1000, 5000, 10000, 25000):
                    sunk = x["fixed"] if established else 0
                    extra = x["fixed"] - sunk
                    lag = 0 if established else x["commission"]
                    made = max(0, horizon - lag) * m.cfg["designLoad"] // (100 * r["ticks"])
                    # После сигнала о слабом спросе держим не более двух нераспроданных партий.
                    sold = made * soldPct // 100
                    made = min(made, sold + 2)
                    spent = x["gross"] - x["tax"] - x["profit"]
                    opening = extra + x["working"]
                    duty = tax(x["gross"] * sold, x["rate"])[0]
                    cash = x["gross"] * sold - duty - spent * made
                    unplaced = made - sold
                    residual = (
                        (x["fixed"] * charges["salvagePct"] // 100) * max(0, 100000 - horizon) // 100000
                    )
                    resale = min(spent, m.bid[x["item"]] * r["q"] * 95 // 100)
                    stock = unplaced * resale * charges["stockHaircutPct"] // 100
                    rent = up(sunk * horizon * charges["holdingBpPer1000"], 10000000)
                    real = cash - extra + residual + stock - sunk * charges["salvagePct"] // 100 - rent
                    yield dict(
                        id=x["id"],
                        installed=int(established),
                        clearPct=soldPct,
                        ticks=horizon,
                        lag=lag,
                        capex=extra,
                        sunk=sunk,
                        funding=opening,
                        cycles=made,
                        sold=sold,
                        unplaced=unplaced,
                        realized=x["gross"] * sold - duty - spent * sold,
                        cash=cash - extra,
                        stockBid=stock,
                        residual=residual,
                        opportunity=rent,
                        capitalDelta=real,
                        Xminutes=real / 1000,
                        municipalAlternative=horizon // 180 * 3000,
                        liquidityAfter=opening + cash - extra,
                        liquidationZero=cash - extra - rent,
                    )


def service(m, dest):
    stock = []
    for level, u, h in product(range(1, 6), (0, 40, 60, 70, 100), (1000, 3000, 5000, 10000)):
        bundle = parts(level, m.cfg)
        c = m.cfg["service"]
        required = {
            k: up(v * h * (u * 1000 + (100 - u) * c["idlePermille"]), c["interval"] * 100000)
            for k, v in bundle.items()
        }
        volume = total(required, m.vol)
        capacity = next(
            x["capacity"] for x in m.src["construction"] if x["level"] == level and x["industry"] == "food"
        )
        reserve = total(required, m.price)
        trips = up(volume, 50)
        transport = trips * 2 * 20 + 2 * up(volume, 10)
        stock.append(
            dict(
                level=level,
                load=u,
                horizon=h,
                units=required,
                volume=volume,
                bay=48,
                input=capacity,
                fitsBay=int(volume <= 48),
                inputFree=capacity - max(0, volume - 48),
                cash=reserve,
                tripsFloor=trips,
                ownerLower=transport,
                carry=up(reserve * h, 200000),
                cost1000=1000 * (up(transport * 1000, 60) + up(reserve * h, 200000)) / h,
            )
        )
    write(dest / "maintenance.csv", stock)
    loss = []
    for r in m.base:
        for fromPct, prod, scrap in m.cfg["service"]["bands"]:
            t = up(100 * r["ticks"], prod)
            cycles = 1000 // t
            use = {k: n * cycles * (100 + scrap) // 100 for k, n in r["inputs"].items()}
            carry = {k: n * cycles * scrap % 100 for k, n in r["inputs"].items()}
            costs = m.cost(r, m.price)
            cost = (
                total(use, m.price)
                + payroll(r["staff"], cycles * t)[0]
                + cycles * (r["energy"] + costs["freight"])
            )
            sale = cycles * r["q"] * m.price[r["item"]]
            profit = sale - tax(sale, 5)[0] - cost
            loss.append(
                dict(
                    id=r["id"],
                    wear=fromPct,
                    efficiency=prod,
                    scrap=scrap,
                    duration=t,
                    cycles=cycles,
                    inputs=use,
                    carry=carry,
                    profitBeforeRepair=profit,
                    repairReserve=2 * total(parts(r["level"], m.cfg), m.price),
                )
            )
    write(dest / "wear.csv", loss)


def packed_volume(q, packed, v, saving):
    if not 0 <= packed <= q:
        raise ValueError("Повторная упаковка")
    return v * (100 * q - saving * packed)


def packaging(m):
    # Сотые объёма суммируются до сравнения с вместимостью.
    for k, per in m.cfg["pack"]["perBox"].items():
        v = m.vol[k]
        for saving, cap in product((25, 33, 40, 50), (20, 50, 100, 240, 1000)):
            auto = cap == 100
            handling = 25 if auto else 10
            leg = 10 if auto else 20
            for q in sorted({1, per, cap // v + 1, 2 * cap // v, 5 * per}):
                before, draw, t1 = trip(q, v, leg, cap, handling)
                after, pack, t2 = trip(q, v * (100 - saving), leg, 100 * cap, 100 * handling)
                boxes = up(q, per)
                price = m.price["box"]
                rate = 300 if auto else 1000
                savingTrips = before - after
                dist = 2 * 12 * savingTrips if auto else 0
                value = (t1 - t2) * rate // 60 + dist
                threshold = max(0, (price * boxes - dist) * 60 // rate + 1 - draw + pack)
                minimum = (
                    up(threshold, 2 * savingTrips) if savingTrips else (0 if value > price * boxes else None)
                )

                def gain(n):
                    t = (
                        trip(n, v, leg, cap, handling)[2]
                        - trip(n, v * (100 - saving), leg, 100 * cap, 100 * handling)[2]
                    )
                    d = (up(n, cap // v) - up(n, 100 * cap // (v * (100 - saving)))) * 24 if auto else 0
                    return t * rate // 60 + d - price * up(n, per)

                first = next((x for x in range(1, 301) if gain(x) > 0), None)
                yield dict(
                    item=k,
                    perBox=per,
                    saving=saving,
                    capacity=cap,
                    mode="truck" if auto else "cart" if cap == 50 else "hand" if cap == 20 else "storage",
                    plain=cap // v,
                    packed=100 * cap // (v * (100 - saving)),
                    q=q,
                    boxes=boxes,
                    cost=price * boxes,
                    freedHundredths=q * v * saving,
                    remainingIfOneOpen=packed_volume(q, max(0, q - per), v, saving),
                    tripsSaved=savingTrips,
                    ticksSaved=t1 - t2,
                    shadowValue=value,
                    maxBoxPrice=value // boxes,
                    gain=value - price * boxes,
                    minLeg=minimum,
                    minLotWithin300=first,
                )


def logistics(m):
    service = m.price["spare"] + m.price["lubricant"]
    for model in m.src["fleet"]:
        if model.get("equipmentTypeId") or model["materialsOnly"]:
            continue
        for name, cells, leg, cargo, reply, allowed in [
            ("grain", 21, 16, {"grain": 100}, {}, "G4 analogue"),
            ("twoSites", 40, 29, {"grain": 100, "beet": 50}, {}, "future"),
            ("toPlant", 21, 16, {"grain": 160}, {}, "own endpoints"),
            ("toShop", 8, 9, {"bread": 240}, {}, "own endpoints"),
            ("mixed", 14, 10, {"bread": 80, "cheese": 20}, {}, "future"),
            ("return", 14, 10, {"flour": 50}, {"bread": 100}, "future"),
            ("contract", 17, 12, {"steel": 24}, {}, "conditional"),
        ]:
            capacity = model["capacityVolume"]
            handling = model["handlingMax"]
            size = total(cargo, m.vol)
            back = total(reply, m.vol)
            trips = max(up(size, capacity), up(back, capacity))
            t = up(leg * 60, model["speed"])
            load = 2 * (up(size, handling) + up(back, handling))
            duration = trips * 2 * t + load
            distance = 2 * cells * trips
            cost = 5 * duration + distance + up(distance * service, 500)
            hand = sum(trip(q, m.vol[k], up(cells * 5, 3))[2] for k, q in (cargo | reply).items())
            yield dict(
                model=model["id"],
                route=name,
                support=allowed,
                price=model["priceMinor"],
                capacity=capacity,
                cells=cells,
                speed=model["speed"],
                leg=t,
                handlingRate=handling,
                loadTicksFloor=load,
                out=cargo,
                back=reply,
                trips=trips,
                ticks=duration,
                truckCount=up(duration, 1000),
                drivers=up(duration, 1000),
                payroll=duration * 5,
                road=distance,
                maintenance=up(distance * service, 500),
                total=cost,
                free=1000 * up(duration, 1000) - duration,
                loadPct=pct(size + back, 2 * trips * capacity),
                handTicks=hand,
                dispatch=5 * trips,
                saved=hand - 5 * trips,
                shadowOnly=(hand - 5 * trips) * 1000 // 60,
                extraRevenueFor5000=cost + up(model["priceMinor"], 5),
            )


def run(m, dest):
    for name, rows in [
        ("municipal", municipal(m)),
        ("raw", extraction(m)),
        ("investments", forecasts(m)),
        ("packaging", packaging(m)),
        ("transport", logistics(m)),
    ]:
        write(dest / (name + ".csv"), rows)
    service(m, dest)


if __name__ == "__main__":
    run(Model(), DATA)

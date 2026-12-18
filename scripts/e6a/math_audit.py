"""E6.A. Статические ограничения Real Economy 1.8. Не выполняет игровых тиков."""
import argparse
import csv
import hashlib
import heapq
import json
from fractions import Fraction as F
from math import ceil
from pathlib import Path
from statistics import median

ROOT = Path(__file__).resolve().parents[2]
START = ("saw_planks", "mill_flour", "crush_stone", "make_cheese")
PARTS = ("plank", "steel", "lubricant", "spare")
PER_BOX = {"bread": 50, "cheese": 20, "curd": 20, "cream": 20, "pastry": 20,
           "glass": 20, "spare": 10, "chip": 10, "board": 5, "controller": 5, "electronics": 5}


def write(out, name, rows):
    rows = list(rows)
    with (out / f"math-{name}.csv").open("w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=rows[0], lineterminator="\n")
        writer.writeheader()
        for row in rows:
            writer.writerow({k: round(float(v), 5) if isinstance(v, F) else v for k, v in row.items()})
    print(name, len(rows))


def productivity(n, full, minimum):
    if n < minimum:
        return 0
    if n >= full:
        return 100
    share = 100 * n
    if share <= 20 * full:
        return max(1, share // (2 * full))
    if share <= 40 * full:
        return share // full - 10
    if share <= 80 * full:
        return 5 * share // (4 * full) - 20
    return share // full


def group(item):
    if item in "wood milk grain beet stone sand iron_ore copper_ore bauxite quartz coal oil limestone".split():
        return "raw"
    if item in "plank gravel glass concrete asphalt window cement bitumen".split():
        return "building"
    if item in "bread curd cheese cream pastry sugar flour".split():
        return "food"
    if item in "copper wire steel steel_sheet beam aluminum".split():
        return "metal"
    if item in "chip board controller electronics".split():
        return "tech"
    return "parts"


class Audit:
    def __init__(self, world):
        self.w = world
        self.rules = world["rules"]
        self.ind = self.rules["industry"]
        self.supply = self.rules["enterpriseSupply"]
        self.recipes = {a["id"]: a for a in world["recipes"]}
        self.prices = {a["id"]: a["basePriceMinor"] for a in world["items"]}
        self.vol = {a["id"]: a["unitVolume"] for a in world["items"]}
        self.resources = {a["itemId"]: a for a in world["resources"]}
        self.trade = self.rules["productionContent"]["trade"]
        self.imports = {a["itemId"]: a for a in self.rules["productionContent"]["imports"]}
        self.fleet = self.rules["fleet"]
        self.truck = next(a for a in self.fleet["models"] if a["id"] == "sputnik20")
        self.loader = min(self.fleet["baseHandling"], self.truck["handlingMax"])
        self.pack = self.prices["lubricant"] + self.prices["spare"]
        self.tax = F(100 - self.ind["salesTax"], 100)
        self.motion = self.rules["movement"]
        self.speed = self.motion["nominalSpeeds"]
        self.length = F(self.motion["speedDivisor"], self.motion["speedMultiplier"])
        a, b, c = (r["speed"] for r in self.rules["roads"]["stages"])
        self.limits = {"off": self.speed["vehicleOffroad"], "dirt": a,
                       "old": (a + b + 1) // 2, "improved": b, "highway": c}
        self.machines = {(row["itemId"], level["level"]): (level, row["quantity"])
                         for m in world["equipmentTypes"] for level in m["levels"]
                         for row in level["outputByResource"]}
        assert self.ind["automation"] and self.trade["enabled"] and self.ind["packaging"]
        assert self.ind["vehicleUse"] == self.ind["mineUse"] == self.ind["plantUse"] == 100

    def ask(self, item, swing=0):
        price = self.prices[item]
        delta = self.imports[item]["unitPriceMinor"] - price
        markup = ceil(F(delta * self.trade["spreadPercent"], 100))
        return max(price + 1, ceil(F((price + markup) * (100 + swing), 100)))

    def bid(self, item, wave=None):
        price = self.prices[item]
        if wave:
            mult = self.w["capitalDemand"]["priceScaleBasisPoints"]
            for prefix in ("commonPrice", "itemPrice", "noise"):
                mult *= self.rules[prefix + wave + "BasisPoints"]
            price = max(1, price * mult // 10**16)
        gross = max(1, price * self.ind[group(item) + "Buy"] // 100)
        return min(gross, self.ask(item, -self.trade["priceSwingPercent"]) - 1)

    def inputs(self, recipe):
        return {part["itemId"]: part["quantity"] for part in self.recipes[recipe]["inputs"]}

    def machines_table(self):
        for (item, level), (m, amount) in self.machines.items():
            n = m["storageCapacity"] // (amount * self.vol[item])
            ticks = m["cycleTicks"]
            price = m["priceMinor"]
            wear = F(ticks * self.pack, self.ind["machineTicks"])
            cost = (ticks * m["wageMinor"] * m["crewCapacity"] + wear) / amount
            row = dict(item=item, level=level, unitVolume=self.vol[item], cycleUnits=amount,
                       ticks=ticks, workers=m["crewCapacity"], capacity=m["storageCapacity"],
                       unitsAtFull=n * amount, fillTicks=n * ticks, unitsPerTick=F(amount, ticks),
                       upgradeOrBuyMinor=price, unitOpexMinor=cost)
            for k in ("public", "private"):
                site = self.resources[item][k]
                row[k + "PriceMinor"] = site["purchasePriceMinor"]
                row[k + "Stock"] = site["capacity"]
                row[k + "Growth"] = site["regenerationQuantity"]
                row[k + "Period"] = site["regenerationTicks"]
            yield row

    def lines(self):
        def materials(costs):
            return sum(c["quantity"] * self.prices[c["itemId"]] for c in costs)

        ws = self.rules["workshops"]
        content = self.rules["productionContent"]
        buildings = {b["id"]: b for b in self.w["buildingTypes"]}
        industries = {p["recipeId"]: i["id"] for i in self.rules["development"]["industries"]
                      for p in i["products"]}
        for version in content["versions"]:
            key, level, v = (version[k] for k in ("recipeId", "technologyLevel", "version"))
            r = self.recipes[key]
            levels = buildings[industries[key]]["levels"]
            spec = levels[level - 1]
            assert key in [spec["recipeId"], *spec.get("additionalRecipeIds", [])]
            capex = self.w["plotPriceMinor"] * 6 + sum(
                c["priceMinor"] + materials(c["materials"]) for c in levels[:level])
            capex += sum(c["priceMinor"] + materials(c["materials"])
                         for c in content["modernizations"] if c["version"] <= v)
            percent = ws["cyclePercent"]
            rate100 = (spec["wageMinor"] * 10000 + percent // 2) // percent
            staff, low = r["requiredStaff"], r["minimumStaff"]
            half = max(low, (staff + 1) // 2)
            t = r["fullStaffTicks"]
            assert t == (r["baseFullStaffTicks"] * percent + 50) // 100
            ingredients = self.inputs(key)
            output, q = r["outputItem"], r["outputQuantity"]
            vin = sum(n * self.vol[i] for i, n in ingredients.items())
            vout = q * self.vol[output]
            rate = lambda n: productivity(n, staff, low)
            wage = F(staff * t * rate100, 100)
            energy = r["energyPerBatchMinor"]
            service = sum(self.prices[k] * max(0, level - i) for i, k in enumerate(PARTS))
            upkeep = F(service * 180 * t, 100000)
            boxes = F(q * self.prices["box"], PER_BOX[output]) if level >= 2 and output in PER_BOX else 0
            net = self.tax * q * self.bid(output)
            base = sum(self.prices[i] * n for i, n in ingredients.items())
            shadow = sum(self.bid(i) * n for i, n in ingredients.items()) * self.tax
            imported = sum(self.ask(i) * n for i, n in ingredients.items())
            common = wage + energy + upkeep + boxes
            row = dict(recipe=key, industry=industries[key], version=v, minLevel=level, cycle=t,
                       minStaff=low, fullStaff=staff, minPct=rate(low), minCycle=ceil(F(t * 100, rate(low))),
                       halfStaff=half, halfPct=rate(half), halfCycle=ceil(F(t * 100, rate(half))),
                       inputs="+".join(f"{i}*{n}" for i, n in ingredients.items()), product=output,
                       quantity=q, volumeIn=vin, volumeOut=vout, capIn=spec["inputCapacity"],
                       capOut=spec["outputCapacity"], inTicks=t * (spec["inputCapacity"] // vin),
                       outTicks=t * (spec["outputCapacity"] // vout))
            for horizon in (100, 1000):
                starts = ceil(F(horizon, t))
                row[f"starts{horizon}"] = starts
                row[f"inVolume{horizon}"] = vin * starts
                row[f"unitsOut{horizon}"] = q * (horizon // t)
            row.update(capexMinor=capex, wagePer100=rate100, wagesMinor=wage, energyMinor=energy,
                       upkeepMinor=upkeep, boxesMinor=boxes, rawBaseMinor=base, rawExportNetMinor=shadow,
                       rawImportMinor=imported, bidLow=self.bid(output, "Minimum"), bid=self.bid(output),
                       bidHigh=self.bid(output, "Maximum"), netMinor=net, marginBaseMinor=net - common - base,
                       marginAlternativeMinor=net - common - shadow, marginImportMinor=net - common - imported,
                       breakEvenUnitMinor=ceil((base + common) / (self.tax * q)))
            yield row

    def routes(self):
        # Одинаковая геометрия туда и обратно. Считаем лимит при полной загрузке.
        capacity = self.truck["capacityVolume"]
        handling = 2 * ceil(F(capacity, self.loader))
        wage = self.w["logistics"]["wageMinor"]
        toll = self.rules["billing"]
        for cells in (5, 15, 30, 60, 100):
            for surface, limit in self.limits.items():
                foot = self.speed["runningOffroad" if surface == "off" else "runningRoad"]
                walking = ceil(cells * self.length / foot)
                travel = ceil(cells * self.length / min(limit, self.truck["speed"]))
                turn = 2 * travel + handling
                walk_turn = 2 * walking + handling
                fee = {"off": 0, "dirt": 1, "old": 1, "improved": 2, "highway": 3}[surface]
                toll_minor = F(2 * cells * toll["lightIncrementMinor"] * fee *
                               toll["classFactors"][self.truck["id"]], 10000)
                wear = F(2 * cells * self.pack, self.ind["truckDistance"])
                estimate = F(2 * travel * self.pack, self.ind["truckDistance"])
                row = dict(cells=cells, surface=surface, nominal=limit, walkLeg=walking,
                           truckLeg=travel, handling=handling, truckCycle=turn, walkBasedCycle=walk_turn,
                           capacity=capacity, maxVolumePerTick=F(capacity, turn),
                           wagesMinor=wage * turn, roadMinor=toll_minor, upkeepMinor=wear,
                           ticksAsCellsMinor=estimate, tripOpexMinor=wage * turn + toll_minor + wear)
                for key in START:
                    t = self.recipes[key]["fullStaffTicks"]
                    vin = sum(self.vol[i] * n for i, n in self.inputs(key).items())
                    usage = F(capacity * t, turn * vin)
                    row[key + "Pct"] = 100 * min(1, usage)
                    row[key + "Cars80"] = ceil(F(4, 5) / usage)
                yield row

    def starters(self, lines):
        costs = {row["item"]: row for row in self.machines_table() if row["level"] == 1}
        for key in START:
            r = self.recipes[key]
            data = lines[key]
            (item, n), = self.inputs(key).items()
            t, q = r["fullStaffTicks"], r["outputQuantity"]
            site = self.resources[item]["private"]
            machine = costs[item]
            regen = F(site["regenerationQuantity"], site["regenerationTicks"])
            consumed = F(n, t)
            cap = site["capacity"] + 7000 // site["regenerationTicks"] * site["regenerationQuantity"]
            cost = machine["unitOpexMinor"] * n
            row = dict(recipe=key, inputPerTick=consumed, outputPerTick=F(q, t),
                       manualPct=100 * min(1, F(1, self.w["harvestTicksPerUnit"]) / consumed),
                       privatePct=100 * min(1, regen / consumed), units7000=cap,
                       private7000Pct=100 * min(1, F(cap, 7000) / consumed),
                       extractPct=100 * min(1, machine["unitsPerTick"] / consumed),
                       machineSiteMinor=machine["upgradeOrBuyMinor"] + machine["privatePriceMinor"],
                       extractionMinor=cost,
                       ownMarginMinor=data["marginBaseMinor"] + data["rawBaseMinor"] - cost)
            for pct in (35, 40, 50, 60, 80, 100):
                row[f"sites{pct}"] = ceil(consumed * pct / (100 * regen))
                row[f"salesPer60At{pct}"] = F(q * 60 * pct, t * 100)
            yield row

    def comparisons(self, lines):
        # Условные стационарные потоки. Те же готовые машина, цех и тележка,
        # сбыт вручную по отдельному плечу 15 клеток. Только подвоз меняется.
        sources = {r["recipe"]: r for r in self.starters(lines)}
        cart = self.supply["cartCapacity"]
        physical = self.w["rules"]["handling"]["personalVolumePerTick"]
        terminal = ceil(15 * self.length / self.speed["runningRoad"])
        for route in self.routes():
            if route["surface"] != "dirt":
                continue
            for key in START:
                data, source = lines[key], sources[key]
                (item, n), = self.inputs(key).items()
                q, t = data["quantity"], data["cycle"]
                per_cart = cart // self.vol[item]
                per_export = cart // self.vol[data["product"]]
                ship = 2 * terminal + self.w["tradeWindowTicks"] + ceil(F(per_export * self.vol[data["product"]], physical))
                export = F(ship * q, per_export)
                handle = ceil(F(per_cart * self.vol[item], physical))
                haul = F((2 * route["walkLeg"] + 2 * handle) * n, per_cart)
                road = F(route["truckCycle"] * data["volumeIn"], route["capacity"])
                unit_cost = F(route["tripOpexMinor"] * data["volumeIn"], route["capacity"])
                # Длительная работа на единственной клетке после исчерпания исходного запаса.
                supply = F(t * 100) / source["privatePct"]
                cash = source["ownMarginMinor"]
                # Постоянная часть обслуживания 20% начисляется и между партиями.
                fixed = F(self.prices["plank"] * 20, 100000)

                def annual(interval, costs):
                    return (cash - costs - max(0, interval - t) * fixed) * 1000 / interval

                hand = max(F(t), supply, haul + export)
                motor = max(F(t), supply, road, export)
                delta = annual(motor, unit_cost) - annual(hand, 0)
                payback = ceil(1000 * self.truck["priceMinor"] / delta) if delta > 0 else None
                yield dict(recipe=key, cells=route["cells"], saleCells=15, saleTicks=export,
                           cartTicks=haul, truckTicks=road, supplyTicks=supply,
                           cartPct=100 * t / hand, truckPct=100 * t / motor,
                           truckCostPerBatchMinor=unit_cost, cartOp1000Minor=annual(hand, 0),
                           truckOp1000Minor=annual(motor, unit_cost), incremental1000Minor=delta,
                           truckPaybackTicks=payback,
                           cartOwner1000=1000 * (export + haul) / hand, truckOwner1000=1000 * export / motor)

    def fleet_bounds(self):
        # Лучший разовый объём зерна при одном погрузочном действии и одном разгрузочном.
        level = self.machines[("grain", 1)][0]
        warehouse = next(b for b in self.w["buildingTypes"] if b["id"] == "food")["levels"][0]
        volume = self.vol["grain"]
        per_tick = F(self.inputs("mill_flour")["grain"] * volume, self.recipes["mill_flour"]["fullStaffTicks"])
        for surface in ("off", "dirt", "old"):
            for model in self.fleet["models"]:
                if model.get("equipmentTypeId") or model["materialsOnly"]:
                    continue
                cap = min(model["capacityVolume"], level["storageCapacity"], warehouse["inputCapacity"])
                limit = min(model["speed"], self.limits[surface])
                leg = ceil(100 * self.length / limit)
                for power in sorted({min(model["handlingMax"], self.fleet["baseHandling"]), model["handlingMax"]}):
                    def rate(load):
                        return F(load, 2 * leg + 2 * ceil(F(load, power)))

                    best = max(range(volume, cap + 1, volume), key=rate)
                    yield dict(surface=surface, cells=100, model=model["id"], priceMinor=model["priceMinor"],
                               nominalCapacity=model["capacityVolume"], speed=model["speed"], handling=power,
                               legTicks=leg, bestLoad=best, grainVolumePerTick=rate(best),
                               millPct=100 * min(1, rate(best) / per_tick))

    def demand(self):
        # Состав M2 при неизменных стартовых направлениях, по одной линии на владельца.
        mix = dict(saw_planks=2, mill_flour=1, crush_stone=2, make_cheese=1)
        demand = self.w["capitalDemand"]
        basket = demand["allocation"]
        period = demand["periodTicks"]
        nominal = sum(F(period * count * self.recipes[k]["outputQuantity"] *
                        self.prices[self.recipes[k]["outputItem"]], self.recipes[k]["fullStaffTicks"])
                      for k, count in mix.items())
        low = ceil(F(demand["bootstrapBaseBudgetMinor"] * sum(mix.values()), 4))
        high = low * basket["maximumBudgetMultiplier"]
        starter = {self.recipes[k]["outputItem"] for k in mix}
        extra = sum(self.prices[item] for item in starter)
        floor = extra * basket["starterOrderQuantity"]
        raw = sum(self.prices[item] for item in self.resources)
        assert min(self.prices, key=self.prices.get) not in starter
        top = self.rules["demandWeightMaximumBasisPoints"] * len(starter)
        others = self.rules["demandWeightMinimumBasisPoints"] * (len(self.prices) - len(starter))
        for target in (low, high):
            available = target - floor - raw
            production = available * basket["productionBudgetPercent"] // 100
            weighted = (available - production) * top // (top + others)
            bound = floor + production + weighted + extra
            yield dict(map="long-tract-v3", participants=sum(mix.values()), ticks=period,
                       nominalMinor=nominal, targetMinor=target, rawMinor=raw, floorMinor=floor,
                       productionMinor=production, weightedAtMaxProductionMinor=weighted,
                       extraMinor=extra, maxOrdersMinor=bound, maxSustainablePct=100 * bound / nominal)

    def deposits(self, run, name):
        """Сверка натурального баланса разрабатываемой клетки в интервале установки машины."""
        final = load(run, "final-state")
        sites = {pt(n["position"]): n for n in load(run, "physical-state")["resources"]}
        stock = {p: n["capacity"] for p, n in sites.items()}
        events, active = [], {}
        with (run / "events.jsonl").open(encoding="utf-8-sig") as file:
            for line in file:
                event = json.loads(line)
                kind = event["type"]
                if kind not in {"ResourceConsumed", "ResourceRegenerated", "EquipmentPlaced",
                                "EquipmentPacked", "EquipmentCycleCompleted"}:
                    continue
                events.append(event)

        def finish(machine, end):
            part = active.pop(machine)
            p = part.pop("location")
            start = part["start"]
            site = sites[p]
            period = site["regenerationTicks"]
            bound = part["initial"] + (end // period - start // period) * site["regenerationQuantity"]
            assert part["initial"] + part["growth"] - part["consumed"] == stock[p]
            assert part["auto"] <= part["consumed"] <= bound
            key = next(k for k in START if site["itemId"] in self.inputs(k))
            raw = self.inputs(key)[site["itemId"]]
            t = self.recipes[key]["fullStaffTicks"]
            return dict(run=name, item=site["itemId"], x=p[0], z=p[1], public=site["public"],
                        capacity=site["capacity"], grow=site["regenerationQuantity"], period=period,
                        end=end, **part, remaining=stock[p], potential=bound,
                        capturePct=F(100 * part["auto"], bound),
                        maxLinePct=F(100 * bound * t, (end - start + 1) * raw),
                        steadyLinePct=F(100 * site["regenerationQuantity"] * t, period * raw))

        for event in events:
            kind, tick, machine = event["type"], event["tick"], event["entityId"]
            if kind == "EquipmentPacked":
                yield finish(machine, tick - 1)
            elif kind == "EquipmentCycleCompleted":
                active[machine]["auto"] += event["quantity"]
            else:
                p = tuple(map(int, event["reasonCode"].split(",")))
                if kind == "EquipmentPlaced":
                    assert machine not in active
                    active[machine] = dict(machine=machine, actor=event["actorId"]["value"],
                                           location=p, start=tick, initial=stock[p], growth=0, consumed=0, auto=0)
                    continue
                growth = kind == "ResourceRegenerated"
                stock[p] += event["quantity"] if growth else -event["quantity"]
                assert 0 <= stock[p] <= sites[p]["capacity"]
                for part in active.values():
                    if part["location"] == p:
                        part["growth" if growth else "consumed"] += event["quantity"]
        for machine in sorted(active):
            yield finish(machine, final["tick"])
        assert all(n["stock"] == stock[p] for p, n in sites.items())

    def verify_city(self, run):
        """Сверка границ по публикациям M2 без повторного запуска Runner."""
        settings = load(run, "resolved-settings")
        assert settings["economy"]["world"] == self.w and settings["seed"] == 42
        assert sorted(a["industryId"] for a in settings["startingSpecializationRoster"]) == [
            "dairy", "food", "materials", "materials", "woodworking", "woodworking"]
        final = load(run, "final-state")
        assert final["tick"] == 7000
        products = {self.recipes[k]["outputItem"] for k in START}
        low, _ = self.demand()
        orders, quantity = [], {item: 0 for item in products}
        for period in final["capitalDemand"]["periods"]:
            assert period["targetBaseMinor"] == low["targetMinor"]
            amount = 0
            for good in period["goods"]:
                item = good["itemId"]
                if item in products:
                    amount += good["demandQuantity"] * self.prices[item]
                    quantity[item] += good["demandQuantity"]
            assert amount <= low["maxOrdersMinor"]
            orders.append(amount)
        assert len(orders) == 117
        print("M2", len(orders), "orders min/median/max/sum", min(orders), median(orders), max(orders), sum(orders))
        for f in final["flows"]:
            item = f["itemId"]
            if item in products:
                print(item, "orders / produced / exported", quantity[item], f["produced"], f["exported"])

    def geometry(self):
        for name in ("compact-valley-i6c8c", "long-tract-v3"):
            scenario = json.loads((ROOT / "scenarios/vnext" / f"{name}.json").read_text(encoding="utf-8"))
            layout = scenario["layout"]
            roads = {pt(a): self.limits["dirt"] for a in layout["initialCityDirtCells"]}
            if layout.get("mainRoadSurface") == "OldRoad":
                roads.update({pt(a): self.limits["old"] for a in layout["mainRoadCells"]})
            blocked = {pt(a) for a in scenario["blockedCells"]}
            grid = {(x, z) for x in range(scenario["mapWidth"])
                    for z in range(scenario["mapHeight"])} - blocked
            terminal = pt(scenario["capitalDemand"]["terminal"])
            scale = 596700
            duration = {}
            for n in set(self.limits.values()) | set(self.speed.values()):
                duration[n] = ceil(scale * self.length / n)

            def best(start, truck):
                # Оптимистичная нижняя граница. Нет прав на землю, поворотов и очередей.
                dist, queue = {start: 0}, [(0, start)]
                while queue:
                    time, cell = heapq.heappop(queue)
                    if dist[cell] != time:
                        continue
                    for other in neighbors(cell):
                        if other not in grid:
                            continue
                        limit = min(roads.get(cell, 0), roads.get(other, 0))
                        speed = (min(self.truck["speed"], limit or self.speed["vehicleOffroad"]) if truck
                                 else self.speed["runningRoad" if limit else "runningOffroad"])
                        new = time + duration[speed]
                        if other not in dist or new < dist[other]:
                            dist[other] = new
                            heapq.heappush(queue, (new, other))
                return {c: ceil(F(t, scale)) for c, t in dist.items()}

            lots = [anchor(lot) for lot in layout["industrialLots"]]
            times = [(best(a, False), best(a, True)) for a in lots]
            for item in ["terminal"] + [next(iter(self.inputs(k))) for k in START]:
                points = [terminal] if item == "terminal" else [
                    pt(n["position"]) for n in scenario["resourceNodes"] if n["itemId"] == item]
                berth = points if item == "terminal" else {c for pos in points for c in neighbors(pos) if c in grid}
                cells = [min(abs(x - x2) + abs(z - z2) for x2, z2 in points) for x, z in lots]
                walk = [min(a[p] for p in points) for a, _ in times]
                ride = [min(b[p] for p in berth) for _, b in times]
                row = dict(map=name, target=item, lots=len(lots), nodes=len(points))
                for label, series in (("cells", cells), ("walk", walk), ("truck", ride)):
                    row[label + "Min"] = min(series)
                    row[label + "Median"] = median(series)
                    row[label + "Max"] = max(series)
                yield row


def load(run, name):
    return json.loads((run / (name + ".json")).read_text(encoding="utf-8-sig"))


def pt(obj):
    return obj["x"], obj["z"]


def neighbors(cell):
    x, z = cell
    return (x + 1, z), (x - 1, z), (x, z + 1), (x, z - 1)


def anchor(lot):
    x, z = pt(lot["entry"])
    xs, zs = zip(*(pt(c) for c in lot["cells"]))
    assert len(set(xs)) * len(set(zs)) == 6
    return max(xs) if x > max(xs) else min(xs), max(zs) if z > max(zs) else min(zs)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--series", type=Path, help="Каталог с M1/run и M2/run")
    args = parser.parse_args()
    payload = args.profile.read_bytes()
    print("profile SHA256", hashlib.sha256(payload).hexdigest())
    profile = json.loads(payload)
    assert profile["id"] == "real-economy-v1-8"
    audit = Audit(profile["world"])
    lines = {row["recipe"]: row for row in audit.lines()}
    assert len(lines) == len(audit.recipes) == 102
    assert lines["saw_planks"]["unitsOut1000"] == 660
    assert lines["mill_flour"]["wagesMinor"] == F(23976, 100)
    assert all(0 < data["inTicks"] and 0 < data["outTicks"] for data in lines.values())
    assert all(0 < data["minPct"] <= data["halfPct"] <= 100 for data in lines.values())
    route = next(row for row in audit.routes() if row["surface"] == "old" and row["cells"] == 100)
    assert route["truckLeg"] == 36 and route["upkeepMinor"] == 400
    assert route["ticksAsCellsMinor"] == 144
    args.out.mkdir(exist_ok=True, parents=True)
    if args.series:
        audit.verify_city(args.series / "M2/run")
        write(args.out, "deposits", (row for name in ("M1", "M2")
                                     for row in audit.deposits(args.series / name / "run", name)))
    write(args.out, "lines", lines.values())
    write(args.out, "machines", audit.machines_table())
    write(args.out, "sources", audit.starters(lines))
    write(args.out, "routes", audit.routes())
    write(args.out, "demand", audit.demand())
    write(args.out, "fleet", audit.fleet_bounds())
    write(args.out, "geometry", audit.geometry())
    write(args.out, "payback", audit.comparisons(lines))


if __name__ == "__main__":
    main()

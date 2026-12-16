"""Расчёт границ пропускной способности. Не прогноз поведения контроллера."""
import csv
import json
from math import ceil
from pathlib import Path
from study import TRANSPORT

HERE = Path(__file__).resolve().parent
W = json.loads((HERE / "real-v1-2.json").read_text(encoding="utf-8"))["world"]
RULES = W["rules"]
PRICE = {x["id"]: x["basePriceMinor"] for x in W["items"]}
SIZE = {x["id"]: x["unitVolume"] for x in W["items"]}
IMPORT = {x["itemId"]: x["unitPriceMinor"] for x in RULES["productionContent"]["imports"]}
PRODUCTS = {p["recipeId"]: (d["id"], p) for d in RULES["development"]["industries"] for p in d["products"]}
PLANTS = {b["id"]: b for b in W["buildingTypes"] if b["kind"] == "Production"}
SITES = {r["itemId"]: r for r in W["resources"]}
CART = RULES["enterpriseSupply"]["cartCapacity"]
FLEET = RULES["fleet"]
MACHINES = {(x["itemId"], l["level"]): (l, x["quantity"]) for t in W["equipmentTypes"]
            for l in t["levels"] for x in l["outputByResource"]}


def table(name, rows):
    rows = list(rows)
    with (HERE / (name + ".csv")).open("w", encoding="utf-8", newline="") as f:
        out = csv.DictWriter(f, fieldnames=rows[0], lineterminator="\n")
        out.writeheader()
        out.writerows(rows)


def cost(bill, imported=False):
    return sum((IMPORT.get(i, PRICE[i]) if imported else PRICE[i])*q for i, q in bill)


def rate(n, full):
    if n*5 <= full:
        return max(1, n*50//full)
    if n*5 <= full*2:
        return n*100//full-10
    if n*5 <= full*4:
        return n*125//full-20
    return n*100//full


def bill(parts):
    return [(x["itemId"], x["quantity"]) for x in parts]


def trips(parts, capacity):
    if any(SIZE[i] > capacity for i, q in parts):
        return None
    return sum(ceil(q/(capacity//SIZE[i])) for i, q in parts)


def travel(d, speed):
    m = RULES["movement"]
    return ceil(d*m["speedDivisor"]/(speed*m["speedMultiplier"]))


def inventory(parts):
    return sum(SIZE[i]*q for i, q in parts)


def recipes():
    for r in W["recipes"]:
        key, units, output = r["id"], r["outputQuantity"], r["outputItem"]
        sector, product = PRODUCTS[key]
        levels = PLANTS[sector]["levels"]
        level = levels[product["technologyLevel"]-1]
        parts = bill(r["inputs"])
        loads = parts + [(output, units)]
        raw = [(i, q) for i, q in parts if i in SITES]
        effort = sum(q*W["harvestTicksPerUnit"] for i, q in raw)
        volume, out = inventory(parts), units*SIZE[output]
        revenue = units*PRICE[output]
        full, least, t = r["requiredStaff"], r["minimumStaff"], r["fullStaffTicks"]
        wage, energy = level["wageMinor"], r["energyPerBatchMinor"]
        cash = cost(parts)+t*full*wage+energy
        row = dict(recipe=key, field=sector, technology=product["technologyLevel"], output=output, units=units,
                   xp=units*product["xpPerUnit"], inputs=" ".join(f"{i}*{q}" for i, q in parts),
                   sources=" ".join(i+":"+("site" if i in SITES else "industry" if i in PRICE and
                       any(v["outputItem"] == i for v in W["recipes"]) else "external")+
                       ("+import" if i in IMPORT else "") for i, q in parts),
                   inputVolume=volume, outputVolume=out, capacityIn=level["inputCapacity"],
                   capacityOut=level["outputCapacity"], bufferBatches=level["inputCapacity"]//volume,
                   cartInputs=trips(parts, CART), cartSales=trips([(output, units)], CART),
                   packTrips=trips(loads, W["personalInventoryCapacity"]), truckTrips=trips(loads, 100),
                   heavyTrips=trips(loads, 500), manualExtraction=effort, ticks=t, minStaff=least,
                   staff=full, materials=cost(parts), importMix=cost(parts, True),
                   payroll=t*full*wage, energy=energy, batchCash=cash, price=PRICE[output],
                   revenue=revenue, breakevenPct=round(cash*100/revenue, 2),
                   sell0=-cash, sell50=revenue*.5-cash, sell80=round(revenue*.8-cash, 2),
                   margin=revenue-cash, importedMargin=revenue-cash+cost(parts)-cost(parts, True),
                   maxIdleAt50=t, stockFor60TickGapAt50=ceil(30/t)*volume)
        assert level["inputCapacity"] >= volume and level["outputCapacity"] >= out
        for name, n in [("min", least), ("mid", ceil(full*.6))]:
            ticks = ceil(t*100/rate(n, full))
            row[name+"Ticks"] = ticks
            row[name+"Payroll"] = ticks*n*wage
            row[name+"Margin"] = revenue-cost(parts)-ticks*n*wage-energy
        for lvl in [1, 2]:
            machine = [ceil(q/MACHINES[i, lvl][1])*MACHINES[i, lvl][0]["cycleTicks"] for i, q in raw]
            row[f"machine{lvl}Ticks"] = max(machine, default=0)
        row["handBoundPct"] = round(100*t/max(t, effort), 1)
        for d in [5, 20, 60]:
            handling = sum(2*ceil(q*SIZE[i]/RULES["handling"]["personalVolumePerTick"]) for i, q in loads)
            journey = 2*travel(d, 10)*trips(loads, CART)+handling
            row[f"cart{d}LoadPct"] = round(100*t/max(t, journey+effort), 1)
            row[f"machineCart{d}LoadPct"] = round(100*t/max(t, journey, row["machine1Ticks"]), 1)
            car = 2*travel(d, 30)*trips(loads, 100)+sum(2*ceil(q*SIZE[i]/25) for i, q in loads)
            row[f"automated{d}LoadPct"] = round(100*t/max(t, car, row["machine1Ticks"]), 1)
        yield row


def extraction():
    for (item, level), (l, quantity) in MACHINES.items():
        labor = l["cycleTicks"]*l["crewCapacity"]*l["wageMinor"]
        for site in ("public", "private"):
            s = SITES[item][site]
            scale = 2 if site == "public" else 1
            price = l["priceMinor"] + s["purchasePriceMinor"]
            result = quantity*PRICE[item] - labor
            yield dict(item=item, level=level, site=site, units=quantity, ticks=l["cycleTicks"],
                       manualTicks=quantity*W["harvestTicksPerUnit"], crew=l["crewCapacity"],
                       payroll=labor, volume=SIZE[item]*quantity, capacity=l["storageCapacity"],
                       cyclesToFill=l["storageCapacity"]//(SIZE[item]*quantity), machine=l["priceMinor"],
                       land=s["purchasePriceMinor"], stock=s["capacity"]//scale,
                       growth=s["regenerationQuantity"], period=s["regenerationTicks"]*scale,
                       gross=quantity*PRICE[item], margin=result,
                       paybackCycles=ceil(price/result) if result > 0 else None,
                       sustainedUnits1000=round(1000*min(quantity/l["cycleTicks"],
                           s["regenerationQuantity"]/(s["regenerationTicks"]*scale)), 2))


def freight():
    services = RULES["services"]
    walk = RULES["movement"]["nominalSpeeds"]["runningRoad"]
    personal = RULES["handling"]["personalVolumePerTick"]
    models = [(k, "sputnik20", price*100, size, 60, 25) for k, (price, size) in TRANSPORT.items()]
    models += [(m["id"], m["id"], m["priceMinor"], m["capacityVolume"], m["speed"], m["handlingMax"])
               for m in FLEET["models"] if not m.get("equipmentTypeId") and not m["materialsOnly"]
               and m["id"] != "sputnik20"]
    for d in [5, 20, 60]:
        for level, road in [(1, 30), (3, 60)]:
            for name, model, price, capacity, speed, handling in models:
                for volume in [24, 50, 100, 240, 500]:
                    loads = ceil(volume/capacity)
                    manual = ceil(volume/CART)*2*travel(d, walk)+2*ceil(volume/personal)
                    rate = min(FLEET["baseHandling"], handling)
                    work = 2*((loads-1)*ceil(capacity/rate)+ceil((volume-(loads-1)*capacity)/rate))
                    duration = loads*2*travel(d, min(speed, road))+work
                    factor = RULES["billing"]["classFactors"][model]/10000
                    tax = round(2*d*loads*level*RULES["billing"]["lightIncrementMinor"]*factor, 2)
                    wage = duration*FLEET["wageMinor"]
                    blocks = ceil(volume/services["volumeBlock"])*ceil(d/services["distanceBlock"])
                    fee = max(services["minimumFeeMinor"], services["fixedFeeMinor"]+blocks*
                              services["blockFeeMinor"]+ceil((wage+tax)*services["costMarkupBasisPoints"]/10000))
                    row = dict(distance=d, road=level, option=name, purchase=price, capacity=capacity,
                               volume=volume, trips=loads, fillPct=round(100*volume/(capacity*loads), 2),
                               cartTicks=manual, handling=work, truckTicks=duration, driver=wage, roadCost=tax,
                               serviceEstimate=fee, ownerDrivingSaved=manual-duration, ownerDelegatedSaved=manual)
                    for value in (5, 15, 30):
                        net = value*manual-wage-tax
                        row[f"paybackOrdersAt{value}"] = ceil(price/net) if net > 0 else None
                    yield row


def expansion(data):
    for branch, b in PLANTS.items():
        outfit = b["workshopOutfit"]
        for s in b["levels"]:
            level = s["level"]
            ref = next(x for x in data if x["recipe"] == s["recipeId"])
            materials = cost(bill(s["materials"]), True)
            marginal = outfit["priceMinor"]+cost(bill(outfit["materials"]), True) if level > 1 else 0
            capital = materials+s["priceMinor"]+marginal
            row = dict(field=branch, level=level, slots=s["workshopSlots"], price=s["priceMinor"],
                       materials=materials, outfit=marginal, constructionTicks=s["constructionTicks"],
                       outfitTicks=outfit["ticks"] if level > 1 else 0, investment=capital,
                       extraStaff=ref["staff"], extraPayroll=ref["payroll"], extraBuffer3=3*ref["inputVolume"],
                       maxExtraOutput1000=round(1000*ref["units"]/ref["ticks"], 2), emptyExtraOutput=0)
            for load in [10, 50, 80]:
                profit = load*.01*ref["margin"]/ref["ticks"]
                row[f"paybackTicksAt{load}"] = ceil(capital/profit) if profit > 0 else None
            yield row


def differences(before, after, path=""):
    if before == after:
        return
    if isinstance(before, dict) and isinstance(after, dict):
        for k in sorted(before.keys() | after.keys()):
            yield from differences(before.get(k), after.get(k), path+"."+k if path else k)
    elif isinstance(before, list) and isinstance(after, list) and len(before) == len(after):
        for i, (a, b) in enumerate(zip(before, after)):
            key = i
            if isinstance(a, dict):
                key = next((a[k] for k in ("id", "recipeId", "itemId", "level") if k in a
                            and all(k in v for v in before) and len({v[k] for v in before}) == len(before)), i)
            yield from differences(a, b, f"{path}[{key}]")
    else:
        def show(value):
            return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"))
        yield dict(parameter=path, v11=show(before), v12=show(after))


if __name__ == "__main__":
    v11 = json.loads((HERE.parent / "e5-2" / "real-v1-1.json").read_text(encoding="utf-8"))
    v12 = json.loads((HERE / "real-v1-2.json").read_text(encoding="utf-8"))
    table("changes", [row for section in ("world", "npc")
                      for row in differences(v11[section], v12[section], section)])
    data = list(recipes())
    assert len(data) == len(PRODUCTS)
    table("recipes", data)
    table("equipment", extraction())
    table("freight", freight())
    table("expansion", expansion(data))

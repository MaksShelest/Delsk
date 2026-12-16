"""Проверка экономики каждой технологии. Расчётные границы, условия в npc.md."""
import csv
import json
from math import ceil
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
profile = Path(sys.argv[1]) if len(sys.argv) > 1 else HERE / "real-v1-3.json"
world = json.loads(profile.read_text(encoding="utf-8"))["world"]
rules = world["rules"]
price = {x["id"]: x["basePriceMinor"] for x in world["items"]}
size = {x["id"]: x["unitVolume"] for x in world["items"]}
import_price = {x["itemId"]: x["unitPriceMinor"] for x in rules["productionContent"]["imports"]}
products = {p["recipeId"]: (d["id"], p) for d in rules["development"]["industries"] for p in d["products"]}
buildings = {b["id"]: b for b in world["buildingTypes"] if b["kind"] == "Production"}
resources = {r["itemId"] for r in world["resources"]}
cart = rules["enterpriseSupply"]["cartCapacity"]
fleet = {v["id"]: v for v in rules["fleet"]["models"]}
movement = rules["movement"]


def write(name, records):
    rows = list(records)
    with (HERE / f"npc-{name}.csv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)


def bill(parts, use_import=False):
    local = sum(price[p["itemId"]] * p["quantity"] for p in parts)
    if not use_import:
        return local
    return sum(import_price.get(p["itemId"], price[p["itemId"]]) * p["quantity"] for p in parts)


def total_volume(parts):
    return sum(size[p["itemId"]] * p["quantity"] for p in parts)


def trips(loads, capacity):
    return sum(ceil(q / (capacity // size[i])) for i, q in loads)


def drive(distance, speed):
    return ceil(distance * movement["speedDivisor"] / (speed * movement["speedMultiplier"]))


def handling(loads, rate):
    return sum(2 * ceil(q * size[i] / rate) for i, q in loads)


def recipes():
    car = fleet["sputnik20"]
    for r in world["recipes"]:
        key, units, output = r["id"], r["outputQuantity"], r["outputItem"]
        sector, product = products[key]
        levels = buildings[sector]["levels"]
        level = levels[product["technologyLevel"] - 1]
        parts = r["inputs"]
        inputs = [(p["itemId"], p["quantity"]) for p in parts]
        sales = [(output, units)]
        loads = inputs + sales
        harvest = sum(q * world["harvestTicksPerUnit"] for i, q in inputs if i in resources)
        volume, out = total_volume(parts), units * size[output]
        assert volume <= level["inputCapacity"] and out <= level["outputCapacity"]
        revenue, ticks = units * price[output], r["fullStaffTicks"]
        payroll = ticks * r["requiredStaff"] * level["wageMinor"]
        energy = r["energyPerBatchMinor"]
        cost = bill(parts) + payroll + energy
        mixed = bill(parts, True) + payroll + energy
        equipment = level["priceMinor"] + bill(level["materials"])
        row = dict(recipe=key, industry=sector, technology=product["technologyLevel"], output=output, units=units,
                   inputs=" ".join(f"{i}*{q}" for i, q in inputs), inputVolume=volume, outputVolume=out,
                   bufferIn=level["inputCapacity"] // volume, bufferOut=level["outputCapacity"] // out,
                   ticks=ticks, workers=r["requiredStaff"], experience=units * product["xpPerUnit"],
                   materialsMinor=bill(parts), payrollMinor=payroll,
                   energyMinor=energy, costMinor=cost, mixedCostMinor=mixed,
                   minPriceMinor=ceil(cost / units), priceMinor=price[output], revenueMinor=revenue,
                   marginMinor=revenue - cost, sold80Minor=round(0.8 * revenue - cost, 2),
                   mixedMarginMinor=revenue - mixed, grossPerTick=round((revenue - cost) / ticks, 2),
                   stageCoverageTicks=ceil(equipment / (revenue - cost)) * ticks if revenue > cost else "",
                   harvestTicks=harvest, cartInputs=trips(inputs, cart), cartSales=trips(sales, cart),
                   truckTrips=trips(loads, car["capacityVolume"]))
        for distance in (5, 20, 60):
            cart_ticks = 2 * drive(distance, movement["nominalSpeeds"]["runningRoad"]) * trips(loads, cart)
            cart_ticks += handling(loads, rules["handling"]["personalVolumePerTick"]) + harvest
            truck_ticks = 2 * drive(distance, min(rules["roads"]["stages"][0]["speed"], car["speed"])) * row["truckTrips"]
            truck_ticks += handling(loads, rules["fleet"]["baseHandling"])
            row[f"cart{distance}Ticks"] = cart_ticks
            row[f"cart{distance}LoadPct"] = round(100 * ticks / max(ticks, cart_ticks), 1)
            row[f"truck{distance}LoadPct"] = round(100 * ticks / max(ticks, truck_ticks), 1)
            wage = truck_ticks * rules["fleet"]["wageMinor"]
            fees = rules["billing"]
            road = (distance * 2 * row["truckTrips"] * fees["lightIncrementMinor"]
                    * fees["classFactors"][car["id"]] / 10000)
            row[f"truck{distance}WageMinor"] = wage
            row[f"truck{distance}RoadMinor"] = road
            row[f"truck{distance}MarginMinor"] = revenue - cost - wage - road
        yield row


def construction():
    for sector, building in buildings.items():
        total = 0
        outfit = building["workshopOutfit"]
        for level in building["levels"]:
            cost = level["priceMinor"] + bill(level["materials"])
            total += cost
            yield dict(industry=sector, level=level["level"], constructionTicks=level["constructionTicks"],
                       inputs=" ".join(f'{p["itemId"]}*{p["quantity"]}' for p in level["materials"]),
                       volume=total_volume(level["materials"]), materialsMinor=bill(level["materials"]),
                       priceMinor=level["priceMinor"], fullCostMinor=cost, cumulativeMinor=total,
                       mixedCostMinor=level["priceMinor"] + bill(level["materials"], True),
                       capacityIn=level["inputCapacity"], capacityOut=level["outputCapacity"],
                       workshops=level["workshopSlots"], workers=level["staffCapacity"],
                       expansionXp=([0] + rules["development"]["expansionXp"])[level["level"] - 1],
                       nextWorkshopMinor=outfit["priceMinor"] + bill(outfit["materials"]),
                       nextWorkshopTicks=outfit["ticks"])


def roads():
    cells, scale = 10, 596700
    edges = 2 * (cells - 1)
    fee = rules["billing"]
    road = rules["roads"]
    paver = fleet["trakt_d1"]["priceMinor"]
    dirt, gravel = (stage["speed"] for stage in road["stages"][:2])
    old = (dirt + gravel + 1) // 2

    def edge(speed):
        return ceil(movement["speedDivisor"] * scale / (speed * movement["speedMultiplier"]))

    def threshold(cost, gain):
        return ceil(cost / gain) if gain > 0 else ""

    for vehicle in ("sputnik20", "muravey70", "eger70", "vector200"):
        cap = fleet[vehicle]["speed"]
        surcharge = edges * fee["lightIncrementMinor"] * fee["classFactors"][vehicle] / 10000
        city = surcharge * fee["cityShareBasisPoints"] / 10000
        for start, speed, target in [("dirt", dirt, 2), ("old", old, 2), ("gravel", gravel, 3)]:
            stage = road["stages"][target - 1]
            fixed = stage["priceMinor"] + 2 * stage["ticks"] * road["wageMinor"]
            cost = cells * (fixed + bill(stage["materials"]))
            import_cost = cells * (fixed + bill(stage["materials"], True))
            saving = edges * (edge(min(cap, speed)) - edge(min(cap, stage["speed"]))) / scale
            own = saving * rules["fleet"]["wageMinor"] - city
            other = surcharge - city
            yield dict(model=vehicle, start=start, target=target, cells=cells, speedBefore=min(cap, speed),
                       speedAfter=min(cap, stage["speed"]), costMinor=cost, mixedCostMinor=import_cost, paverMinor=paver,
                       savedTicks=round(saving, 4), netOwnTripMinor=round(own, 3), otherTripMinor=round(other, 3),
                       ownTrips=threshold(cost, own), ownTripsWithPurchase=threshold(cost + paver, own),
                       otherTrips=threshold(cost, other), otherTripsWithPurchase=threshold(cost + paver, other))


if __name__ == "__main__":
    write("recipes", recipes())
    write("construction", construction())
    write("roads", roads())

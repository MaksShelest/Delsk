"""Парные пробы в среде 1.2. Выход Runner остаётся в переданном рабочем каталоге."""
import argparse
import csv
import json
from pathlib import Path
import subprocess

HERE = Path(__file__).resolve().parent
OLD = HERE.parent / "e5-4"
CASES = ("price", "bulk", "bulk-price", "bulk-price-truck-mine",
         "bulk-price-truck-mine-cheese", "price-truck-mine")
MEASURES = ("batches lineTicks advancedTicks starvedTicks manualUnits machineUnits trips "
            "ownerTravelTicks ownerHarvestTicks ownerHandlingTicks ownerSaleTicks "
            "payrollMinor productionPayrollMinor energyMinor logisticsMinor importsMinor "
            "investmentMinor incomeMinor spendingMinor").split()


def probe(runner, output, variant):
    p = json.loads((OLD / "real-v1-2.json").read_text(encoding="utf-8"))
    w = p["world"]
    p["id"] = "vnext-lab-custom-1"
    for item in w["items"]:
        key = item["id"]
        if "bulk" in variant and key in ("stone", "gravel"):
            item["unitVolume"] = 1
        if "price" in variant:
            item["basePriceMinor"] = dict(gravel=85, concrete=147, asphalt=179).get(key, item["basePriceMinor"])
        if "cheese" in variant and key == "cheese":
            item["basePriceMinor"] = 630
    if "truck" in variant:
        for model in w["rules"]["fleet"]["models"]:
            if model["id"] == "sputnik20":
                model["priceMinor"] = 22000
    if "mine" in variant:
        for item in w["resources"]:
            if item["itemId"] == "stone":
                item["private"]["capacity"] = 4000
        for machine in w["equipmentTypes"]:
            if machine["id"] == "extract_mine":
                for level in machine["levels"]:
                    level["priceMinor"] = 10000 * level["level"]
    edit, profile = output / variant, output / (variant + ".newpr")
    edit.write_text(json.dumps(p), encoding="utf-8")
    subprocess.run(["dotnet", runner, "--refresh-projection-hash", edit, profile], check=True)
    subprocess.run(["dotnet", runner, "--study-e53", "scenarios/vnext/long-tract-v2.json", profile,
                    "42", "3", "10000", "ordinary", "detail", output / (variant + ".json")], check=True)


def with_rates(row):
    t = sum(row["owner" + key + "Ticks"] for key in ["Travel", "Harvest", "Handling", "Sale"])
    liquid = row["incomeMinor"] - row["spendingMinor"]
    proxy = liquid + row["investmentMinor"] - row["aidMinor"]
    row.update(loadPct=round(100 * row["advancedTicks"] / row["lineTicks"], 2),
               meanPrice=round(row["salesMinor"] / row["sold"], 2), ownerTicks=t,
               cashDeltaMinor=liquid, operatingProxyMinor=proxy,
               proxyPerTick=round(proxy / 10000, 3), proxyPerOwnerTick=round(proxy / t, 3))
    return row


def results(directory):
    key = "D42-3-10000"

    def control(name):
        with (OLD / f"{name}.csv").open(encoding="utf-8") as stream:
            return [r for r in csv.DictReader(stream) if r["run"] == key]

    hashes = ["profileSha", "configHash", "hash"]
    old, = control("worlds")
    for record in control("participants"):
        yield with_rates(dict(case="base", npc=int(record["npc"]), industry=record["field"],
                              level=int(record["level"]), cars=int(record["cars"]),
                              machines=int(record["machines"]), sold=int(record["sold"]),
                              salesMinor=int(record["sales"]), aidMinor=int(record["aid"]),
                              **{k: int(record[k]) for k in MEASURES}, **{k: old[k] for k in hashes}))
    for name in CASES:
        d = json.loads((directory / (name + ".json")).read_text(encoding="utf-8"))
        assert d["ticks"] == 10000 and d["count"] == 3 and d["seed"] == 42 and d["mode"] == "ordinary"
        assert sum(a["balanceMinor"] for a in d["accounts"]) == (
            d["initialMoneyMinor"] + d["externalMoneyInMinor"] - d["externalMoneyOutMinor"])
        for npc in d["startingSpecializationRoster"]:
            actor = npc["actorId"]
            if actor == 1:
                continue
            e, = [e for e in d["enterprises"] if e["ownerId"]["value"] == actor]
            metrics = d["actors"][str(actor)]["metrics"]
            windows = [w["actors"][str(actor)] for w in d["industrial"]["windows"]]
            data = {field: sum(w[field] for w in windows) for field in MEASURES}
            assert data["incomeMinor"] - data["spendingMinor"] == metrics["cash"] - metrics["initial"]
            assert sum(w["productSalesMinor"] for w in windows) == metrics["product"]
            machines = metrics.get("n.EquipmentPurchased", 0)
            yield with_rates(dict(case=name, npc=actor, industry=npc["industryId"], level=e["level"],
                                  cars=metrics.get("n.VehiclePurchased", 0) - machines, machines=machines,
                                  sold=metrics["productUnits"],
                                  salesMinor=metrics["product"],
                                  aidMinor=sum(v for k, v in metrics.items() if k.startswith("in.Provincial")),
                                  **data, **{k: d[k] for k in hashes}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--runner", type=Path, help="Сначала запустить 6 вариантов, затем обработать их")
    args = parser.parse_args()
    if args.runner:
        args.directory.mkdir(parents=True, exist_ok=True)
        for case in CASES:
            probe(args.runner, args.directory, case)
    rows = list(results(args.directory))
    with (HERE / "npc-probes.csv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)

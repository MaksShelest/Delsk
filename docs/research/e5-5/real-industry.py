"""Наблюдаемая деятельность и пары соседних тысяч тиков вокруг инвестиций."""
import argparse
import csv
import gzip
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent
COLUMNS = ("batches outputUnits productSalesUnits productSalesMinor internalSalesMinor externalSalesMinor "
           "lineTicks advancedTicks starvedTicks manualUnits machineUnits trips ownerTravelTicks ownerHarvestTicks "
           "ownerHandlingTicks ownerSaleTicks staffTicks workingTicks retainedTicks payrollMinor productionPayrollMinor "
           "energyMinor logisticsMinor importsMinor investmentMinor incomeMinor spendingMinor").split()


def write(directory, key, rows):
    with (directory / f"npc-{key}.csv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)


def ratio(x, y):
    return round(x / y, 3) if y else ""


def aggregate(windows, aid=0):
    data = {field: sum(a[field] for a in windows) for field in COLUMNS}
    busy = sum(data[f"owner{category}Ticks"] for category in ("Travel", "Harvest", "Handling", "Sale"))
    cash = data["incomeMinor"] - data["spendingMinor"]
    proxy = cash + data["investmentMinor"] - aid
    return dict(**data, ownerTicks=busy, loadPct=ratio(100 * data["advancedTicks"], data["lineTicks"]),
                cashDeltaMinor=cash, operatingProxyMinor=proxy,
                meanProductPrice=ratio(data["productSalesMinor"], data["productSalesUnits"]),
                proxyPerOwnerTick=ratio(proxy, busy))


def events(actor):
    for event in actor["evolution"]:
        if event.get("type") == "VehiclePurchased":
            yield event["itemId"], event["tick"], event["amountMinor"]
    first = actor["first"]
    for field in ("HandcartPurchased", "PlotPurchased", "SupplyPolicySet", "LogisticsInputReceived",
                  "ResourcePurchased", "WorkshopOutfitCompleted", "level.2", "level.3", "level.4", "level.5"):
        if field in first:
            yield field, first[field], ""


def capture(keys, actor, history):
    # Первый интервал затронут безвозмездной помощью. Из пары исключена также тысяча с покупкой.
    for event, tick, amount in events(actor):
        t = (tick - 1) // 1000
        if t < 2 or t + 1 >= len(history):
            continue
        before, after = aggregate([history[t - 1]]), aggregate([history[t + 1]])
        diff = after["operatingProxyMinor"] - before["operatingProxyMinor"]
        result = dict(**keys, event=event, eventTick=tick, priceMinor=amount, beforeStart=1000 * (t - 1),
                      afterStart=1000 * (t + 1), proxyChangeMinor=diff,
                      simplePaybackTicks=ratio(amount * 1000, diff) if amount and diff > 0 else "")
        for field in ("batches", "trips", "machineUnits", "loadPct", "starvedTicks", "workingTicks", "ownerTicks",
                      "productSalesMinor", "internalSalesMinor", "payrollMinor", "logisticsMinor", "importsMinor",
                      "investmentMinor", "operatingProxyMinor"):
            result[field + "Before"], result[field + "After"] = before[field], after[field]
        yield result


def read_result(d, summary, comparisons, contracts, products):
    ticks = d["ticks"]
    assert ticks % 1000 == 0
    assert sum(a["balanceMinor"] for a in d["accounts"]) == (
        d["initialMoneyMinor"] + d["externalMoneyInMinor"] - d["externalMoneyOutMinor"])
    roster = {a["actorId"]: a["industryId"] for a in d["startingSpecializationRoster"]}
    for (number, actor), capital in zip(d["actors"].items(), d["capital"], strict=True):
        m, first = actor["metrics"], actor["first"]
        if number == "1":
            continue
        assert capital["moneyMinor"] >= m["cash"]
        assert capital["totalMinor"] == (sum(capital[field] for field in (
            "moneyMinor", "stockMinor", "landMinor", "buildingsMinor", "workInProgressMinor", "equipmentMinor"))
            - capital["liabilitiesMinor"])
        npc = int(number)
        keys = dict(seed=d["seed"], ticks=ticks, npc=npc, industry=roster[npc])
        history = [w["actors"][number] for w in d["industrial"]["windows"]]
        assert len(history) == ticks // 1000
        aid = sum(v for k, v in m.items() if k.startswith("in.Provincial") and not k.startswith("in.ProvincialOutput"))
        totals = aggregate(history, aid)
        assert totals["cashDeltaMinor"] == m["cash"] - m["initial"]
        plants = [e for e in d["enterprises"] if e["ownerId"]["value"] == npc]
        sales = totals["externalSalesMinor"] + totals["internalSalesMinor"]
        residents, municipal = (m.get("in." + reason, 0) for reason in ("ResidentPurchase", "MunicipalFood"))
        summary.append(dict(**keys, firstBatch=first.get("ProductionCompleted", ""),
                            level=max((e["level"] for e in plants), default=0), lines=sum(len(e["workshops"]) for e in plants),
                            **totals, proxyPerTick=ratio(totals["operatingProxyMinor"], ticks),
                            residentSalesMinor=residents, municipalSalesMinor=municipal,
                            externalPct=ratio(100 * totals["externalSalesMinor"], sales + residents + municipal),
                            aidMinor=aid, initialCashMinor=m["initial"], cashMinor=m["cash"],
                            availableMinor=history[-1]["availableMinor"],
                            moneyOutsideAccountMinor=capital["moneyMinor"] - m["cash"], **capital,
                            profileSha=d["profileSha"], configHash=d["configHash"], hash=d["hash"]))
        comparisons.extend(capture(keys, actor, history))
    for f in d["flows"]:
        if f["produced"]:
            products.append(dict(seed=d["seed"], ticks=ticks, item=f["itemId"], made=f["produced"],
                                 usedInRecipe=f["recipeInput"], usedInConstruction=f["constructionInput"],
                                 exported=f["exported"], finalUse=f.get("finalUse", 0)))
    for c in d["deliveryContracts"]:
        if c["buyOfferId"]:
            contracts.append(dict(seed=d["seed"], ticks=ticks, id=c["id"], supplier=c["supplier"]["value"],
                                  buyer=c["buyer"]["value"], **{k: c[k] for k in (
                                      "itemId", "quantity", "unitPriceMinor", "createdTick", "deadlineTick",
                                      "closedTick", "status", "deliveredQuantity", "paidMinor", "refundedMinor", "fineMinor")}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("files", nargs="*", type=Path, help="По умолчанию взять D42 и D43 из архива E5.5")
    parser.add_argument("--out", default=HERE, type=Path)
    args = parser.parse_args()
    rows, changes, local, flows = [], [], [], []
    if args.files:
        for file in args.files:
            read_result(json.loads(file.read_text(encoding="utf-8")), rows, changes, local, flows)
    else:
        with gzip.open(HERE / "observations.jsonl.gz", "rt", encoding="utf-8") as archive:
            selected = {d["run"]: d for d in map(json.loads, archive)
                        if d["build"] == "v5" and d["run"] in {"D42", "D43"} and d["ticks"] == 10000}
        for key in ("D42", "D43"):
            read_result(selected[key], rows, changes, local, flows)
    for name, records in (("results", rows), ("events", changes), ("contracts", local), ("flows", flows)):
        if records:
            write(args.out, name, records)

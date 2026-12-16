"""Подготовленные опыты E5.4. Из корня репозитория после сборки Research.Runner."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import csv
from hashlib import sha256
import json
from pathlib import Path
import subprocess

HERE = Path(__file__).resolve().parent
PROFILE = HERE / "real-v1-2.json"
BRANCHES = "ABCDEFGH"
TIMES = (1000, 3000, 5000, 10000)


def run(dll, out, jobs):
    def invoke(*args):
        subprocess.run(["dotnet", dll, "--investment-e54", *args], check=True)

    out.mkdir(parents=True, exist_ok=True)
    save = out / "common.save"
    invoke("prepare", PROFILE, save, "42")
    with ThreadPoolExecutor(max_workers=jobs) as pool:
        work = [pool.submit(invoke, "run", save, out / f"series-{i}.jsonl",
                            BRANCHES[i::jobs], "10000") for i in range(jobs)]
        work.append(pool.submit(invoke, "market", PROFILE, out / "market.json"))
        for task in work:
            task.result()
    return sorted(out.glob("series-*.jsonl"))


def collect(files):
    cases = {}
    identity = None
    for file in files:
        for line in file.read_text(encoding="utf-8").splitlines():
            row = json.loads(line)
            key = row["branch"], row["elapsed"]
            if key in cases or key[0] not in BRANCHES or key[1] not in TIMES:
                raise ValueError(f"Повтор или лишняя ветвь {key}")
            start = {k: row[k] for k in ("start", "configHash", "world", "controllers", "initial", "balanceMinor")}
            if identity is not None and start != identity:
                raise ValueError(f"Другая начальная точка {key}")
            identity = start
            if row["change"] != row["capital"]["totalMinor"] - row["initial"]["totalMinor"]:
                raise ValueError(f"Баланс капитала {key}")
            if row["cashChange"] != sum(row["receipts"].values()) - sum(row["payments"].values()):
                raise ValueError(f"Баланс денег {key}")
            if row["revenue"] != sum(row["receipts"].get(k, 0) for k in ("DeliveryPayment", "CapitalSettlement", "ProvincialOutputPurchase")):
                raise ValueError(f"Оплата продукции {key}")
            if sum(p["amountMinor"] for p in row["purchases"]) != row["payments"].get("VehiclePurchase", 0):
                raise ValueError(f"Оплата техники {key}")
            cases[key] = row
    if len(cases) != len(BRANCHES) * len(TIMES):
        raise ValueError("Ожидаются 8 продолжений по 4 среза")
    return identity, cases


def summarize(cases):
    for (branch, ticks), x in sorted(cases.items()):
        cart = cases["A", ticks]
        p = x["payments"]
        base, end = x["initial"], x["capital"]
        fixed = sum(end[k] - base[k] for k in ("landMinor", "buildingsMinor", "equipmentMinor"))
        yield dict(branch=branch, ticks=ticks, output=x["output"], sold=x["sold"], revenue=x["revenue"],
                   capitalChange=x["change"], vsCart=x["change"] - cart["change"],
                   cashChange=x["cashChange"], cashVsCart=x["cashChange"] - cart["cashChange"],
                   minimumAvailable=x["minimum"], empty=x["noMoney"], free=x["freeTicks"],
                   noDemand=x["constrained"], noInputs=x["dry"], workshops=x["workshops"],
                   level=x["level"], fixedAssetsChange=fixed,
                   vehicles=p.get("VehiclePurchase", 0), land=p.get("ResourcePurchase", 0) + p.get("PlotPurchase", 0),
                   payroll=sum(v for k, v in p.items() if k.endswith("Wages")), drivers=p.get("LogisticsWages", 0),
                   workshopService=p.get("Energy", 0), road=p.get("RoadPrincipal", 0) + p.get("RoadPenalty", 0),
                   building=p.get("BuildingUpgrade", 0), outfit=p.get("WorkshopOutfit", 0), imports=p.get("ImportPurchase", 0),
                   debt=end["liabilitiesMinor"], cycles=x["cycles"], trips=x["trips"], inbound=x["inbound"],
                   orders=x["orders"], serviced=x["serviced"], fee=x["fee"],
                   serviceFunding=p.get("ServiceFunding", 0), carrierInvestment=x["carrierInvestment"],
                   bond=p.get("DeliveryBond", 0) - x["receipts"].get("DeliveryBondReturn", 0),
                   stockChange=end["stockMinor"] - base["stockMinor"],
                   wipChange=end["workInProgressMinor"] - base["workInProgressMinor"],
                   ownerRejections=sum(v for k, v in x["errors"].items() if k.startswith("2.")),
                   purchases=" ".join(f"{r['itemId']}+{r['tick'] - x['start']}" for r in x["purchases"]))


def verify_market(market):
    shops = {s["value"] for s in market["shops"]}
    orders = [o for o in market["offers"] if o["itemId"] == "plank"]
    if not {2, 4}.issubset(shops) or len(orders) != 1 or market["level"] < 2:
        raise ValueError("Участки, заявка или расширение не подтверждены")
    demand = orders[0]
    contracts = [d for d in market["deliveries"] if d["buyOfferId"] == demand["id"]]
    if sum(d["deliveredQuantity"] for d in contracts) != demand["quantity"]:
        raise ValueError("Остаток местного заказа")
    for d in contracts:
        if (d["paidMinor"] != d["deliveredQuantity"] * demand["unitPriceMinor"] or
                d["createdTick"] > demand["expiresAtTick"] or d["supplier"]["value"] != 4 or
                d["status"] != "Fulfilled" or d["refundedMinor"] or d["fineMinor"]):
            raise ValueError("Условия оплаты поставки изменились")
    if any(i["itemId"] == "plank" for i in market["imports"]):
        raise ValueError("Повторная закупка досок у терминала")


def verify_results(state, rows):
    if state["profileSha256"] != sha256(PROFILE.read_bytes()).hexdigest():
        raise ValueError("Изменился экономический профиль")
    verify_market(state["market"])
    items = json.loads(PROFILE.read_text(encoding="utf-8"))["world"]["items"]
    cheese = next(i["basePriceMinor"] for i in items if i["id"] == "cheese")
    index = {(r["branch"], int(r["ticks"])): r for r in rows}
    keys = {(branch, t) for branch in BRANCHES for t in TIMES}
    if set(index) != keys or len(rows) != len(keys):
        raise ValueError("Неполный набор наблюдений")
    for (branch, ticks), r in index.items():
        control = index["A", ticks]
        for field, gain in (("capitalChange", "vsCart"), ("cashChange", "cashVsCart")):
            if int(r[field]) - int(control[field]) != int(r[gain]):
                raise ValueError(f"Ошибка сравнения с тележкой {branch} +{ticks}")
        costs = ("vehicles", "land", "payroll", "workshopService", "road", "building", "outfit",
                 "imports", "serviceFunding", "bond")
        flow = int(r["revenue"]) - sum(int(r[k]) for k in costs)
        gain = (flow + int(r["bond"]) + int(r["serviceFunding"]) - int(r["fee"])
                + int(r["fixedAssetsChange"]) + int(r["stockChange"]) + int(r["wipChange"])
                - int(r["debt"]) + state["initial"]["liabilitiesMinor"])
        if flow != int(r["cashChange"]) or gain != int(r["capitalChange"]):
            raise ValueError(f"Сверка денег и капитала {branch} +{ticks}")
        if (not 0 <= int(r["free"]) <= ticks or int(r["minimumAvailable"]) < 0 or
                int(r["sold"]) > int(r["output"]) + state["initial"]["stockMinor"] // cheese):
            raise ValueError(f"Ошибка времени, денег или товара {branch} +{ticks}")


def report(files, market, out):
    state, cases = collect(files)
    state["profileSha256"] = sha256(PROFILE.read_bytes()).hexdigest()
    state["market"] = json.loads(market.read_text(encoding="utf-8"))
    rows = list(summarize(cases))
    verify_results(state, rows)
    out.mkdir(parents=True, exist_ok=True)
    (out / "investment-state.json").write_text(json.dumps(state, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    with (out / "investments.csv").open("w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=rows[0], lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("work", type=Path, help="Каталог с результатами, новый при запуске")
    cli.add_argument("--verify", action="store_true", help="Проверить готовые сводные CSV и JSON")
    cli.add_argument("--dll", type=Path, help="Сборка Runner. Без флага читаются готовые series-*.jsonl и market.json")
    cli.add_argument("--jobs", type=int, choices=(1, 2), default=1)
    cli.add_argument("--out", type=Path, help="Куда записать сводку. По умолчанию в рабочий каталог")
    args = cli.parse_args()
    if args.verify:
        with (args.work / "investments.csv").open(encoding="utf-8") as f:
            verify_results(json.loads((args.work / "investment-state.json").read_text(encoding="utf-8")),
                           list(csv.DictReader(f)))
    else:
        files = run(args.dll, args.work, args.jobs) if args.dll else sorted(args.work.glob("series-*.jsonl"))
        report(files, args.work / "market.json", args.out or args.work)

"""Проверки только для набора E6.A. Использует сохранённые результаты Core."""
import csv
import json
import sys
from pathlib import Path


def check(ok, label):
    if not ok:
        raise ValueError(label)


def verify_limit(r):
    recipe = r["recipe"]
    n = len(r["cycles"])
    check(n == 4 and r["work"] == n * recipe["fullStaffTicks"] * 100, r["id"])
    check({m["itemId"]: n*m["quantity"] for m in recipe["inputs"]} ==
          {m["itemId"]: m["quantity"] for m in r["stock"]}, "Запас")
    pay = 0
    for i, batch in enumerate(r["cycles"], 1):
        pay += batch["wageMinor"]
        check(pay == batch["workersTotal"] * 333 // 100, "Накопленная зарплата")
        check(batch["output"] == i * recipe["outputQuantity"], "Размер выпуска")
        if i >= 3:
            check(batch["last"]-batch["first"]+1 == recipe["fullStaffTicks"], "Темп")
    check(r["wages"] == pay and r["energy"] == n * recipe["energyPerBatchMinor"], "Затраты")
    check(sum(s["quantity"] for s in r["settlements"]) + r["remaining"] ==
          recipe["outputQuantity"] * n, "Реализация")
    book = r["cashBook"]
    revenue = sum(s["amountMinor"] for s in r["settlements"])
    check(book.get("CapitalSettlement", 0) == revenue and
          -book.get("SalesTax", 0) == revenue*3//100, "Оплата и налог")
    check(r["initial"]["moneyMinor"]+sum(book.values()) == r["cash"], "Деньги")


def supply_row(r):
    def stock(item):
        return sum(x["quantity"] for i in r["finalStocks"] for x in i["stock"] if x["itemId"] == item)

    book, base = r["cashBook"], r["before"]
    cash = r["cash"] - base["moneyMinor"]
    delta = r["capital"]["totalMinor"] - base["totalMinor"]
    reasons = r["reasons"]
    check(sum(r["setup"].values()) + r["initial"]["moneyMinor"] == base["moneyMinor"], "Начало")
    check(sum(book.values()) == cash and book.get("CapitalSettlement", 0) == r["gross"], "Касса")
    check(stock("plank")+r["exported"] == r["output"] == len(r["cycles"])*12, "Сверка выпуска")
    check(r["woodConsumed"] == 16*len(r["cycles"]) and r["workDone"] == 0, "Сырьё и НЗП")
    check(r["enabled"] == sum(reasons.values()) == r["duration"] == 700, "Знаменатель")
    check(r["imported"] == 0 and stock("steel") == 4, "Неожиданная поставка")
    terminal = {x["itemId"]: x["quantity"] for i in r["finalStocks"]
                if i["position"] == {"x": 28, "z": 3} and i["value"] == 1071 for x in i["stock"]}
    check(terminal == {"steel": 4, "wood": 20}, "Провинциальная поставка")
    extracted = stock("wood") + r["woodConsumed"] - r["stored"] - 20
    active = reasons.get("Working", 0)
    return dict(id=r["id"], working=active, workingPct=round(active/7, 2),
                nominalPct=round(len(r["cycles"])*18/7, 2),
                noInputs=reasons.get("NoInputs", 0), noStaff=reasons.get("NoStaff", 0),
                noSpace=reasons.get("NoOutputSpace", 0), output=r["output"], paid=r["exported"],
                grossMinor=r["gross"], cashDeltaMinor=cash, capitalDeltaMinor=delta,
                ownerBusy=r["busy"], ownerLoadedTicks=r["loadedTravel"], inferredExtraction=extracted,
                woodDelivered=r["woodByTruck"], cycles=len(r["completed"]), shelf=r["shelf"])


def main():
    directory = Path(__file__).resolve().parents[2] / "docs/research/e6-a"
    src = Path(sys.argv[1]) if len(sys.argv)>1 else directory / "reference.jsonl"
    rows = [json.loads(line) for line in src.read_text(encoding="utf-8").splitlines()]
    names = "R1w R1d R1m R3 R4 R5 R6 R7 R7c R7u R7s R8 R8a N1 N2".split()
    check([r["id"] for r in rows] == names, "Состав набора")
    for r in rows[:3]:
        verify_limit(r)
    supply, natural = rows[3:-2], rows[-2:]
    check(len({r["opening"] for r in supply[3:]}) == 1, "Стартовые состояния с машиной")
    check(len({(r["opening"], r["prefix"]) for r in natural}) == 1, "Обычная партия")
    for r in natural:
        check(sum(r["reasons"].values()) == r["ticks"]-r["start"] > 0, "Интервал N")
        check(sum(r["cashBook"].values()) == r["cash"]-r["before"]["moneyMinor"], "Касса N")
        check(r["cashBook"].get("CapitalSettlement", 0) == r["gross"], "Выручка N")
    result = [supply_row(r) for r in supply]
    a, b = [r for r in supply if r["id"] in {"R7c", "R7u"}]
    changes = {k for k in a if a[k] != b[k]}
    check(changes == {"id", "decisions", "hash", "controllers", "tape"}, "Сравнение Urgent")
    writer = csv.DictWriter(sys.stdout, fieldnames=result[0].keys(), lineterminator="\n")
    writer.writeheader()
    writer.writerows(result)
    print("Тики без повтора и прерванной проверки",sum(r["ticks"] for r in rows),file=sys.stderr)


if __name__ == "__main__":
    main()

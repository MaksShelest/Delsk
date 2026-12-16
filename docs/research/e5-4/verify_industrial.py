"""Проверка окон E5.4 в JSON серии или каталоге полного экспорта Runner."""
import argparse
from bisect import bisect_left
from collections import Counter, defaultdict
import csv
import gzip
import json
from pathlib import Path


def check(condition, message):
    if not condition:
        raise ValueError(message)


def verify_windows(doc, pilot=False):
    """Проверить непересечение простоев, баланс работников, денег и показателей линий."""
    data = doc["industrial"]
    check(data and data.get("windows"), "Нет данных industrial.windows")
    windows = data["windows"]
    previous = windows[0]["startTick"]
    first = windows[0]["actors"]
    totals = defaultdict(Counter)
    line_totals = defaultdict(Counter)
    cash = {}
    for w in windows:
        end = w["endTick"]
        n = end - previous
        check(w["startTick"] == previous and 0 < n <= 1000, f"Разрыв на t{end}")
        check(first.keys() == w["actors"].keys(), f"Состав на t{end}")
        check(0 <= w["fundedVacancyTicks"] <= w["openVacancyTicks"], f"Вакансии на t{end}")
        staff = 0
        for actor, row in w["actors"].items():
            where = f"t{end}, участник {actor}"
            values = {k: v for k, v in row.items() if isinstance(v, int)}
            check(min(values.values()) >= 0, f"Отрицательный счётчик, {where}")
            staff += row["staffTicks"]
            check(row["workingTicks"] + row["retainedTicks"] == row["staffTicks"], f"Смена, {where}")
            check(row["productionWorkingTicks"] <= min(row["workingTicks"], row["productionStaffTicks"])
                  and row["productionPayrollMinor"] <= row["payrollMinor"], f"Работа в цехах, {where}")
            check(max(row["ownerDrivingTicks"], row["ownerLoadedTicks"]) <= row["ownerTravelTicks"]
                  and sum(row[k] for k in ("ownerTravelTicks", "ownerHandlingTicks", "ownerSaleTicks",
                                          "ownerHarvestTicks")) <= n, f"Личная занятость, {where}")
            check(row["equipmentWorkTicks"] <= row["equipmentTicks"], f"Техника, {where}")
            check((pilot or row["productSalesMinor"] <= row["externalSalesMinor"] + row["internalSalesMinor"])
                  and row["externalSalesMinor"] + row["internalSalesMinor"]
                  <= row["incomeMinor"], f"Оплата товаров, {where}")
            if actor in cash:
                check(cash[actor] + row["incomeMinor"] - row["spendingMinor"] == row["cashMinor"],
                      f"Денежный поток, {where}")
            cash[actor] = row["cashMinor"]
            idle = row["lineTicks"] - row["advancedTicks"]
            check(idle == sum(row["idleReasons"].values()) == sum(row["idleCauses"].values()),
                  f"Длительность простоя, {where}")
            check(idle >= row["starvedTicks"], f"Дефицит, {where}")
            totals[actor].update(values)
            if pilot:
                continue
            check(row["starvedTicks"] == sum(row["missingItems"].values()), f"Состав дефицита, {where}")
            lines = row["lines"].values()
            for k in ("lineTicks", "advancedTicks", "workPoints"):
                check(row[k] == sum(line[k] for line in lines), f"{k}, {where}")
            for ident, line in row["lines"].items():
                check(str(data["stops"][ident]["actor"]) == actor, f"Владелец линии {ident}, {where}")
                line_totals[ident].update(line)
                check(line["workPoints"] <= 100 * line["advancedTicks"] <= 100 * line["lineTicks"] <= 100 * n,
                      f"Мощность, {where}")
                for key in ("openOrder", "contract"):
                    check(line[key + "AdvancedTicks"] <= min(line["advancedTicks"], line[key + "Ticks"])
                          and line[key + "Ticks"] <= line["lineTicks"], f"Спрос {key}, {where}")
        if not pilot:
            check(staff + w["netRecruitment"] + w["unemployedTicks"] == w["populationTicks"],
                  f"Баланс населения на t{end}")
        previous = end
    check(previous == doc.get("ticks", doc.get("tick")), "Неверная граница последнего окна")
    for line, stop in data["stops"].items():
        check(stop["longestTicks"] >= stop["currentTicks"] and 60 * stop["longEpisodes"] <= stop["longEpisodeTicks"],
              f"Эпизоды, линия {line}")
        if not pilot:
            counts = line_totals[line]
            idle = counts["lineTicks"] - counts["advancedTicks"]
            check(max(stop["longestTicks"], stop["longEpisodeTicks"]) <= idle
                  and (stop["longestTicks"] < 60) == (stop["longEpisodes"] == 0),
                  f"Длительность серий простоя, линия {line}")
            check(sum(stop["longestCauses"].values()) == stop["longestTicks"]
                  and sum(stop["currentCauses"].values()) == stop["currentTicks"], f"Состав пауз, линия {line}")
    # Второй путь подсчёта серии использует все проводки однократно в конце сессии.
    for actor, result in doc.get("actors", {}).items():
        if "metrics" not in result:
            continue
        m = result["metrics"]
        for field, event in (("outputUnits", "output"), ("batches", "n.ProductionCompleted"),
                             ("incomeMinor", "in"), ("spendingMinor", "out"), ("energyMinor", "out.Energy")):
            check(totals[actor][field] == m.get(event, 0), f"Серия, участник {actor}, {field}")
    return line_totals


def stop_rows(name, doc, totals):
    for line, counts in totals.items():
        pause = doc["industrial"]["stops"][line]
        first = pause.get("longestStart")
        n = counts["lineTicks"]
        yield dict(run=name, actor=pause["actor"], line=line, **counts,
                   progressPct=round(100 * counts["advancedTicks"] / n, 2),
                   technicalPct=round(counts["workPoints"] / n, 2),
                   idleTicks=n - counts["advancedTicks"], longEpisodes=pause["longEpisodes"],
                   longEpisodeTicks=pause["longEpisodeTicks"], currentTicks=pause["currentTicks"],
                   longestTicks=pause["longestTicks"], longestStart=first,
                   longestEnd=None if first is None else first + pause["longestTicks"] - 1,
                   **{"longest." + k: v for k, v in sorted(pause["longestCauses"].items())})


def verify_export(root, doc):
    """Независимая сверка с физическим выпуском, добычей и проводками по всем участникам."""
    def read(name):
        return json.loads((root / name).read_text(encoding="utf-8"))

    summary = read("summary.json")
    check(doc["stateHash"] == summary["stateHash"] and doc["tick"] == summary["tick"], "Идентичность мира")
    world = read("final-state.json")
    owners = {p["accountId"]["value"]: str(p["id"]["value"]) for p in world["participants"]}
    wages = next(a["id"]["value"] for a in world["accounts"] if a["kind"] == "WagesSink")
    windows = doc["industrial"]["windows"]
    ends = [w["endTick"] for w in windows]
    sums = defaultdict(Counter)

    def entries(name):
        with (root / name).open(encoding="utf-8") as file:
            for row in map(json.loads, file):
                if windows[0]["startTick"] < row["tick"] <= ends[-1]:
                    yield bisect_left(ends, row["tick"]), row

    for index, row in entries("ledger.jsonl"):
        debit, credit = row["debitAccount"]["value"], row["creditAccount"]["value"]
        value = row["amountMinor"]
        if debit in owners:
            spending = sums[index, owners[debit]]
            spending["spendingMinor"] += value
            if credit == wages:
                spending["payrollMinor"] += value
        if credit in owners:
            income = sums[index, owners[credit]]
            income["incomeMinor"] += value
            if row["reason"] in ("DeliveryPayment", "PickupPayment", "ProvincialOutputPurchase", "CapitalSettlement"):
                income["paid"] += value
    for index, event in entries("events.jsonl"):
        if event["type"] not in ("ProductionCompleted", "HarvestCompleted", "EquipmentCycleCompleted"):
            continue
        key = "outputUnits" if event["type"] == "ProductionCompleted" else "extracted"
        sums[index, str(event["actorId"]["value"])][key] += event["quantity"]
    for index, w in enumerate(windows):
        for actor, row in w["actors"].items():
            totals = sums[index, actor]
            observed = dict(row, extracted=row["manualUnits"] + row["machineUnits"],
                            paid=row["externalSalesMinor"] + row["internalSalesMinor"])
            for name in ("spendingMinor", "incomeMinor", "payrollMinor", "paid", "outputUnits", "extracted"):
                check(totals[name] == observed[name], f"Журнал t{ends[index]}, участник {actor}, {name}")


def documents(path):
    if path.is_dir():
        yield path.name, json.loads((path / "economy-diagnostics.json").read_text(encoding="utf-8"))
    elif path.name.endswith(".jsonl.gz"):
        with gzip.open(path, "rt", encoding="utf-8") as file:
            for row in map(json.loads, file):
                yield row["run"], row
    else:
        yield path.stem, json.loads(path.read_text(encoding="utf-8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pilots", action="store_true", help="Учитывать ранние форматы архива E5.4")
    parser.add_argument("--stops", type=Path, help="Сохранить длительные простои по линиям полной схемы в CSV")
    parser.add_argument("paths", nargs="+", type=Path)
    args = parser.parse_args()
    stops = []
    for path in args.paths:
        for name, doc in documents(path):
            try:
                if args.pilots and name.startswith("base-") and doc.get("industrial") is None:
                    print(name, "E5.3 без промышленных окон, пропуск")
                    continue
                pilot = args.pilots and name.startswith(("screen-", "p3-", "p4-"))
                lines = verify_windows(doc, pilot)
                if args.stops and not pilot:
                    stops.extend(stop_rows(name, doc, lines))
                if path.is_dir():
                    verify_export(path, doc)
            except (KeyError, ValueError, TypeError, IndexError, StopIteration) as error:
                raise SystemExit(f"{name} — {error}") from error
            print(name, "пилот" if pilot else "полная схема", len(doc["industrial"]["windows"]),
                  doc.get("hash", doc.get("stateHash")))
    if args.stops:
        if not stops:
            raise SystemExit("Нет линий с полной схемой для отчёта")
        with args.stops.open("w", encoding="utf-8", newline="") as output:
            keys = dict.fromkeys(k for row in stops for k in row)
            table = csv.DictWriter(output, fieldnames=keys, lineterminator="\n")
            table.writeheader()
            table.writerows(stops)

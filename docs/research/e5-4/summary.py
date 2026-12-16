"""Перестроить читаемые таблицы из CSV. Сначала report.py и votes.py."""
import csv
from collections import defaultdict
from pathlib import Path
from statistics import mean, median

ROOT = Path(__file__).resolve().parent
NAMES = {"dairy": "Молоко", "materials": "Щебень", "food": "Мука", "woodworking": "Доски"}
MONEY = set("sales cash available capital change aid payrollMinor externalSalesMinor internalSalesMinor operatingProxy "
            "income spending logisticsMinor investment energyMinor road hiring importsMinor marketBuys initial "
            "inflow outflow money".split())
PAGES = []


def read(name):
    with (ROOT / (name + ".csv")).open(encoding="utf-8") as file:
        return list(csv.DictReader(file))


def num(x, key="", digits=None):
    if x is None or x == "":
        return "—"
    value = float(x)
    if key in MONEY:
        value /= 100
        digits = 2
    if digits is None:
        digits = 0 if value.is_integer() else 2
    return f"{value:,.{digits}f}".replace(",", " ").replace(".", ",")


def cells(row, keys):
    return [num(row.get(k), k) for k in keys.split()]


def table(labels, data):
    labels = labels.split("|")
    PAGES.append("| " + " | ".join(labels) + " |")
    PAGES.append("|---|" + "---:|"*(len(labels)-1))
    for row in data:
        assert len(row) == len(labels), (row, labels)
        PAGES.append("| " + " | ".join(str(x) for x in row) + " |")
    PAGES.append("")


def para(text):
    PAGES.extend([text, ""])


def world_table(rows, labels, keys):
    table("Мир|" + labels, ([x["run"], *cells(x, keys)] for x in rows))


def industries(group):
    data = defaultdict(dict)
    for r in read("industries"):
        if r["group"] == group:
            data[r["industry"]][r["key"]] = r

    def pair(row, key):
        return " / ".join(num(row[key][k], key) for k in ("mean", "median"))

    def event(row, key):
        r = row[key]
        return f'{r["observed"]}/{r["n"]}' + (" · " + num(r["median"]) if int(r["observed"]) else "")

    table("Отрасль|Миров|NPC|Выпуск|Сбыт, шт.|Партии|Загрузка, %|Без сырья, %|Путь, %",
          ([NAMES[k], v["output"]["worlds"], v["output"]["n"],
            *(pair(v, x) for x in "output sold batches utilization starvationPct travelPct".split())]
           for k, v in data.items()))
    table("Отрасль|Выручка|Все приходы|Гранты|Списания|Поток|Опер. остаток|Капитал|Свободно",
          ([NAMES[k], *(pair(v, x) for x in "sales income aid spending change operatingProxy capital available".split())]
           for k, v in data.items()))
    table("Отрасль|II|III|IV|V|Грузовик|Добытчик|Рейсы|Мех. добыча, шт.",
          ([NAMES[k], *(event(v, x) for x in "II III IV V car machine".split()), pair(v, "trips"), pair(v, "machineUnits")]
           for k, v in data.items()))


def politics(rows):
    votes = defaultdict(dict)
    for v in read("votes"):
        votes[v["run"]][v["tick"]] = (bool(v["winner"]), int(v["total"]), int(v["population"]), int(v["unemployed"]))
    for x in rows:
        v = list(votes[x["run"]].values())
        if v:
            yield [x["run"], len(v), sum(w[0] for w in v), min(w[1] for w in v), max(w[1] for w in v),
                   num(mean(w[2]-w[3] for w in v)), v[-1][2], v[-1][3]]


def main():
    worlds = {x["run"]: x for x in read("worlds")}
    rows = [x for k, x in worlds.items() if k[0].isupper()]
    sample = [x for x in rows if x["run"][0] in "DH" and x["run"].endswith("-3-10000")]
    selection = [worlds["control-1.1"], *rows]
    para("# E5.4. Сравнительные таблицы")
    para("[Выводы](README.md) · [Обозначения и метод](protocol.md) · [Все миры и хеши](worlds.csv) · "
         "[По владельцам](participants.csv) · [Окна](periods.csv) · [По цехам](stops.csv)")
    para("В таблицах деньги в монетах. В исходных CSV — в рублях. Прочерк означает, что события или измерения нет. "
         "Человек с правом голоса не ведёт хозяйство. Все хозяйства используют обычные правила. "
         "D — отладочные старты, H — отложенные, Z — повтор старой проверки, X — проверка очереди на том же seed, B — другая карта, S — Strategic E3, R — ротация отраслей.")
    para("## Дистанция и цена результата")
    para("Числа в обозначении мира задают seed, число NPC и горизонт. В R первая цифра обозначает перестановку на seed 42. "
         "Одна строка равна одному прохождению. В коротком и длинном D42 совпадает старт.")
    world_table(selection, "Первый платёж|Партии|Выпуск|Продано|Выручка|Работа, %|Мощность, %|Нехватка входов, %|II|III|IV|V",
                "firstPaid batches output sold sales utilization technicalPct starvationPct II III IV V")
    world_table(selection, "Платных смен в среднем|Ждут|В штате, %|Работают, %|Без работы, %|Население в конце|В штате в конце|Оплата",
                "workingMean retainedMean rosterPct employmentPct unemployedPct population active payrollMinor")
    world_table(selection, "Тележка, рейсы|Машин|Рейсы|Добытчиков|Ручная добыча|Машинная|В пути, %|Ожидание макс.|На финише",
                "cartTrips cars trips machines manualUnits machineUnits travelPct maxWait endWait")
    world_table(selection, "Гранты|Внешние продажи|Местные|Куплено у игроков|Импорт|Вложения|Поток|Опер. остаток|Капитал|Свободно",
                "aid externalSalesMinor internalSalesMinor marketBuys importsMinor investment change operatingProxy capital available")
    para("Опер. остаток — приближение по денежным статьям E5.3. Цена покупки активов, возврат обязательств и "
         "стоимость непроданных запасов влияют на разные столбцы. Подробные границы показателя приведены в методике.")
    world_table(selection, "Счета в начале|Внешний приток|Внешний отток|Счета в конце|Наличные NPC|Заявки NPC|Лоты NPC|Услуги",
                "initial inflow outflow money cash bids lots services")
    para("## Насколько устойчив результат")
    para("При равном весе каждого естественного города на тракте с тремя Medium за 10 000 тиков "
         f"получается {len(sample)} стартов. В H нет подбора. Среднее по городам и сводная загрузка всех линий "
         "используют разные веса.")
    comparisons = []
    for group, subset in [("D", [r for r in sample if r["run"].startswith("D")]),
                          ("H", [r for r in sample if r["run"].startswith("H")]), ("D + H", sample)]:
        for key, label in [("utilization", "Работа, %"), ("starvationPct", "Без входов, %"),
                           ("employmentPct", "Работающие, %"), ("batches", "Партии"), ("sales", "Выручка"),
                           ("cars", "Машины"), ("internalSalesMinor", "Внутренние продажи")]:
            vals = [float(r[key]) for r in subset]
            if not vals:
                continue
            comparisons.append([group, label, len(vals), *(num(f(vals), key) for f in (mean, median, min, max))])
    table("Группа|Показатель|Миров|Среднее|Медиана|Мин.|Макс.", comparisons)
    para("## Стадии")
    para("Показаны отдельные интервалы. Число работающих и ожидающих усредняется по тикам мира. "
         "Работа здесь означает долю тиков с достигнутым прогрессом. Техническая отдача учитывает неполный состав смен.")
    table("Мир|С тика|По тик|Работа, %|Техн., %|Без входов, %|Работают|Ждут|Партии|Внешние|Местные|Рейсы|Путь, %",
          ([a["run"], *cells(a, "start end progressPct technicalPct starvationPct workingMean retainedMean batches "
            "externalSalesMinor internalSalesMinor trips travelPct")] for a in read("periods")
           if a["run"] in {"control-1.1", "D42-3-30000", "D43-3-20000", "D42-10-10000"}))
    para("## Отрасли")
    para("В каждой паре сначала среднее, затем медиана. В колонках уровней и покупок указаны доля участников, "
         "достигших события, и медианный тик только для достигших. Рейсы и добыча включают нули. "
         "Минимумы, максимумы и численности по каждому показателю доступны в [industries.csv](industries.csv).")
    para("### Естественное распределение на тракте, 3 Medium, 10 000 тиков")
    industries("ordinary")
    para("### Четыре расстановки с одним seed 42")
    industries("position")
    para("## Выборы")
    para("В [votes.csv](votes.csv) каждая строка соответствует бюллетеню. Здесь каждый тур учитывается один раз. "
         "Победа требует строго больше половины всего веса. После победы симуляция продолжается.")
    table("Мир|Туров|Есть большинство|Вес мин.|Вес макс.|Работников в среднем|Население в последний тур|Без места тогда",
          politics(selection))
    para("## Повтор после устранения остановок при расширении")
    para("Слева p6, справа итоговая реализация. Сопоставлены одинаковые условия. "
         "Независимые проверочные серии имеют разные seed и сравниваются отдельно. Совпадение хешей означает одинаковый мир к концу горизонта.")
    def paired():
        for r in rows:
            if r["run"].startswith(("H", "X")):
                continue
            old = worlds["p6-"+r["run"].replace("Z", "H")]
            result = [" → ".join(num(w[k], k) for w in (old, r)) for k in
                      ("maxWait", "endWait", "batches", "sales", "internalSalesMinor", "utilization")]
            yield [r["run"], *result, "да" if old["hash"] == r["hash"] else "нет"]
    table("Мир|Ожидание макс.|На финише|Партии|Выручка|Местные|Работа, %|Хеш совпал", paired())
    para("## Охват")
    def totals():
        groups = defaultdict(list)
        for k, w in worlds.items():
            groups["Итог" if k[0].isupper() else k.split("-")[0]].append(w)
        for k, g in [*groups.items(), ("Все", list(worlds.values()))]:
            yield [k, len(g), *(num(sum(int(w[x]) for w in g)/divisor, digits=0 if divisor == 1 else 1)
                                 for x, divisor in [("ticks", 1), ("ms", 1000), ("cpuMs", 1000)])]
    table("Серия|Запусков|Тиков|Сумма длительностей, с|CPU, с", totals())
    para("Длительности одновременных процессов перекрываются. Хеши и пиковая память каждого запуска указаны в исходных данных. "
         "Ветви одной позиции, полные экспорты и прерванные пробы в эти суммы не входят.")
    (ROOT / "results.md").write_text("\n".join(PAGES), encoding="utf-8")


if __name__ == "__main__":
    main()

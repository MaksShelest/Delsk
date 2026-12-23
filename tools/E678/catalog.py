"""Снимок входов и калькуляция прейскуранта. Все суммы до вывода в сотых."""

from collections import Counter, defaultdict
from pathlib import Path
import csv
import json
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
DOC = ROOT / "docs/research/e6-7-8"
PREV = DOC.parent / "e6-7-7/data"
DATA = DOC / "data"
sys.path.insert(0, str(ROOT / "scripts"))
from research_chains import Chains, PACK, GROUPS


def load(file):
    return json.loads(Path(file).read_text(encoding="utf-8"))


def dump(file, obj):
    Path(file).write_text(json.dumps(obj, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def read(file):
    with Path(file).open(encoding="utf-8") as f:
        return list(csv.DictReader(f))


def write(file, rows):
    rows = list(rows)
    assert rows
    with Path(file).open("w", encoding="utf-8", newline="") as f:
        w = csv.DictWriter(f, list(dict.fromkeys(k for row in rows for k in row)), lineterminator="\n")
        w.writeheader()
        for row in rows:
            w.writerow(
                {
                    k: json.dumps(v, sort_keys=True, separators=(",", ":"))
                    if isinstance(v, (list, dict))
                    else round(v, 5)
                    if isinstance(v, float)
                    else v
                    for k, v in row.items()
                }
            )


def up(x, d):
    return (x + d - 1) // d


def goods(xs):
    return {x["itemId"]: x["quantity"] for x in xs}


def total(xs, price):
    return sum(price[k] * v for k, v in xs.items())


def extract(folder, dest):
    """Только используемые параметры, без выгрузки мира и личных настроек."""
    profile = load(folder / "series/profiles/real-v1-14.json")
    d = load(folder / "out/catalog.json")
    assert d["population"] == 80 and d["seed"] == 42 and profile["id"] == "real-economy-v1-14"
    c = Chains(profile)
    rules = c.world["rules"]
    catalog = []
    for r in d["recipes"]:
        plant, _, v = c.installation(r)
        # В живом городе AvailableTechnology ограничена уровнем здания.
        level = plant["levels"][v["technologyLevel"] - 1]
        xp = next(
            a["xpPerUnit"]
            for b in rules["development"]["industries"]
            for a in b["products"]
            if a["recipeId"] == r["id"]
        )
        catalog.append(
            dict(
                id=r["id"],
                base=v["baseRecipe"],
                industry=plant["id"],
                item=r["outputItem"],
                inputs=goods(r["inputs"]),
                q=r["outputQuantity"],
                ticks=r["fullStaffTicks"],
                baseTicks=r["baseFullStaffTicks"],
                staff=r["requiredStaff"],
                minimum=r["minimumStaff"],
                energy=r["energyPerBatchMinor"],
                version=v["version"],
                level=level["level"],
                technology=v["technologyLevel"],
                xp=xp,
                capacity=level["inputCapacity"],
            )
        )
    nodes = Counter(
        (
            x["itemId"],
            x["rules"]["public"],
            x["rules"]["capacity"],
            x["rules"]["regenerationQuantity"],
            x["rules"]["regenerationTicks"],
            x["rules"]["purchasePriceMinor"],
        )
        for x in d["resourceNodes"]
    )
    construction = []
    for b in d["buildingTypes"]:
        for x in b["levels"]:
            construction.append(
                dict(
                    industry=b["id"],
                    level=x["level"],
                    materials=goods(x["materials"]),
                    site=len(x.get("footprint", b["footprint"])),
                    cost=x["priceMinor"],
                    ticks=x.get("constructionTicks", 0),
                    slots=x.get("workshopSlots", 0),
                    capacity=x["inputCapacity"],
                    output=x["outputCapacity"],
                )
            )
    assert len(catalog) == 102 and len(c.raw) == 12 and len(c.price) == 47
    terms = {}
    for k in c.price:
        group = next((key for key, values in GROUPS.items() if k in values.split()), "parts")
        terms[k] = [c.industry[group + suffix] for suffix in ("Buy", "Sell")]
    data = dict(
        terms114=terms,
        price=c.price,
        volume=c.volume,
        importAsk=c.imports,
        export={k: c.bid(k) for k in c.price},
        terminal=load(folder / "out/terms.json"),
        construction=construction,
        modernization=c.upgrades,
        outfit=c.world["buildingTypes"][2]["workshopOutfit"],
        plot=c.world["plotPriceMinor"],
        parcelCells=len(d["layout"]["industrialLots"][0]["cells"]),
        fleet=rules["fleet"]["models"],
        rigs=c.world["equipmentTypes"],
        wage=c.wage,
        industry=c.industry,
        nodes=[list(k) + [v] for k, v in sorted(nodes.items())],
        expansion=rules["development"]["expansionXp"],
        exchange=d["capitalDemand"],
    )
    dump(dest / "inputs.json", data)
    write(dest / "recipes114.csv", catalog)


def payroll(n, ticks, nominal=5, remainder=0):
    return divmod(((nominal * 10000 + 75) // 150) * n * ticks + remainder, 100)


def parts(level, cfg):
    return {k: level - i for i, k in enumerate(cfg["service"]["materials"]) if level > i}


def variants(current, cfg):
    adjusted = []
    for source in current + [
        dict(r, base=name, id=name + r["id"][8:], industry=industry)
        for name, industry in [("glass_box", "materials"), ("plastic_box", "chemical")]
        for r in current
        if r["base"] == "make_box"
    ]:
        r = source.copy()
        inputs, q, ticks = cfg["formulas"][r["base"]]
        v = r["version"] - 1
        b = up(ticks * (2, 9, 5)[v], 2)
        r.update(
            inputs={k: n * (1, 4, 2)[v] for k, n in inputs.items()},
            q=q * (1, 5, 3)[v],
            baseTicks=b,
            ticks=(b * 150 + 50) // 100,
            energy=b * 2,
        )
        adjusted.append(r)
    return adjusted


class Model:
    def __init__(self, path=HERE / "design.json"):
        self.cfg = load(path)
        if self.cfg["active"] or (self.cfg["Xminor"], self.cfg["ticksPerMinute"]) != (1000, 60):
            raise ValueError("Ожидается изолированный профиль и утверждённые единицы")
        if self.cfg["tax"] != {"b2b": 1, "retail": 5, "wages": 5}:
            raise ValueError("Эта версия воспроизводит утверждённые ставки")
        self.src = load(HERE / "inputs.json")
        self.vol = self.src["volume"]
        self.resources = {r["item"]: r for r in read(PREV / "resources.csv")}
        self.old = [
            {k: (v if k in ("id", "base", "item", "industry") else json.loads(v)) for k, v in r.items()}
            for r in read(HERE / "recipes114.csv")
        ]
        self.new = variants(self.old, self.cfg)
        self.base = [r for r in self.new if r["version"] == 1]
        self.category = {k: "raw" for k in self.vol}
        for r in self.base:
            self.category[r["item"]] = (
                "tech"
                if r["item"] in self.cfg["techItems"]
                else "multi"
                if len(r["inputs"]) > 1
                else "simple"
            )
        self.category["cement"] = "simple"
        self.category["soda"] = "simple"
        self.price = self.solve()
        self.bid = {k: p * self.cfg["terms"][self.category[k]][0] // 100 for k, p in self.price.items()}
        self.ask = {k: up(p * self.cfg["terms"][self.category[k]][1], 100) for k, p in self.price.items()}

    def cost(self, r, price, old=False, load=None, legacy_pack=False):
        u = load or self.cfg["designLoad"]
        wage = payroll(r["staff"], r["ticks"], self.src["wage"])[0]
        wear = total(parts(r["level"], self.cfg), price)
        t = r["ticks"]
        # Удельные резервы затрат округляем вверх, сами списания дискретны.
        if old:
            upkeep = up(wear * t * (160 * u + 2000), 100000 * u)
        else:
            s = self.cfg["service"]
            upkeep = up(wear * t * (1000 * u + s["idlePermille"] * (100 - u)), s["interval"] * 1000 * u)
        item = r["item"]
        pack = (
            up(r["q"] * price["box"], PACK[item])
            if (legacy_pack or old) and item in PACK and r["level"] >= 2
            else 0
        )
        freight = self.cfg["logistics"]["feeMinorPerVolume"] * (
            total(r["inputs"], self.vol) + r["q"] * self.vol[item]
        )
        return dict(
            material=total(r["inputs"], price),
            payroll=wage,
            energy=r["energy"],
            service=upkeep,
            packing=pack,
            freight=freight,
        )

    def solve(self):
        # Итерация с нижней границы, включая обратные связи через комплект ТО.
        cfg = self.cfg
        p = dict.fromkeys(self.vol, 1)
        p.update(cfg["importOnly"])
        for k, r in self.resources.items():
            n = 50 // self.vol[k]
            ticks = 2 * int(r["walk"]) + 2 * n + 2 * up(n * self.vol[k], 10)
            p[k] = up(cfg["targetMinor"]["hand"] * ticks * 100, 60 * n * (100 - cfg["tax"]["b2b"]))
        for step in range(100):
            next_p = p.copy()
            proposals = defaultdict(list)
            for r in self.base:
                k = r["item"]
                cat = self.category[k]
                cost = sum(self.cost(r, p).values())
                margin = up(cfg["targetMinor"][cat] * r["ticks"] * 100, 60 * cfg["designLoad"])
                # Минимум покрытия на нейтральном экспорте и целевой чистый доход на локальной полке.
                unit = up((cost + margin) * 100, r["q"] * (100 - cfg["tax"]["retail"]))
                export = up(
                    up((cost + 1) * 100, r["q"] * (100 - cfg["tax"]["retail"])) * 100, cfg["terms"][cat][0]
                )
                proposals[k].append(max(unit, export))
            for k, options in proposals.items():
                next_p[k] = max(options) if k != "box" else sorted(options)[1]
            if next_p == p:
                self.iterations = step + 1
                return p
            p = next_p
        raise ArithmeticError("Нет сходимости прейскуранта")

    def emit(self, dest):
        cfg = self.cfg
        terms = {r["itemId"]: r for r in self.src["terminal"]}
        prices = []
        for k in sorted(self.price):
            t = terms[k]
            cat = self.category[k]
            prices.append(
                dict(
                    item=k,
                    category=cat,
                    volume=self.vol[k],
                    source="harvest"
                    if k in self.resources
                    else "external"
                    if k in cfg["importOnly"]
                    else "production",
                    base114=self.src["price"][k],
                    bid114=self.src["export"][k],
                    ask114=self.src["importAsk"][k],
                    ask42=t["unitPriceMinor"],
                    lot=t["package"],
                    refresh=t["refreshTicks"],
                    local=self.price[k],
                    bid=self.bid[k],
                    ask=self.ask[k],
                    atDoor=up(self.ask[k] * 104, 100),
                    b2bNet=self.price[k] * 99 // 100,
                )
            )
        write(dest / "prices.csv", prices)
        write(dest / "recipes115.csv", self.new)
        dump(
            dest / "candidate-1.15.json",
            dict(
                **cfg,
                derivesFrom="real-economy-v1-14",
                nameOverrides={"pastry": "Булочки"},
                priceIterations=self.iterations,
                prices={r["item"]: {k: r[k] for k in ("category", "local", "bid", "ask")} for r in prices},
                recipes=self.new,
            ),
        )


if __name__ == "__main__":
    if len(sys.argv) > 1:
        extract(Path(sys.argv[1]), HERE)
    m = Model()
    m.emit(DATA)
    print(m.iterations, m.price)

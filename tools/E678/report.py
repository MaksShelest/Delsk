"""Сводки по собственникам, сопоставление целей и относительный эффект."""

from statistics import mean
import json
from catalog import DATA, read, write, up
from chains import unit_rows, pct

GOALS = {
    "loadPct": (40, 70),
    "satisfiedPct": (90, 100),
    "localPct": (70, 90),
    "spendPct": (60, 70),
    "b2bPct": (20, 35),
    "importPct": (10, 25),
}
NAMES = dict(
    woodworking="Деревообработка",
    metallurgy="Металлургия",
    materials="Стройматериалы",
    food="Пищевая",
    dairy="Молочная",
    machinery="Машиностроение",
    chemical="Нефтехимия",
    electronics="Электроника",
)


def targets(dest):
    engine = read(DATA / "engine_runs.csv")
    for k, (lo, hi) in GOALS.items():
        field = "activePct" if k == "loadPct" else k
        vals = {arm: mean(float(x[field]) for x in engine if x["arm"] == arm) for arm in "ABCE"}
        baseline = vals["A"]
        for arm, value in vals.items():
            yield dict(
                source="engine",
                arm=arm,
                metric=k,
                A=baseline,
                min=lo,
                max=hi,
                value=value,
                deltaPP=value - baseline,
                relativePct=pct(value - baseline, baseline),
                toBandPP=max(lo, min(hi, value)) - value,
            )
        items = read(dest / "experiments.csv") + [
            r for r in read(dest / "sensitivity.csv") if r["vary"] == "localService"
        ]
        items.append(read(dest / "portfolios.csv")[0])
        for r in items:
            if r["status"] != "ok":
                continue
            v = float(r[k])
            yield dict(
                source="model",
                arm="P" if "mill" in r else "H2" if r.get("vary") else r["arm"],
                metric=k,
                A=baseline,
                min=lo,
                max=hi,
                value=v,
                deltaPP=v - baseline,
                relativePct=pct(v - baseline, baseline),
                toBandPP=max(lo, min(hi, v)) - v,
            )


def sectors(dest):
    old = read(DATA / "engine_firms.csv")
    h = read(dest / "independence.csv")
    alt = read(dest / "service_firms.csv")
    for a in dict.fromkeys(x["firm"] for x in h):
        row = {"sector": a}
        for arm in "ABCE":
            cases = [x for x in old if x["arm"] == arm and json.loads(x["portfolio"]) == [a]]
            row[arm + "N"] = len(cases)
            for k in ("beforeInvestment", "afterAllAid", "conservative"):
                row[arm + "_" + k] = mean(int(x[k]) for x in cases) / 10000 if cases else None
        for mode, group in [
            ("noLocal", [x for x in h if x["local"] == "0"]),
            ("H", [x for x in h if x["local"] == "1"]),
            ("H2", alt),
        ]:
            data = [x for x in group if x["firm"] == a]
            if len(data) != 6:
                continue
            gain = sum(int(x["change"]) for x in data)
            row[mode] = gain / 10000
            row[mode + "_load"] = sum(int(x["lineTicks"] or 0) for x in data) / 60 if a in NAMES else None
            row[mode + "_owner"] = sum(int(x["ownerTicks"]) for x in data)
            row[mode + "_truck"] = sum(int(x["truckTicks"]) for x in data)
            row[mode + "_minCash"] = min(int(x["minCash"]) for x in data)
            row[mode + "_assets"] = int(data[0]["assets"])
            row[mode + "_ROCpct"] = pct(
                gain, int(data[0]["assets"]) + int(data[0]["cash"]) - int(data[0]["change"])
            )
        yield row


def entry(m):
    for r, x in zip(m.new, unit_rows(m)):
        low = x["minimumCash"] + 3000
        lack = max(0, low - m.cfg["finance"]["startMinor"])
        t = m.cfg["contractTicks"]
        count = up(lack, t * 1000 // 60)
        # Условная оценка опыта по продукции доступной ранее, в тех же единицах отрасли.
        first = [v for v in m.base if v["industry"] == r["industry"] and v["level"] == 1]
        rate = max(first, key=lambda v: v["q"] * v["xp"] / v["ticks"])
        batches = up(x["xpRequired"], rate["q"] * rate["xp"])
        yield dict(
            id=x["id"],
            sector=x["industry"],
            cart=3000,
            start=low,
            shortfall=lack,
            contracts=count,
            earnTicks=count * (t + 40),
            commission=x["commission"],
            xp=x["xpRequired"],
            prior=rate["id"],
            priorBatches=batches,
            priorProduct=batches * rate["q"],
            priorTicks=batches * rate["ticks"],
            assets=x["fixed"],
            alreadyInstalled=x["working"],
            second=x["expansionCash"],
            minVolumeAt5000=up(x["fixed"], x["profit"]) * r["q"] if x["profit"] > 0 else None,
        )


def chart(dest, items):
    s = [
        '<svg xmlns="http://www.w3.org/2000/svg" width="920" height="486" viewBox="0 0 920 486" role="img">',
        "<title>Загрузка отраслей в двух моделях за 6000 тиков</title>",
        '<rect width="920" height="486" rx="14" fill="#fafbfc"/>',
        '<g font-family="DejaVu Sans, sans-serif" fill="#182c43" font-size="16">',
        '<text x="24" y="38" font-size="22" font-weight="bold">Доля рабочего времени линии, %</text>',
        '<text x="24" y="67">H · ТО из терминала</text><text x="253" y="67" fill="#00736a">H2 · ТО с местного рынка или из терминала</text>',
        '<rect x="464" y="104" width="171" height="335" fill="#daedd9"/>',
    ]
    for v in (0, 20, 40, 70, 90, 100):
        x = 236 + v * 5.7
        s.extend(
            [
                f'<text x="{x}" y="98" text-anchor="middle" font-size="14">{v}</text>',
                f'<path d="M{x} 104v335" stroke="#bfcbd1" stroke-dasharray="3,4"/>',
            ]
        )
    for i, r in enumerate(a for a in items if a["sector"] in NAMES):
        y = i * 42 + 125
        s.append(f'<text x="24" y="{y + 5}">{NAMES[r["sector"]]}</text>')
        for dy, key, color in [(-6, "H", "#243f63"), (6, "H2", "#00736a")]:
            v = r[key + "_load"]
            s.extend(
                [
                    f'<rect x="236" y="{y + dy - 5}" width="{v * 5.7:.3f}" height="9" fill="{color}"/>',
                    f'<text x="833" y="{y + dy + 4}" font-size="12" fill="{color}">{v:.2f}</text>',
                ]
            )
    s.extend(
        [
            '<text x="24" y="468" font-size="14">Расчёт · 200 жителей, 10 владельцев. Зелёная полоса обозначает ориентир 40–70%.</text>',
            "</g></svg>",
        ]
    )
    (dest / "sectors.svg").write_text("\n".join(s) + "\n", encoding="utf-8")


def run(m, dest):
    rows = list(sectors(dest))
    write(dest / "sectors.csv", rows)
    write(dest / "targets.csv", targets(dest))
    write(dest / "entry.csv", entry(m))
    if all("H2_load" in x for x in rows):
        chart(dest, rows)

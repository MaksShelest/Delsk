"""Альтернативные портфели с фиксированным числом владельцев. Подбор и перенос."""

from itertools import product
from collections import defaultdict, Counter
from catalog import Model, DATA, write, dump
from trials import experiment, distance


def design(m, scale, public, mill, quota, seed, leg):
    basket = {k: [max(1, (a * scale + 50) // 100), b] for k, (a, b) in m.cfg["basket"].items()}
    # Редкие покупки сохраняют целую единицу, увеличиваем интервал.
    for k, (q, b) in m.cfg["basket"].items():
        if q <= 2:
            basket[k] = [q, round(b * 100 / scale)]
    return dict(
        basket=basket,
        public=[15, public, public, public],
        mill=mill,
        export=quota,
        seed=seed,
        leg=leg,
        cells=max(8, 2 * leg - 8),
        jobs="off",
    )


def trial(m, n, scale, public, mill, quota, seed=42, leg=10, detail=None):
    sc = design(m, scale, public, mill, quota, seed, leg)
    x = experiment(m, "H", n, 10, sc, detail)
    x.pop("basket")
    x.pop("public")
    # Критерий задаёт штрафы при выборе, без премий в самих транзакциях.
    score = distance(x)
    if x["status"] == "ok":
        score += 10 * x["negative"] + max(0, -x["treasuryChange"] / 10000) + max(0, 10 - x["fundsPerMinute"])
    return dict(scale=scale, jobPct=public, score=score, **x)


def run(m, dest):
    grid = [
        trial(m, *x)
        for x in product((100, 150, 200), (60, 75, 90, 100), (2, 3, 4), (False, True), (40, 60, 80))
    ]
    grid.sort(key=lambda x: x["score"])
    write(dest / "portfolios.csv", grid)
    win = grid[0]
    params = [win[k] for k in ("population", "scale", "jobPct", "mill", "export")]
    cases = [trial(m, *params, seed, leg) for seed, leg in product((100, 101), (7, 10, 16, 25))]
    write(dest / "portfolios_holdout.csv", cases)
    details = defaultdict(list)
    trial(m, *params, detail=details)
    sums = Counter()
    for x in details["firms"]:
        sums[x["firm"]] += x["change"]
    dump(
        dest / "alternative.json",
        dict(
            status="sensitivity-only",
            population=params[0],
            conditions=design(m, *params[1:], 42, 10),
            change=sums,
            loadPct={
                k: round(sum(x["lineTicks"] for x in details["firms"] if x["firm"] == k) / 60, 3)
                for k in sums
                if not k.startswith("site")
            },
        ),
    )


if __name__ == "__main__":
    run(Model(), DATA)

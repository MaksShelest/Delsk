"""Предельный результат оснащения ещё одного цеха в действующем здании."""

from itertools import product
from collections import defaultdict
from alternatives import design
from catalog import DATA, Model, write
from trials import experiment
from report import NAMES


def check(m, case, seed, leg):
    n = 200 if case == "H2" else 150
    scenario = (
        design(m, 90, 4, False, 80, seed, leg)
        if n == 150
        else dict(seed=seed, leg=leg, cells=max(8, 2 * leg - 8), jobs="off")
    )
    scenario.update(localService=True)
    records = defaultdict(list)
    base = experiment(m, "H", n, 10, scenario, records)
    for sector in NAMES:
        info = defaultdict(list)
        row = experiment(m, "H", n, 10, dict(scenario, second=sector), info)
        header = dict(base=case, seed=seed, leg=leg, population=n, sector=sector, status=row["status"])
        if row["status"] != "ok" or base["status"] != "ok":
            yield header
            continue

        def firm(d):
            return [r for r in d["firms"] if r["firm"] == sector]

        before, after = firm(records), firm(info)
        investment = after[0]["assets"] - before[0]["assets"]
        gain = sum(x["change"] - y["change"] for x, y in zip(after, before))
        assert investment == row["assets"] - base["assets"] and investment > 0
        assert all(x["lineTicks"] <= 2000 for x in after)
        # При более скромном бюджете пересчитывать пришлось бы и сами заказы.
        assert min(x["minCash"] for x in after) >= investment
        yield dict(
            **header,
            investment=investment,
            extraCash=gain,
            afterPurchase=gain - investment,
            existingOwnerGain=gain / 10000,
            startLoad=sum(x["lineTicks"] for x in before) / 60,
            twoLineLoad=sum(x["lineTicks"] for x in after) / 120,
            ownerTicks=sum(x["ownerTicks"] for x in after),
            truckTicks=sum(x["truckTicks"] for x in after),
            people=row["staff"] - base["staff"],
            businessChange=row["firmChange"] - base["firmChange"],
            startCoverage=base["satisfiedPct"],
            coverage=row["satisfiedPct"],
            localPct=row["localPct"],
            importPct=row["importPct"],
            b2bPct=row["b2bPct"],
            loadPct=row["loadPct"],
            worst=row["worst"],
            treasuryChange=row["treasuryChange"],
        )


def run(m, dest):
    write(
        dest / "expansion.csv",
        (
            r
            for case, seed, leg in product(("H2", "P8"), (42, 100, 101), (10, 16, 25))
            for r in check(m, case, seed, leg)
        ),
    )


if __name__ == "__main__":
    run(Model(), DATA)

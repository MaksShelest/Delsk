"""Население, ценовые границы, риск и действие муниципалитета."""

from collections import defaultdict, deque
from itertools import product
from catalog import DATA, Model, read, write, up, total
from chains import tax, unit_rows


def migrate(m, scenario, helpTicks):
    c = m.cfg["migration"]
    n = m.cfg["population"]
    baseCost = sum(up(n * a, 100) * (60 // b) * m.price[k] for k, (a, b) in m.cfg["basket"].items())
    initial = n
    history = deque(maxlen=c["smoothing"] // 100)
    residue = crisis = 0
    # Внешние рабочие места конечны. Новые жители претендуют на обычные вакансии.
    for t in range(100, 25001, 100):
        good = scenario in ("growth", "shock") and not (scenario == "shock" and 3000 < t <= 3400)
        if good:
            jobs = min(250, 176 + t // 400)
            goods = 230
            public = 24
            finance = 93
            infrastructure = 95
        elif scenario == "middle":
            jobs, goods, public, finance, infrastructure = 108, 170, 24, 65, 68
        else:
            jobs, goods, public, finance, infrastructure = 4, 20, 5, 10, 20
        remote = min(30, n)
        gov = min(public, n - remote)
        private = min(n - remote - gov, jobs)
        income = (remote * 350 + gov * 333 + private * 333) * 95 // 100
        cost = up(baseCost * n, initial * 60)
        employment = 100 * (remote + gov + private) // n
        affordability = min(100, 65 * income // cost)
        food = min(100, 100 * goods // n)
        other = min(100, 90 * goods // n)
        metrics = [employment, affordability, food, other, finance, infrastructure]
        score = sum(w * v for w, v in zip(c["weights"], metrics)) // 100
        history.append(score)
        smooth = sum(history) // len(history)
        crisis = crisis + 100 if smooth < 35 else 0
        speed = next(r for k, r in zip(c["thresholds"], c["perMille"]) if smooth >= k)
        if speed < 0 and crisis < c["crisisTicks"]:
            speed = 0
        if t <= helpTicks and speed >= 0 and employment >= 65:
            speed = min(30, speed + 5)
        if speed > 0 and (n >= c["housing"] or n >= goods * 3 // 2 or employment < 65):
            speed = 0
        residue += n * speed
        flow = (1 if residue >= 0 else -1) * (abs(residue) // 10000)
        residue -= flow * 10000
        before = n
        n = max(1, min(c["housing"], n + flow))
        if t % 1000 == 0 or t in (3100, 3400, 3500):
            yield dict(
                case=scenario,
                support=helpTicks,
                tick=t,
                before=before,
                after=n,
                employment=employment,
                private=private,
                public=gov,
                external=remote,
                unemployed=before - private - gov - remote,
                netIncome=income,
                affordability=affordability,
                food=food,
                other=other,
                finance=finance,
                infrastructure=infrastructure,
                score=score,
                smoothed=smooth,
                rate=speed,
                carry=residue,
                externalWage=remote * 350,
                publicCost=gov * 333,
            )


def stress(m):
    # Максимумы волн по отдельным множителям, не утверждение об одновременности их пиков.
    for k, p in m.price.items():
        band = m.cfg["tradeBands"][m.category[k]]
        minAsk = max(p + 1, up(m.ask[k] * 94, 100))
        high = min(
            (p * 11000 * 12000 * 10200 // 10**12) * m.cfg["terms"][m.category[k]][0] // 100, minAsk - 1
        )
        low = (p * 9000 * 8000 * 9800 // 10**12) * m.cfg["terms"][m.category[k]][0] // 100
        yield dict(
            item=k,
            base=p,
            askFloor=minAsk,
            bidFloor=low,
            bidPeak=high,
            clippedMin=max(low, up(band[0] * p, 100)),
            clippedMax=min(high, band[1] * p // 100),
            askBandMin=up(p * band[2], 100),
            askBandMax=p * band[3] // 100,
            bestRoundTrip=high - tax(high, 5)[0] - minAsk,
        )


def contracts(m):
    for i, kit in enumerate(m.cfg["capitalContract"]["kits"]):
        base = total(kit, m.price)
        reward = base * m.cfg["capitalContract"]["premium"] // 100
        volume = total(kit, m.vol)
        net = reward - tax(reward, 5)[0]
        penalty = up(reward * m.cfg["capitalContract"]["fine"], 100)
        shipping = volume * 4
        gain = net - base - shipping
        producers = []
        for k, q in kit.items():
            suppliers = [x for x in unit_rows(m) if x["version"] == 1 and x["item"] == k]
            best = min(suppliers, key=lambda x: (x["gross"] - x["tax"] - x["profit"]) / x["q"])
            producers.append(best["industry"])
            cost = up(q * (best["gross"] - best["tax"] - best["profit"]), best["q"])
            yield dict(
                id=i + 1,
                kit=kit,
                item=k,
                q=q,
                supplier=best["industry"],
                supplierCash=q * m.price[k],
                supplierSurplus=q * m.price[k] * 99 // 100 - cost,
                base=base,
                reward=reward,
                shipping=shipping,
                afterTax=net,
                organizer=gain,
                ifImported=net - total(kit, m.ask) - shipping,
                delay=m.cfg["capitalContract"]["deadline"],
                penalty=penalty,
                successNeededPct=100 * (penalty + shipping) / (gain + penalty + shipping)
                if gain > 0
                else None,
            )
        assert len(set(producers)) >= 3


def budgets(m):
    # Для сравнения с рыночной сметой — целые группы вакансий за 6000.
    for n in (80, 100, 150, 200, 300, 400):
        jobs = [(n * x + 50) // 100 for x in m.cfg["publicJobs"]]
        public = sum(x * y * 60 for x, y in zip(jobs, m.cfg["publicRate"]))
        basket = {k: up(n * a, 100) * (60 // b) for k, (a, b) in m.cfg["basket"].items()}
        cost = total(basket, m.price)
        for capacity in (40, 60, 80, 100):
            employees = (n - sum(jobs)) * capacity // 100
            gross = public + employees * 333 * 60
            net = gross - gross * 5 // 100
            for k, q in basket.items():
                yield dict(
                    population=n,
                    privateEmployment=capacity,
                    jobs=jobs,
                    private=employees,
                    gross=gross,
                    tax=gross - net,
                    net=net,
                    budget=net * 65 // 100,
                    regularSavings=net - net * 65 // 100,
                    basket=cost,
                    importOnly=sum(q * up(m.ask[i] * 104, 100) for i, q in basket.items()),
                    requiredGross=up(cost * 10000, 95 * 65),
                    item=k,
                    units=q,
                    localCost=q * m.price[k],
                    allAtPort=q * up(m.ask[k] * 104, 100),
                    affordableAlone=net * 65 // (100 * m.price[k]),
                )


def risk(m, dest):
    # Конечный сценарный набор, вероятности не оцениваются по пяти городам.
    sets = defaultdict(list)
    for x in read(dest / "investments.csv"):
        sets[x["id"], x["ticks"], x["installed"]].append(x)
    for (name, ticks, existing), samples in sets.items():
        w = [25, 50, 25]
        weighted = lambda k: sum(a * int(x[k]) for x, a in zip(samples, w)) // 100
        worst = min(int(x["capitalDelta"]) for x in samples)
        exp = weighted("capitalDelta")
        loss = sum(a for a, x in zip(w, samples) if int(x["liquidityAfter"]) < 0)
        yield dict(
            id=name,
            ticks=ticks,
            existing=existing,
            expected=exp,
            downside=worst,
            expectedX=exp / 1000,
            riskAdjusted=exp - (exp - worst) // 4,
            liquidityFailurePct=loss,
            expectedCash=weighted("cash"),
            stock=weighted("stockBid"),
            assets=weighted("residual"),
        )


def run(m, dest):
    write(
        dest / "migration.csv",
        (
            x
            for case, helpTicks in product(("growth", "middle", "shock", "crisis"), (0, 5000, 7000, 10000))
            for x in migrate(m, case, helpTicks)
        ),
    )
    write(dest / "price_bounds.csv", stress(m))
    write(dest / "contracts.csv", contracts(m))
    write(dest / "households.csv", budgets(m))
    write(dest / "risk.csv", risk(m, dest))


if __name__ == "__main__":
    run(Model(), DATA)

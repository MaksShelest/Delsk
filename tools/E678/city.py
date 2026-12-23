"""Дискретный баланс заказов по 1000 тиков. Состояний игрового мира здесь нет."""

from collections import Counter, defaultdict

from catalog import up, total, goods, read, PREV, parts, payroll
from chains import tax, fixed, trip, gross_for

GROUPS = (
    "bread",
    "milk cheese curd cream",
    "pastry",
    "furniture box",
    "plank wood cement glass window",
    "electronics spare",
)
GROUP = {k: i for i, g in enumerate(GROUPS) for k in g.split()}
EXT, GOV, RES = "outside", "town", "residents"


class Reject(Exception):
    pass


def require(condition, reason):
    if not condition:
        raise Reject(reason)


class Block:
    """Заявка либо целиком обеспечена, либо полностью откатывается."""

    def __init__(self, m, arm, n, owners, period, scenario, prior):
        self.m = m
        self.c = c = m.cfg
        self.arm = arm
        self.h = period
        self.sc = scenario
        self.terminalOnly = False
        self.n = n
        self.local = scenario.get("local", True)
        self.new = arm >= "E"
        self.service = arm >= "D"
        self.compact = arm >= "H"
        self.optional = arm >= "G"
        self.p = m.price
        self.ask = (
            m.ask if arm >= "F" else {k: up(p * m.src["terms114"][k][1], 100) for k, p in self.p.items()}
        )
        self.bid = (
            m.bid
            if arm >= "F"
            else {k: max(1, p * m.src["terms114"][k][0] // 100) for k, p in self.p.items()}
        )
        self.leg = scenario.get("leg", c["logistics"]["legTruck"])
        self.km = scenario.get("cells", c["logistics"]["legCells"])
        self.rec = defaultdict(list)
        self.names = list(dict.fromkeys(r["industry"] for r in m.base))
        # Замена одной площадки в подготовленном портфеле, без назначения заказов покупателю.
        if scenario.get("mill"):
            self.names[self.names.index("machinery")] = "mill"
        self.owners = owners
        self.sectors = self.names[: min(owners, 8)]
        self.extra = scenario.get("second")
        if self.extra:
            assert self.extra in self.sectors and self.service
        self.assets = {s: s for s in self.sectors}
        for a in range(8, owners):
            self.assets["site" + str(a)] = "raw"
        for r in m.base:
            if r["industry"] in self.sectors and (
                self.optional or r["base"] not in ("glass_box", "plastic_box")
            ):
                if "mill" in self.sectors and r["item"] in ("flour", "sugar"):
                    self.rec[r["item"]].append(dict(r, industry="mill"))
                self.rec[r["item"]].append(r)
        self.rigs = {}
        raw = list(m.resources)
        for i, k in enumerate(raw):
            if owners > 8 and m.resources[k]["truck"]:
                self.rigs[k] = "site" + str(8 + i % (owners - 8))
        public = [(n * x + 50) // 100 for x in scenario.get("public", c["publicJobs"])]
        self.staff = n - sum(public)
        self.popPay = [q * v * 10 for q, v in zip(public, c["publicRate"])]
        self.fixed = {}
        for owner, sector in self.assets.items():
            value = 35000 + 1500 + 2500 + 10 * self.p["wood"]
            if sector == "raw":
                value += sum(
                    int(m.resources[k]["rights"]) + int(m.resources[k]["rig"])
                    for k, z in self.rigs.items()
                    if z == owner
                )
            else:
                value += fixed(
                    m,
                    dict(level=4, industry="food" if sector == "mill" else sector, version=1, technology=4),
                    self.p,
                )["fixed"]
            if self.extra == owner:
                equipment = m.src["outfit"]
                value += equipment["priceMinor"] + total(goods(equipment["materials"]), self.p)
            self.fixed[owner] = value
        if prior is None:
            cash = {a: scenario.get("cash", 150000) for a in self.assets}
            cash.update({RES: 0, GOV: c["finance"]["treasuryMinor"], EXT: 0})
            self.state = dict(
                cash=cash,
                inv=Counter(),
                meters=Counter(),
                rem=Counter(),
                tax=Counter(),
                stock=Counter(
                    {
                        k: next(row[2] for row in m.src["nodes"] if row[0] == k and not row[1])
                        for k in self.rigs
                    }
                ),
            )
        else:
            self.state = prior
        self.opening = self.state["cash"].copy()
        self.start = self.state["inv"].copy()
        self.state.update(
            work=Counter(),
            people=Counter(),
            haul=Counter(),
            owner=Counter(),
            flow=Counter(),
            links=Counter(),
            made=Counter(),
            buy=Counter(),
            consume=Counter(),
            sold=Counter(),
            bets=Counter(),
            business=Counter(),
            low=Counter(self.opening),
            fee=Counter(),
        )
        self.fail = Counter()
        self.labels = []
        self.basket = (
            scenario.get("basket", c["basket"])
            if self.new
            else {
                x["item"]: [x["unitsPerHundred"], x["interval"]]
                for x in m.src["industry"]["city"]["consumer"]["basket"]
            }
        )
        self.need = {
            k: up(n * a, 100) * ((10 * period) // b - (10 * (period - 1)) // b)
            for k, (a, b) in self.basket.items()
        }
        if "basketPct" in scenario:
            self.need = {k: up(v * scenario["basketPct"], 100) for k, v in self.need.items()}
        self.orders = Counter()
        seed = scenario.get("seed", 42)
        for r in read(PREV / "market.csv"):
            if r["run"] == "D-" + str(seed):
                self.orders[r["item"]] = int(r["offered"]) * scenario.get("export", 50) // 600
        self.stockLimit = {
            x["itemId"]: x["package"] * scenario.get("imports", 100) // 100 for x in m.src["terminal"]
        }

    def line_ticks(self, a):
        return self.state["work"][a] + self.state["work"][a, "second"]

    def pay(self, a, b, amt, kind):
        s = self.state
        require(amt >= 0 and a != b, "payment")
        require(a == EXT or s["cash"][a] >= amt, "cash")
        s["cash"][a] -= amt
        s["cash"][b] += amt
        s["flow"][kind] += amt
        s["low"][a] = min(s["low"][a], s["cash"][a])

    def sale(self, buyer, seller, q, k, unit, kind):
        s = self.state
        amount = q * unit
        self.pay(buyer, seller, amount, kind)
        due, s["tax"][seller] = tax(amount, 1 if kind == "b2b" else 5, s["tax"][seller])
        self.pay(seller, GOV, due, "salesTax")
        if kind == "b2b":
            s["links"][seller, buyer, k] += q
            s["bets"][seller, buyer, k] += 1

    def labour(self, firm, pay, crew, slot):
        s = self.state
        s["people"][firm, slot] = max(crew, s["people"][firm, slot])
        require(sum(s["people"].values()) <= self.staff, "staff")
        self.pay(firm, RES, pay, "drivers" if slot == "truck" else "wages")

    def external(self, a, k, q, retail=False):
        s = self.state
        require(s["buy"][k] + q <= self.stockLimit[k], "port")
        self.pay(
            a,
            EXT,
            q * (up(self.ask[k] * 104, 100) if retail else self.ask[k]),
            "consumerImports" if retail else "businessImports",
        )
        s["buy"][k] += q
        s["inv"][a, k] += q

    def consume(self, a, k, q):
        s = self.state
        require(s["inv"][a, k] >= q, "stock")
        s["inv"][a, k] -= q
        s["consume"][k] += q

    def maintain(self, a, k, amount, den, slot, depth):
        s = self.state
        key = (a, k, slot)
        due, s["meters"][key] = divmod(s["meters"][key] + amount, den)
        if due:
            self.procure(a, k, due, depth + 1, service=True)
            self.consume(a, k, due)
            s["business"]["service", k] += due

    def ship(self, a, k, q, depth, leg=None):
        s = self.state
        leg = leg or self.leg
        v = self.m.vol[k]
        time = trip(q, v, leg, 100, 25)[2]
        trips = trip(q, v, leg, 100, 25)[0]
        per = self.c["pack"]["perBox"].get(k)
        if self.optional and per and depth < 2:
            boxes = up(q, per)
            packed = trip(q, v * self.c["pack"]["spacePercent"], leg, 10000, 2500)
            if (time - packed[2]) * 5 + (trips - packed[0]) * 2 * self.km > boxes * self.ask["box"]:
                self.external(a, "box", boxes)
                self.consume(a, "box", boxes)
                s["business"]["pack", "box"] += boxes
                trips, _, time = packed
        s["haul"][a] += time
        s["owner"][a] += trips * self.c["logistics"]["dispatch"]
        require(s["haul"][a] <= 1000, "truck")
        require(s["owner"][a] <= 1000, "owner")
        self.labour(a, time * 5, 1, "truck")
        distance = 2 * self.km * trips
        self.pay(a, GOV, distance, "roads")
        for part in ("lubricant", "spare"):
            self.maintain(a, part, distance, 500, "truck", depth)

    def producer(self, k, seen=()):
        if k in self.rigs:
            return self.rigs[k]
        options = [r for r in self.rec[k] if r["industry"] not in seen]
        if options:
            return min(
                options,
                key=lambda r: (
                    self.state["work"][r["industry"]],
                    sum(self.m.cost(r, self.p).values()) / r["q"],
                ),
            )["industry"]

    def procure(self, a, k, q, depth, service=False):
        # Для сервисного запаса избегаем зависимости от самой ремонтируемой линии.
        s = self.state
        require(depth <= 12, "cycle")
        need = max(0, q - s["inv"][a, k])
        if not need:
            return
        b = self.producer(k)
        if b == a and not service:
            self.produce(a, k, need, depth + 1)
            return
        # Сервисный запас и комплектующие можно получить с общей партии в терминале.
        if self.local and not self.terminalOnly and b and b != a and depth <= 4 and self.p[k] < self.ask[k]:
            before = {key: v.copy() for key, v in s.items()}
            try:
                self.fulfill(b, k, need, a, "b2b", self.p[k], depth)
                return
            except Reject:
                s.clear()
                s.update(before)
        if not service and any(r["industry"] == a for r in self.rec[k]):
            self.produce(a, k, need, depth + 1)
            return
        self.external(a, k, need)
        if not service:
            self.ship(a, k, need, depth, 12)
        else:
            # Доля сборной поставки в мастерскую. Не бесплатное перемещение.
            s["fee"][a] += need * self.m.vol[k]
            self.pay(a, EXT, need * self.m.vol[k] * 4, "serviceFreight")
            require(s["fee"][a] <= 300, "serviceVolume")

    def produce(self, a, k, q, depth):
        s = self.state
        require(depth <= 12, "cycle")
        if k in self.rigs:
            rig = next(
                r["levels"][0] for r in self.m.src["rigs"] if k in goods(r["levels"][0]["outputByResource"])
            )
            each = goods(rig["outputByResource"])[k]
            cycles = up(q, each)
            output = cycles * each
            work = rig["cycleTicks"] * cycles
            require(s["stock"][k] >= output, "deposit")
            s["stock"][k] -= output
            s["work"][a, k] += work
            require(s["work"][a, k] <= 1000, "rig")
            require(output <= 180, "storage")
            self.labour(a, work * rig["wageMinor"], 1, k)
            for part in ("lubricant", "spare"):
                self.maintain(a, part, work, 1000, k, depth)
        else:
            choices = [r for r in self.rec[k] if r["industry"] == a]
            require(bool(choices), "missing")
            r = min(choices, key=lambda x: sum(self.m.cost(x, self.p).values()) / x["q"])
            cycles = up(q, r["q"])
            output = cycles * r["q"]
            work = r["ticks"] * cycles
            # Независимый штат и дробный остаток зарплаты каждого цеха.
            key = (a, "second") if a == self.extra and s["work"][a] > s["work"][a, "second"] else a
            s["work"][key] += work
            s["owner"][a] += 5
            require(s["work"][key] <= 1000, "line")
            require(s["owner"][a] <= 1000, "owner")
            require(total(r["inputs"], self.m.vol) * cycles <= 2400, "storage")
            for i, n in r["inputs"].items():
                self.procure(a, i, cycles * n, depth + 1)
                self.consume(a, i, cycles * n)
                s["business"]["process", i] += cycles * n
            wages, s["rem"][key] = payroll(r["staff"], work, 5, s["rem"][key])
            self.labour(a, wages, r["staff"], "line" if key == a else "second")
            self.pay(a, GOV, cycles * r["energy"], "energy")
            if not self.optional:
                from catalog import PACK

                if k in PACK:
                    boxes, s["rem"][a, k] = divmod(s["rem"][a, k] + output, PACK[k])
                    self.procure(a, "box", boxes, depth + 1, True)
                    self.consume(a, "box", boxes)
                    s["business"]["pack", "box"] += boxes
        s["made"][k] += output
        s["inv"][a, k] += output
        require(sum(self.m.vol[i] * v for (b, i), v in s["inv"].items() if b == a) <= 2400, "storage")

    def fulfill(self, a, k, q, b, channel, unit, depth=0):
        s = self.state
        start = s["cash"][a]
        ticks = s["owner"][a]
        inv = s["inv"]
        missing = q - inv[a, k]
        if missing > 0:
            self.produce(a, k, missing, depth + 1)
        require(channel != "retail" or q * self.m.vol[k] <= 50, "shelf")
        leg = 12 if channel == "exports" else None
        if k in self.rigs:
            leg = max(leg or self.leg, int(self.m.resources[k]["truck"]))
        self.ship(a, k, q, depth, leg)
        require(s["inv"][a, k] >= q, "stock")
        s["inv"][a, k] -= q
        s["inv"][b, k] += q
        self.sale(b, a, q, k, unit, channel)
        gain = s["cash"][a] - start
        require(gain * 60 > (s["owner"][a] - ticks) * self.c["Xminor"], "margin")
        if channel == "b2b":
            # Нижняя граница выигрыша против оплачиваемого импорта при наличии товара.
            require(s["buy"][k] + q <= self.stockLimit[k] and unit < self.ask[k], "alternative")
        if b in (RES, EXT):
            self.consume(b, k, q)
            s["sold"][channel, k] += q

    def attempt(self, fn, *args):
        saved = {key: v.copy() for key, v in self.state.items()}
        try:
            fn(*args)
            return True
        except Reject as err:
            self.state = saved
            self.fail[str(err)] += 1
            return False

    def income(self):
        for i, amt in enumerate(self.popPay):
            self.pay(GOV if i else EXT, RES, amt, "public" if i else "remote")
        self.withhold(sum(self.popPay))

    def withhold(self, amt):
        s = self.state
        levy, s["tax"][RES] = tax(amt, 5, s["tax"][RES])
        self.pay(RES, GOV, levy, "incomeTax")

    def tender(self):
        s = self.state
        c = self.c["capitalContract"]
        ix = self.h * 1000 // c["every"] - 1
        kit = c["kits"][ix % len(c["kits"])]
        a = max(self.assets, key=lambda z: s["cash"][z])
        base = total(kit, self.p)
        money = s["cash"][a]
        before = s["flow"]["b2b"]
        time = s["haul"][a]
        for k, q in kit.items():
            self.procure(a, k, q, 0)
            self.consume(a, k, q)
            self.ship(a, k, q, 0, 12)
        require(s["haul"][a] - time <= c["deadline"], "deadline")
        self.sale(EXT, a, 1, "kit", base * c["premium"] // 100, "contracts")
        require(s["cash"][a] > money, "contractLoss")
        self.labels.append(a)
        s["business"]["contract", "gain"] += s["cash"][a] - money
        s["business"]["contract", "b2b"] += s["flow"]["b2b"] - before

    def execute(self):
        self.income()
        self.taxed = 0
        # Продажи финансируются деньгами в наличии. Частная зарплата этого окна доступна в конце.
        wage = lambda: self.state["flow"]["wages"] + self.state["flow"]["drivers"]

        def net():
            return (
                sum(self.popPay)
                + wage()
                - self.state["flow"]["incomeTax"]
                - tax(wage() - self.taxed, 5, self.state["tax"][RES])[0]
            )

        def balance():
            return min(
                self.state["cash"][RES],
                net() * self.c["spendPercent"] // 100
                - self.state["flow"]["consumerImports"]
                - self.state["flow"]["retail"],
            )

        cap = self.m.src["exchange"]["bootstrapBaseBudgetMinor"] * 16
        food = self.sc.get("wallet", self.c["walletShares"]) if self.new else [27, 30, 16, 14, 8, 5]
        for stage in range(2):
            # Выбор из минимальной цены и второго близкого предложения проверен отдельно.
            order = list(self.need.items())
            if self.sc.get("priority") == "bulk":
                order.sort(key=lambda x: self.p[x[0]])
            elif self.sc.get("priority") == "value":
                order.sort(key=lambda x: -self.p[x[0]])
            for k, q in order:
                a = self.producer(k)
                if not a:
                    continue
                prev = self.state["sold"]["retail", k]
                pocket = net() * self.c["spendPercent"] * food[GROUP[k]] // 10000
                spent = sum(
                    self.state["sold"]["retail", i] * self.p[i] for i in self.need if GROUP[i] == GROUP[k]
                )
                qty = min(q - prev, max(0, min(balance(), pocket - spent) // self.p[k]))
                while qty:
                    lot = min(qty, 50 // self.m.vol[k])
                    if not self.attempt(self.fulfill, a, k, lot, RES, "retail", self.p[k]):
                        break
                    qty -= lot
            if stage == 0:
                if (
                    self.arm == "I"
                    and self.h * 1000 // self.c["capitalContract"]["every"]
                    > (self.h - 1) * 1000 // self.c["capitalContract"]["every"]
                ):
                    self.attempt(self.tender)
                for k, lim in sorted(self.orders.items(), key=lambda x: -self.bid[x[0]] / self.m.vol[x[0]]):
                    a = self.producer(k)
                    if a:
                        q = min(lim, (cap - self.state["flow"]["exports"]) // self.bid[k])
                        while q > 0:
                            lot = min(q, 100 // self.m.vol[k])
                            if not self.attempt(self.fulfill, a, k, lot, EXT, "exports", self.bid[k]):
                                break
                            q -= lot
                self.withhold(wage())
                prior = self.taxed = wage()
        # Резерв обслуживания по фактической активности всего узла.
        # При выборе местного снабжения возможна новая работа внутри текущего окна.
        # Добавляем только прирост расхода. После четырёх раундов замыкаем хвост терминалом.
        served = Counter()
        for iteration in range(5):
            self.terminalOnly = not self.sc.get("localService", False) or iteration == 4
            delta = {}
            for a in self.sectors:
                t = self.line_ticks(a)
                for k, v in parts(4, self.c).items():
                    if self.service:
                        num, den = (
                            (
                                1000 * t
                                + self.c["service"]["idlePermille"] * (1000 * (1 + (a == self.extra)) - t)
                            )
                            * v,
                            self.c["service"]["interval"] * 1000,
                        )
                    else:
                        num, den = (20000 + 160 * t) * v, 100000
                    key = (a, k, "plant")
                    delta[key] = (num - served[key], den)
                    served[key] = num
            for (a, k, slot), (num, den) in delta.items():
                self.maintain(a, k, num, den, slot, 0)
            if self.terminalOnly or all(self.state["work"][a] == 0 for a in self.sectors):
                break
        self.withhold(wage() - prior)
        self.taxed = wage()
        if self.compact:
            for a in self.assets:
                if self.sc.get("jobs", "rescue") == "all" or (
                    self.sc.get("jobs", "rescue") == "rescue"
                    and self.state["cash"][a] < self.c["finance"]["startMinor"]
                ):
                    duration = self.c["contractTicks"]
                    if self.state["owner"][a] + duration + 40 <= 1000:
                        gross = gross_for(self.c["Xminor"] * duration // 60, 5, self.state["tax"][a])
                        self.pay(EXT, GOV, gross, "jobReimbursement")
                        self.pay(GOV, a, gross, "jobGross")
                        levy, self.state["tax"][a] = tax(gross, 5, self.state["tax"][a])
                        self.pay(a, GOV, levy, "jobTax")
                        self.state["owner"][a] += 40 + duration
        s = self.state
        for k, q in self.need.items():
            need = q - s["sold"]["retail", k]
            price = up(self.ask[k] * 104, 100)
            amt = min(need, max(0, balance() // price), self.stockLimit[k] - s["buy"][k])
            self.external(RES, k, amt, True)
            self.consume(RES, k, amt)
            s["sold"]["import", k] += amt
        for k in self.rigs:
            site = next(x for x in self.m.src["nodes"] if x[0] == k and not x[1])
            s["stock"][k] = min(
                site[2], s["stock"][k] + (1000 * self.h // site[4] - 1000 * (self.h - 1) // site[4]) * site[3]
            )
        self.net = net()
        assert s["flow"]["consumerImports"] + s["flow"]["retail"] <= self.net * self.c["spendPercent"] // 100
        self.verify()
        return self.state

    def verify(self):
        s = self.state
        assert sum(self.opening.values()) == sum(s["cash"].values())
        assert min(v for a, v in s["cash"].items() if a != EXT) >= 0
        assert min(s["inv"].values(), default=0) >= 0 and min(s["stock"].values(), default=0) >= 0
        for k in self.m.vol:
            delta = sum(q - self.start[a, i] for (a, i), q in s["inv"].items() if i == k)
            assert s["made"][k] + s["buy"][k] - s["consume"][k] == delta, k
        assert sum(s["people"].values()) <= self.staff
        assert max([0, *s["work"].values(), *s["owner"].values(), *s["haul"].values()]) <= 1000
        assert all(a != b for a, b, k in s["links"])
        assert sum(q * self.p[k] for (a, b, k), q in s["links"].items()) == s["flow"]["b2b"]
        assert all(s["buy"][k] <= self.stockLimit[k] for k in s["buy"])

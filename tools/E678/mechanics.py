"""Малые автоматы для проверки переходов. Не подключены к игровому миру."""

from collections import Counter
from dataclasses import dataclass, field
from catalog import parts, write
from operations import packed_volume


@dataclass
class Package:
    count: int
    volume: int
    limit: int
    empty: int
    sealed: list = field(default_factory=list)

    def pack(self, amount):
        if not (0 < amount <= min(self.limit, self.count - sum(self.sealed))) or not self.empty:
            raise ValueError("Недостаточно товара или свободной тары")
        self.empty -= 1
        self.sealed.append(amount)

    def bulk(self, saving=40):
        return packed_volume(self.count, sum(self.sealed), self.volume, saving)

    def take(self, amount):
        if not (0 < amount <= self.count):
            raise ValueError("Остаток")
        while self.count - sum(self.sealed) < amount:
            self.sealed.pop(0)
        self.count -= amount


@dataclass
class Service:
    cfg: dict
    level: int
    paid: Counter = field(default_factory=Counter)
    arrears: Counter = field(default_factory=Counter)
    rem: Counter = field(default_factory=Counter)
    overdue: int = 0
    damage: int = 0
    repair: int = 0
    scrap: Counter = field(default_factory=Counter)

    def step(self, active, supply):
        c = self.cfg["service"]
        for k, q in parts(self.level, self.cfg).items():
            due, self.rem[k] = divmod(
                self.rem[k] + q * (1000 if active else c["idlePermille"]), c["interval"] * 1000
            )
            self.arrears[k] += due
            used = min(supply[k], self.arrears[k])
            self.arrears[k] -= used
            supply[k] -= used
            self.paid[k] += used
        if not active:
            return False
        if self.arrears.total():
            self.overdue += 1
            if self.overdue > c["warning"]:
                self.damage = min(c["wearTicks"], self.damage + 1)
        else:
            self.overdue = 0
            self.repair += c["wearTicks"]
            units, self.repair = divmod(self.repair, c["repairTicks"])
            self.damage = max(0, self.damage - units)
        # Перезапуск после паузы проверяет задолженность отдельно.
        return True

    def restart(self):
        return self.arrears.total() == 0

    def consume(self, k, n):
        c = self.cfg["service"]
        _, _, rate = next(b for b in reversed(c["bands"]) if self.damage * 100 >= b[0] * c["wearTicks"])
        extra, self.scrap[k] = divmod(self.scrap[k] + rate * n, 100)
        return n + extra


def run(m, dest):
    a = Service(m.cfg, 4)
    rows = []
    for period, count, active, supply in [
        ("unfunded", 2500, True, Counter()),
        ("paused", 10000, False, Counter()),
        ("settle", 1, False, Counter(dict.fromkeys(parts(4, m.cfg), 1000))),
        ("restart", 1200, True, Counter(dict.fromkeys(parts(4, m.cfg), 1000))),
    ]:
        if period == "restart":
            assert a.restart()
        for _ in range(count):
            a.step(active, supply)
        rows.append(
            dict(
                period=period,
                duration=count,
                paid=dict(a.paid),
                arrears=dict(a.arrears),
                carry=dict(a.rem),
                overdue=a.overdue,
                damage=a.damage,
                restart=a.restart(),
            )
        )
    write(dest / "arrears.csv", rows)

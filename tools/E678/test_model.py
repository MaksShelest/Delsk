"""Детерминированные экономические инварианты. Здесь нет игровых тиков."""

from collections import Counter
import json
from unittest import TestCase
from catalog import DATA, Model, payroll, read, total
from chains import gross_for, intervals, sources, tax, trip, unit_rows
from city import Block
from frontier import frontier
from mechanics import Package, Service
from operations import contract, forecasts, packed_volume
from policy import contracts, migrate, stress
from trials import experiment


class ModelTest(TestCase):
    @classmethod
    def setUpClass(cls):
        cls.m = Model()

    def test_inventory(self):
        for r in read(DATA / "city_physical.csv"):
            self.assertEqual(
                int(r["opening"]) + int(r["output"]) + int(r["imported"]), int(r["use"]) + int(r["closing"])
            )
            self.assertGreaterEqual(int(r["closing"]), 0)

    def test_budget(self):
        for a in "CDEFGHI":
            x = experiment(self.m, a, 80 if a < "E" else 200, 10, {}, blocks=2)
            self.assertEqual(x["status"], "ok")
            self.assertEqual(x["moneyChange"], x["savings"] + x["treasuryChange"] + x["firmChange"])
            self.assertLessEqual(x["spend"] * 100, x["netIncome"] * 65)

    def test_no_self_sale(self):
        x = experiment(self.m, "H", 200, 10, dict(local=False))
        self.assertEqual(x["b2b"], 0)
        self.assertTrue(all(r["seller"] != r["buyer"] for r in read(DATA / "city_sales.csv")))

    def test_rollback(self):
        b = Block(self.m, "H", 200, 10, 1, {}, None)
        before = {k: v.copy() for k, v in b.state.items()}
        self.assertFalse(b.attempt(b.fulfill, "food", "bread", 2000, "town", "retail", 1))
        self.assertEqual(b.state, before)
        self.assertFalse(b.attempt(b.pay, "food", "town", 150001, "wages"))
        self.assertEqual(b.state, before)
        self.assertFalse(b.attempt(b.labour, "food", 1, 200, "line"))
        self.assertFalse(b.attempt(b.consume, "food", "flour", 1))
        self.assertEqual(b.state, before)

    def test_owner_limit(self):
        b = Block(self.m, "H", 200, 10, 1, {}, None)
        b.state["owner"]["food"] = 999
        self.assertFalse(b.attempt(b.ship, "food", "bread", 5, 0))
        self.assertEqual(b.fail["owner"], 1)
        self.assertEqual(b.state["haul"].total(), 0)
        self.assertEqual(trip(51, 1, 20), (2, 12, 92))

    def test_tax(self):
        for rate in (1, 5):
            for carry in range(100):
                for desired in [1, 100, 999, 3000]:
                    g = gross_for(desired, rate, carry)
                    self.assertEqual(g - tax(g, rate, carry)[0], desired)
                    self.assertLess(g - 1 - tax(g - 1, rate, carry)[0], desired)
        amounts = [(15, 1), (18, 5), (1001, 1), (134, 5)]
        rem = due = 0
        for amt, rate in amounts:
            fee, rem = tax(amt, rate, rem)
            due += fee
        self.assertEqual(due * 100 + rem, sum(a * r for a, r in amounts))

    def test_earnings(self):
        for carry in range(100):
            self.assertEqual(contract(180, carry)[2], 3000)
        self.assertRaises(ValueError, contract, 59)
        self.assertEqual(payroll(7, 5), (116, 55))
        self.assertEqual(payroll(7, 10), (233, 10))

    def test_technologies(self):
        m = self.m
        self.assertFalse(m.cfg["active"])
        self.assertEqual((len(m.old), len(m.new), len(m.vol), len(m.resources)), (102, 108, 47, 12))
        self.assertEqual(len(set(x["id"] for x in m.new)), 108)
        for r in m.new:
            self.assertGreaterEqual(r["level"], r["technology"])
            self.assertGreater(r["ticks"], 0)
            self.assertLessEqual(total(r["inputs"], m.vol), r["capacity"])
            self.assertGreaterEqual(r["staff"], r["minimum"])
        self.assertEqual(
            [(r["q"], r["ticks"]) for r in m.new if r["item"] == "bread"], [(2, 5), (10, 21), (6, 12)]
        )

    def test_no_arbitrage(self):
        # Граф выпуска ацикличен без обслуживания, которое только списывает товар.
        available = set(self.m.resources) | set(self.m.cfg["importOnly"])
        rest = self.m.new
        while rest:
            batch = [r for r in rest if available.issuperset(r["inputs"])]
            self.assertTrue(batch)
            available.update(r["item"] for r in batch)
            rest = [r for r in rest if r not in batch]
        self.assertEqual(available, set(self.m.vol))
        self.assertTrue(all(q["bestRoundTrip"] < 0 for q in stress(self.m)))
        self.assertTrue(all(q["ifImported"] < 0 for q in contracts(self.m)))

    def test_bilateral(self):
        q = list(intervals(self.m, list(unit_rows(self.m))))
        self.assertTrue(any(x["viable"] for x in q))
        self.assertTrue(any(not x["viable"] for x in q))
        for x in q:
            if x["viable"]:
                self.assertGreater(min(x["sellerGain"], x["buyerGain"]), 0)
                self.assertLessEqual(x["minLotWithin30"], x["q"])

    def test_reuse(self):
        r = next(r for r in self.m.new if r["id"] == "bake_curd")
        a = sources(self.m, r, "integrated", 1)
        b = sources(self.m, r, "integrated", 2)
        self.assertEqual(a["inventory"]["curd"], 1)
        self.assertNotIn("curd", b["inventory"])
        self.assertLess(b["harvest"]["milk"], 2 * a["harvest"]["milk"])

    def test_capital(self):
        for r in forecasts(self.m):
            self.assertEqual(r["capex"] * r["installed"], 0)
            self.assertEqual(r["sunk"] * (1 - r["installed"]), 0)
            self.assertEqual(r["cash"] + r["funding"], r["liquidityAfter"])
            self.assertLessEqual(r["unplaced"], 2)
            self.assertEqual(r["unplaced"] + r["sold"], r["cycles"])
            self.assertLessEqual(r["cash"] + r["capex"] + r["stockBid"], r["realized"])
            self.assertEqual(
                r["capitalDelta"],
                r["cash"] + r["residual"] + r["stockBid"] - r["sunk"] * 55 // 100 - r["opportunity"],
            )

    def test_pack(self):
        p = Package(51, 1, 50, 2)
        p.pack(50)
        self.assertRaises(ValueError, p.pack, 2)
        p.pack(1)
        self.assertEqual((p.bulk(), p.count, p.empty), (3060, 51, 0))
        p.take(1)
        self.assertEqual((p.bulk(), p.count, p.empty), (4960, 50, 0))
        self.assertRaises(ValueError, p.pack, 1)
        p.take(50)
        self.assertEqual(p.bulk(), 0)
        self.assertRaises(ValueError, packed_volume, 1, 2, 1, 40)

    def test_debt(self):
        a = Service(self.m.cfg, 4)
        for _ in range(2500):
            a.step(True, Counter())
        self.assertEqual(a.arrears, Counter(plank=20, steel=15, lubricant=10, spare=5))
        before = (a.overdue, a.damage)
        for _ in range(10000):
            a.step(False, Counter())
        self.assertFalse(a.restart())
        self.assertEqual((a.overdue, a.damage), before)
        self.assertEqual(a.rem["spare"], 50000)
        supply = Counter(dict.fromkeys(a.arrears, 100))
        a.step(False, supply)
        self.assertTrue(a.restart())
        for _ in range(1200):
            a.step(True, supply)
        self.assertEqual(a.damage, 0)

    def test_remainder_scrap(self):
        a = Service(self.m.cfg, 4)
        for damage, expected in [(1999, 100), (2000, 110), (3000, 125), (3600, 150)]:
            a.damage = damage
            self.assertEqual(sum(a.consume("wood", 1) for _ in range(100)), expected)
            self.assertEqual(a.scrap["wood"], 0)

    def test_demography(self):
        x = list(migrate(self.m, "shock", 0))
        self.assertTrue(all(r["rate"] >= 0 for r in x))
        self.assertLessEqual(max(r["after"] for r in x), 400)
        self.assertEqual(len(set(r["external"] for r in x)), 1)

    def test_lp(self):
        self.assertEqual(frontier(self.m, 200, 42, 50, 70, "targets")["status"], 2)
        self.assertLess(frontier(self.m, 200, 42, 50, 70, "fair")["minLoad"], 7)

    def test_expansion(self):
        from expansion import check

        rows = list(check(self.m, "H2", 42, 10))
        self.assertEqual(len(rows), 8)
        for x in rows:
            self.assertLessEqual(max(x["truckTicks"], x["ownerTicks"]), 6000)
            self.assertLessEqual(x["twoLineLoad"], 100)
            self.assertEqual(x["extraCash"] - x["investment"], x["afterPurchase"])
        self.assertEqual([x["sector"] for x in rows if x["afterPurchase"] > 0], ["food"])

    def test_runner(self):
        rows = read(DATA / "engine_runs.csv")
        self.assertEqual(len(rows), 20)
        self.assertEqual(sum(int(r["batches"]) for r in rows), 31972)
        self.assertTrue(
            all(int(r[k]) == 0 for r in rows for k in ("errorPayroll", "errorUnits", "errorEnergy"))
        )
        self.assertEqual(json.loads((DATA / "budget.json").read_text())["ticks"], 123000)
        for x in read(DATA / "engine_money.csv"):
            self.assertEqual(int(x["initial"]) + int(x["moneyIn"]) - int(x["moneyOut"]), int(x["total"]))
        for seed in ("42", "100", "101", "137", "211"):
            a, b = [r for r in rows if r["seed"] == seed and r["arm"] in "AB"]
            self.assertGreater(float(b["localPct"]), float(a["localPct"]))
            self.assertLess(int(b["beforeInvestment"]), int(a["beforeInvestment"]))

"""План повторной серии и единицы измерения E5.2."""
import runpy
import unittest
from pathlib import Path


STUDY = runpy.run_path(str(Path(__file__).resolve().parents[2] / "docs/research/e5-2/reproduce.py"))


class MeasurementTests(unittest.TestCase):
    def test_matched_conditions_and_recording(self):
        cases = STUDY["cases"]
        compare = list(cases("compare"))
        self.assertEqual(len(compare), 4)
        for m in "CD":
            self.assertEqual({(m, p, 42, 3, 10000, "strategic", "detail") for p in ("v1", "v1.1")},
                             {row for row in compare if row[0] == m})
        self.assertEqual(len(set(cases("factors"))), 6)
        self.assertEqual(len(set(cases("development"))), 10)
        self.assertEqual(len(set(cases("late"))), 1)
        self.assertEqual({case[-1] for case in cases("recording")}, {"brief", "detail", "full"})

    def test_accounting_does_not_count_subsidies_or_raw_sales_as_output(self):
        metrics = {"initial": 100, "cash": 210, "in": 120, "out": 10, "raw": 40,
                   "product": 70, "ingredients": 20, "lineCost": 10, "line.Working": 1,
                   "line.NoStaff": 3, "starvedWithoutStaff": 2, "gaps": 2, "gapTicks": 7}
        data = dict(initialMoneyMinor=100, externalMoneyInMinor=120, externalMoneyOutMinor=10,
                    accounts=[dict(balanceMinor=210)], actors={"2": dict(metrics=metrics)},
                    enterprises=[dict(ownerId=dict(value=2), level=2, completedBatches=1)],
                    population=10, unemployed=3, ms=50, peakMiB=100, profileSha="p",
                    configHash="c", commands="a", hash="s")
        result = STUDY["aggregate"](data)
        self.assertEqual((0.7, 0.4, 25, 50, 3.5), (result["product"], result["contribution"],
            result["work_pct"], result["starved_pct"], result["gap_mean_ticks"]))
        metrics["cash"] += 1
        with self.assertRaises(ValueError):
            STUDY["aggregate"](data)
        metrics["cash"] -= 1
        data["externalMoneyInMinor"] += 1
        with self.assertRaises(ValueError):
            STUDY["aggregate"](data)

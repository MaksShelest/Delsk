"""E5.5. Разделение рынков, согласованность окон и независимые условия на одной карте."""
import copy
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from research_charts import WINDOWS, source_chart
from research_industry import COUNTS, industry
from research_lab import ROOT, expand, read, write
from research_lab_presets import LIVING_PROFILE, living_plans
from research_living import FLOWS, LEVELS, EXTRA, tables


def diagnostics():
    rows = []
    for n in (1, 2):
        actor = dict.fromkeys(COUNTS, 0)
        actor.update(idleReasons={}, idleCauses={}, availableMinor=500*n, payrollMinor=200,
                     internalSalesMinor=30, externalSalesMinor=230, importsMinor=11, outputUnits=15)
        living = dict.fromkeys(FLOWS+LEVELS+EXTRA, 0)
        living.update(cityDemand=True, initialMinor=1000, moneyMinor=1000+219*n,
                      externalInMinor=230*n, externalOutMinor=11*n, wageBalanceMinor=120*n,
                      fundedMinor=100*n, incomeOutsideBudgetMinor=70*n, earnedMinor=200*n, residentPaidMinor=80*n, budgetMinor=20*n,
                      need=3*n, residentConsumed=n, aidPurchased=2*n, aidConsumed=n, reserve=n,
                      aidPaidMinor=60*n, unmet=n, travel={'OldRoad':10}, distance={'OldRoad':7},
                      activeVehicleTicks=10, vehicleTicks=20, firstVehicleTick=50 if n == 1 else None,
                      maxWaitingTicks=n, staffTicks={}, imports={"steel":dict(priceMinor=500*n, remaining=5, stockoutTicks=0)}, pairsMinor={'2.3':30},
                      sales={k+'.cheese':dict(quantity=1, amountMinor=a) for k,a in
                             dict(local=30, external=230, imports=11, resident=80, municipal=60).items()})
        rows.append(dict(startTick=500*(n-1), endTick=500*n, populationTicks=1000,
                         unemployedTicks=1000, openVacancyTicks=0, fundedVacancyTicks=0,
                         actors={'2':actor}, living=living))
    return dict(version=1, tick=1000, stateHash='abc', industrial=dict(windows=rows, upgrades=[], stops={}))


class LivingTests(unittest.TestCase):
    def setUp(self):
        workspace = tempfile.TemporaryDirectory()
        self.addCleanup(workspace.cleanup)
        self.root = Path(workspace.name)

    def test_income_channels_and_flows_do_not_count_stocks_twice(self):
        data = industry(diagnostics())
        t = data['totals']
        self.assertEqual((t['internalSalesMinor'], t['residentPaidMinor'], t['aidPaidMinor']), (60, 160, 120))
        self.assertEqual((t['localSharePct'], t['businessSharePct'], t['tradingPairs']), (42.5, 7.5, 1))
        self.assertEqual((t['budgetMinor'], t['activeCashMinor'], t['reserve'], t['moneyMinor']), (40, 1000, 2, 1438))
        self.assertEqual((t['firstVehicleTick'], t['maxWaitingTicks'], t['vehicleUsePct'], t['oldRoadDistance']),
                         (50, 2, 50, 14))
        self.assertIsNone(t['deliverySuccessPct'])
        self.assertIsNone(t['deliveryExpiredPct'])
        self.assertEqual(t['pendingIncomeMinor'], 60)
        self.assertEqual(t['wageBalanceMinor'], t['incomeOutsideBudgetMinor']+t['pendingIncomeMinor']+t['budgetMinor'])
        output = {}
        tables(data, lambda title, note, cols, rows: output.update({title:rows}), lambda x:x, lambda x:x)
        self.assertEqual(output['Расчёты за товары'][0][:5], [60,160,120,460,22])
        self.assertEqual(output['Динамика платежей'][1][1:6], [30,80,60,230,11])

    def test_incomplete_or_inconsistent_diagnostics(self):
        for key in ('moneyMinor','aidPaidMinor','reserve','fundedMinor','earnedMinor','activeVehicleTicks'):
            bad = diagnostics()
            bad['industrial']['windows'][1]['living'][key] += 1
            self.assertEqual(industry(bad), {}, key)
        for key in ('unknown.cheese','resident.','resident.cake'):
            bad = diagnostics()
            bad['industrial']['windows'][0]['living']['sales'][key] = dict(quantity=-1,amountMinor=0)
            self.assertEqual(industry(bad), {}, key)
        legacy = diagnostics()
        for row in legacy['industrial']['windows']:
            del row['living']
        self.assertEqual(industry(legacy)['totals']['payrollMinor'], 400)
        self.assertNotIn('living', industry(legacy))

    def test_charts_use_interval_flows_and_check_state_hash(self):
        path = self.root/'economy-diagnostics.json'
        summary = self.root/'summary.json'
        write(path, diagnostics())
        def series(metric, state):
            write(summary, dict(tick=1000, stateHash=state))
            result = source_chart(path, 1, metric, 0, 1000, '', 'interval', 1000, summary, state)
            return [int(row[metric]) for row in result['rows']]
        self.assertEqual(series('resident_spent_minor','abc'), [80,80])
        self.assertEqual(series('resident_budget_minor','abc'), [20,40])
        self.assertEqual(series('resident_spent_minor','other'), [])
        self.assertEqual(series('traffic_delay','abc'), [1,2])
        self.assertEqual(series('steel_price_minor','abc'), [500,1000])

    def test_graph_fields_survive_serialization(self):
        record = diagnostics()
        for row in record['industrial']['windows']:
            for key in ('cement','plank'):
                row['living']['imports'][key] = dict(priceMinor=250, remaining=40, stockoutTicks=0)
        data = industry(record)
        js = (ROOT/'scripts/research_lab.js').read_text(encoding='utf-8')
        for metric, field in WINDOWS.items():
            self.assertIn("['"+metric+"',", js, metric)
            self.assertTrue(all(field in row for row in data['windows']), field)

    @patch('research_lab.economy_source', return_value=ROOT/'config/vnext/economy.i4-mobile-equipment.json')
    def test_plans_and_isolated_road_surface(self, _):
        models = [dict(id='sputnik20', priceMinor=35000, capacityVolume=100), dict(id='trakt_d1', priceMinor=150000)]
        plans, guides = living_plans(dict(id=LIVING_PROFILE, world=dict(rules=dict(fleet=dict(models=models)))))
        self.assertEqual(len(plans), 17)
        self.assertEqual({p['id'] for p in plans}, set(guides))
        for guide in guides.values():
            self.assertTrue(all(guide[k] for k in ('description','hypothesis','metrics','interpretation')))
        plan = next(p for p in plans if p['id'] == 'e55-road')
        path = ROOT/plan['scenario']
        original = read(path)
        arms = expand(plan, self.root)[2]
        surfaces = ['Dirt','OldRoad','Improved','Highway']
        self.assertEqual(len(arms), len(surfaces))
        for arm, surface in zip(arms, surfaces):
            expected = copy.deepcopy(original)
            expected['layout']['mainRoadSurface'] = surface
            self.assertEqual(arm['scenario'], expected)
        self.assertEqual(read(path), original)
        plan['scenario'] = 'scenarios/vnext/long-tract-v2.json'
        with self.assertRaisesRegex(ValueError, 'магистраль'):
            expand(plan, self.root)

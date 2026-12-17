"""E5.6.2. Сравнение профилей и единицы измерения в лаборатории."""
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from research_charts import labor_points
from research_industry import performance
from research_lab_presets import production_plans


class ProductionFlowTests(unittest.TestCase):
    def test_fixed_roster_and_editable_arms(self):
        plans, guides = production_plans(dict(id='real-economy-v1-5', world=dict(
            rules=dict(fleet=dict(models=[dict(id='sputnik20')])), equipmentTypes=[dict(id='extract_forest')])))
        self.assertEqual(len(plans), 5)
        for plan in plans:
            self.assertEqual(plan['opening'], plans[0]['opening'])
            self.assertEqual(len(plan['opening']['frozen']), 7)
            self.assertTrue(all(guides[plan['id']].values()))
            self.assertEqual(len(plan['design']['actors']), 6)
        self.assertEqual(plans[1]['factors'][0]['values'], [100, 125, 150])
        plans[1]['opening']['frozen'][0] = 'dairy'
        self.assertEqual(plans[0]['opening']['frozen'][0], 'food')

    def test_labor_chart_converts_historical_rate_only_once(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)/'labor.csv'
            for extra, value, expected in [('', '', 500), (',wage_per_100_minor', ',333', 333)]:
                path.write_text('tick,owner_id,headcount,wage_minor'+extra+'\n1,2,7,5'+value+'\n')
                self.assertEqual(list(labor_points(path, 'wage_rate_minor', '2')), [(1,'2',expected)])

    def test_components_and_costs_use_separate_denominators(self):
        component = dict(required=50, consumed=30, received=25, extracted=20, potentialExtraction=60,
                         delivered=0, tripTicks=0, trips=0, deliveredVolume=0, truckCapacity=0,
                         bufferVolume=20, bufferCapacity=80)
        plant = dict(actor=1, enterprise=8, ticks=200, lineTicks=400, output=40, advanced=200,
                     workPoints=18000, laborMinor=333, peopleTicks=100, completedLaborMinor=310,
                     completedEnergyMinor=50, costedBatches=2, inputs=dict(wood=component, steel=component))
        owner = dict(investmentMinor=500, logisticsMinor=25)
        window = dict(production={'8':plant}, actors={'1':owner}, endTick=300)
        first, second = performance([window, dict(window, endTick=500, production={'8':dict(plant, output=46)})])
        self.assertEqual((first['load'], first['technical'], first['wage100']), (50,45,3.33))
        self.assertEqual(first['inputs']['wood']['required100'], 25)
        self.assertIsNone(first['inputs']['steel']['turnover'])
        self.assertEqual(first['batchLaborMinor'], 155)
        self.assertIsNone(first['outputChange100'])
        self.assertEqual(second['outputChange100'], 3)
        self.assertEqual(second['previousOwnerInvestmentMinor'], 500)

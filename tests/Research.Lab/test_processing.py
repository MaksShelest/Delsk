"""Денежные затраты, оценка расхода запасов и инвестиции не суммируются дважды."""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from research_operating import operating_rows


class ProcessingTests(unittest.TestCase):
    def test_incomplete_windows_and_payroll(self):
        items = [dict(id='plank',basePriceMinor=185), dict(id='wood',basePriceMinor=60)]
        settings = dict(economy=dict(world=dict(items=items,recipes=[dict(outputItem='plank')],
                                                 rules=dict(industry=dict(salesTax=3)))))
        actor = dict(productSalesUnits=1, outputUnits=3, productSalesMinor=200, payrollMinor=50,
                     energyMinor=4, investmentMinor=50000, importsMinor=84, cashMinor=900)
        windows = [dict(startTick=0,endTick=100,actors={'1':actor},
                        production={'2':dict(actor=1,inputs={'wood':dict(consumed=4)})})]
        payments = [{'from':'actor-1','start':0,'reason':reason,'minor':minor}
                    for reason,minor in [('RoadPrincipal:1',2),('LogisticsWages',12),('SalesTax',6)]]
        events = {(0,1,'ProductionCompleted','plank'):3,(0,1,'ShopRevenue','plank'):1}
        row, = operating_rows(windows,payments,events,settings)
        self.assertEqual(row['processingEstimate'],200+370-240-50-4-2-6)
        row, = operating_rows(windows,payments,{},settings)
        self.assertIsNone(row['processingEstimate'])

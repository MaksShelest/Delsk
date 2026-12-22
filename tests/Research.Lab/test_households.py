"""E6.7.3. Сохранение выбора пользователя и разделение денежных потоков."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_lab import ROOT, expand, read, write
from research_windows import treasury


class HouseholdTests(unittest.TestCase):
    def test_plans_and_legacy_defaults(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)
            data=read(ROOT/'config/vnext/economy.i4-mobile-equipment.json')
            data['world']['rules']['startingSpecializations']=dict(version=1,industrialOpening=True,opening=dict(version=1))
            configs=[]
            with patch('research_lab.economy_source',return_value=root/'base.json'):
                for arm in 'ABCD':
                    p=read(ROOT/f'docs/research/e6-7-3/plans/{arm}.json')
                    data['id']=p['economy']
                    write(root/'base.json',data)
                    job=expand(p,root)[2][0]
                    self.assertEqual(p['movementSpeedMultiplier'],job['ordinary'].pop('movementSpeedMultiplier'))
                    self.assertEqual(1 if arm in 'AC' else 1.1,p['movementSpeedMultiplier'])
                    configs.append((job['ordinary'],job['controllers']))
                self.assertTrue(all(c==configs[0] for c in configs))
                p.pop('movementSpeedMultiplier')
                self.assertNotIn('movementSpeedMultiplier',expand(p,root)[2][0]['ordinary'])
                for invalid in (False,'1.1',1.125,0,-1,None):
                    with self.assertRaises(ValueError):
                        expand(dict(p,movementSpeedMultiplier=invalid),root)

    def test_regular_balance_separates_asset_revenue_and_net_salary(self):
        def row(reason,amount,incoming):
            return {'start':0,'end':100,'reason':reason,'minor':amount,
                    'from':'other' if incoming else 'Treasury','to':'Treasury' if incoming else 'other'}
        payments=[row('OfficePay',10000,False),row('ResidentIncomeTax:Municipal',500,True),
                  row('Construction',15000,True),row('EnterpriseIncomeTax',50,True),row('MunicipalFood',1000,False)]
        period,=treasury(payments,[dict(tick=100,city=dict(treasury=24550))],20000)
        self.assertEqual(0,period['residual'])
        self.assertEqual(-10450,period['structural'])
        self.assertEqual(550,period['tax'])

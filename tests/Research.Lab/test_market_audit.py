"""Регрессии E6.7.6. Оплата, физические партии, сроки и сохранённые планы."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_lab import ROOT, expand, read, write
from research_market_audit import MarketAudit


class MarketAuditTests(unittest.TestCase):
    def test_partial_delivery_not_two_trades_or_self_transfer(self):
        audit=MarketAudit(dict(buildings=[dict(id=11,ownerId=2)],
                               deliveryContracts=[dict(id=22,buyer=3)]))
        for kind,buyer,qty in [('ShopPurchase',2,2),('StockTransferred',1,5),('ShopPurchase',1,1),
                               ('DeliveryReceived',2,4),('DeliveryReceived',2,2)]:
            audit.observe(dict(type=kind,reasonCode='11',itemId='milk',quantity=qty,amountMinor=qty*5,entityId=22),buyer)
        self.assertEqual(2,len(audit.pairs))
        self.assertEqual(dict(deals=1,payments=2,units=6,minor=30),audit.pairs[2,3,'milk','delivery'])
        self.assertEqual(dict(deals=1,payments=1,units=1,minor=5),audit.pairs[2,1,'milk','shop'])
        self.assertEqual(dict(units=6,minor=30),audit.paid[3,'milk'])

    def test_order_does_not_count_expiring_demand_twice(self):
        audit=MarketAudit({})
        for tick,key,kind,q,reason in [(100,1,'Opened',9,''),(100,1,'Funded',7,''),(111,1,'Filled',4,''),
                                     (120,1,'Imported',3,''),(120,1,'Closed',2,'NoBudget'),(200,2,'Opened',9,'')]:
            audit.observe(dict(type='ConsumerOrder'+kind,tick=tick,entityId=key,itemId='bread',
                               quantity=q,amountMinor=1,reasonCode=reason),None)
        r,=audit.order_rows({'staples':20})
        self.assertEqual((18,4,3,2,9),tuple(r[k] for k in ('demand','local','imported','noMoney','pending')))
        self.assertEqual((2,1,1,1,11,20),tuple(r[k] for k in ('opened','expired','partialLocal','open','meanLocalWait','meanWait')))

    def test_expanded_plan_preserves_comparison_and_legacy_settings(self):
        with tempfile.TemporaryDirectory() as work:
            root=Path(work)
            data=read(ROOT/'config/vnext/economy.i4-mobile-equipment.json')
            data['world']['rules']['startingSpecializations']=dict(version=1,industrialOpening=True,opening=dict(version=1))
            previous=read(ROOT/'docs/research/e6-7-5/plans/B.json')
            with patch('research_lab.economy_source',return_value=root/'base.json'):
                for label in 'ABCDEF':
                    plan=read(ROOT/f'docs/research/e6-7-6/plans/{label}.json')
                    data['id']=plan['economy']
                    write(root/'base.json',data)
                    job,=expand(plan,root)[2]
                    self.assertEqual(60000,plan['ticks'])
                    self.assertEqual([42],plan['seeds'])
                    self.assertEqual(previous['opening'],plan['opening'])
                    self.assertEqual('real-economy-v1-'+('13' if label in 'AC' else '14'),plan['economy'])
                    self.assertEqual('scientific' if label=='F' else 'fast',plan['researchMode'])
                    self.assertEqual({'V8' if label in 'AB' else 'V9'},set(job['controllers']['generations'].values()))
                    self.assertEqual(1.1 if label=='E' else 1,job['ordinary']['movementSpeedMultiplier'])
                    self.assertEqual(plan['commerce'],job['controllers']['commerce'])
                for invalid in [dict(horizonPeriods=9),dict(capAtBase=1),dict(confidencePercent=True),dict(horizon=3)]:
                    with self.assertRaises(ValueError):
                        expand(dict(plan,commerce=dict(forecast=invalid)),root)

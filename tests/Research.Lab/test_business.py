"""Экономический ZIP E6.11. Независимые события, замена маршрута и платежи."""
from collections import Counter
from pathlib import Path
import sys
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_business import BusinessAudit
from research_business_export import efficiency, tours
from research_diary import describe


class BusinessTests(unittest.TestCase):
    def test_paid_once_and_only_between_different_owners(self):
        audit=BusinessAudit()
        accounts={10:1,20:2}
        def pay(a,b,code):
            audit.payment(dict(tick=10001,amountMinor=75,reason=code,debitAccount=dict(value=a),
                               creditAccount=dict(value=b)),accounts)
        for code in ('Grant','Payroll','Transfer'):
            pay(10,20,code)
        pay(20,20,'ShopPurchase')
        audit.event(dict(tick=10001,type='WholesaleSale',itemId='steel',entityId=48,
                         quantity=3,amountMinor=75,reasonCode='1'),2)
        pay(10,20,'WholesalePayment')
        tables=dict(audit.tables({1:'food',2:'metallurgy'}))
        r,=tables['b2b-by-pair']
        self.assertEqual((r['start'],r['buyer'],r['seller'],r['units'],r['minor'],r['firstPaidContracts']),
                         (10000,1,2,3,75,1))
        self.assertFalse(audit.unknown)
        self.assertEqual(tables['b2b-by-item'][0]['minor'],75)

    def test_only_a_complete_unload_from_distinct_sources_counts(self):
        def event(t,op,n=0,reason=''):
            return t,'Route'+op,'wood',n,reason,0
        data=[event(1,'Configured',11),event(2,'Completed'),event(3,'Departure',0,'11'),
              event(4,'Loaded',3,'209'),event(4,'Stop',1),event(5,'Unloaded',3,'310'),event(5,'Completed'),
              event(6,'Configured',11),event(7,'Departure',0,'11'),event(8,'Loaded',1,'209'),
              event(9,'Loaded',2,'209'),event(9,'Stop',1),event(10,'Departure',3,'11'),
              event(12,'Loaded',2,'212'),event(12,'Stop',2),event(13,'Departure',5,'11'),
              event(14,'Unloaded',5,'310'),event(14,'Completed')]
        readings={(1,31,7,'Departure'):dict(cycle=1,odometer=18,payMinor=2,roadUnits=0),
                  (1,31,11,'Arrival'):dict(store=212),
                  (1,31,14,'End'):dict(odometer=958,payMinor=40,roadUnits=80000000000)}
        (one,legacy),(two,ops)=tours(1,31,data,readings,{})
        self.assertIsNone(legacy[0]['arrival'])
        self.assertFalse(one['sameItem'])
        self.assertEqual(two['sameItem'],['wood'])
        self.assertEqual(two['sources'],{'wood':{209:3,212:2}})
        self.assertEqual(ops[2]['arrival'],11)
        self.assertEqual((two['driverMinor'],two['distance800'],two['roadAccruedMinor']),(38,940,1))
        data[-1]=event(14,'Cancelled')
        self.assertFalse(list(tours(1,31,data,readings,{}))[-1][0]['sameItem'])

    def test_net_inventory_change_is_not_inbound_volume(self):
        state=dict(enterprises=[dict(id=dict(value=10),inputId=dict(value=40))])
        plant=dict(actor=1,enterprise=10,inputs=dict(oil=dict(delivered=4,received=2)))
        diag=dict(industrial=dict(windows=[dict(startTick=0,endTick=1000,production={'10':plant})]))
        item,=efficiency(diag,Counter({(0,1,40,'oil'):6}),state)
        self.assertEqual(item['automaticPercent'],40)

    def test_location_is_a_plan_not_an_executed_purchase(self):
        choice=dict(plot=55,sources=[],manualTicks=67,mixedTicks=48,freightTicks=40,scoreMinor=345)
        fact=dict(category='business',action='Location',status='focus',reason='InitialPlan',
                  details=dict(available=14,detailed=10,choices=[choice]))
        result=describe(dict(data=fact,firstTick=0,lastTick=0,repeats=1))
        self.assertIn('Выбрал №55',result['text'])
        self.assertNotIn('Купил',result['text'])
        self.assertIn('3,45',result['calculations'][0])

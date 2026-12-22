"""Журнал V6 и выбор версий в пользовательском плане."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_lab import ROOT, expand, read, write
from research_automation import _tail
from research_commerce import page, project, summarize


def offer(tick=1, **change):
    return dict(dict(tick=tick,kind='Proposed',id=100,actor=2,buyer=2,seller=1,item='stone',
                     version=1,units=5,price=77,lead=40,destination=7,position={},expires=61,
                     shelf=0,reason='Input',contract=0),**change)


def delivery(tick,kind,units,minor=0,reason='',ref=9):
    return dict(tick=tick,kind=kind,units=units,minor=minor,reason=reason,ref=ref,item='stone')


class CommerceTests(unittest.TestCase):
    def test_partial_and_final_receipts_do_not_double_sales(self):
        events=[dict(roster={'1':'materials','2':'chemical'}),offer(),offer(2,version=2,actor=1,price=79),
                offer(3,kind='Accepted',version=2,price=79,contract=9),delivery(4,'DeliveryPacked',5),
                delivery(5,'DeliveryUnloading',5)]
        self.assertEqual(0,summarize(events)['summary']['paidMinor'])
        events.extend([delivery(6,'DeliveryReceived',2,158,'PartiallyDelivered'),delivery(6,'DeliveryTax',0,4)])
        self.assertEqual(1,summarize(events)['summary']['partial'])
        broken=summarize(events+[delivery(44,'DeliveryExpired',3,6)])['talks'][0]
        self.assertEqual(('Breached',237,148),(broken['status'],broken['refundMinor'],broken['resultMinor']))
        events.extend([delivery(7,'DeliveryReceived',3,237,'Fulfilled'),delivery(7,'DeliveryTax',0,7),
                       delivery(8,'ShopPurchase',3,210),delivery(9,'GoodsCollected',3)])
        data=summarize(events)
        s=data['summary']
        self.assertEqual((1,1,1,1,0,395,384,62.5),tuple(s[k] for k in ('counters','contracts','fulfilled',
                         'fulfilledFromEmpty','partial','paidMinor','sellerNetMinor','preorderPct')))
        args=dict(actor='1',peer='2',industry='chemical',item='stone',status='closed',to='2')
        result=page(data,args)
        self.assertEqual(1,result['total'])
        self.assertEqual(list(range(1,8)),[x['tick'] for x in result['rows'][0]['dialogue']])
        for k,v in dict(peer='3',status='active',industry='food',item='copper',**{'from':'8'}).items():
            self.assertEqual(0,page(data,{**args,k:v})['total'])

    def test_refusal_withdrawal_expiration_and_paging(self):
        events=[offer(id=k) for k in range(20)]
        events.extend([offer(2,id=0,kind='Rejected',actor=1,reason='OwnUse'),
                       offer(3,id=1,kind='Rejected',reason='Withdrew'),offer(62,id=2,kind='Expired')])
        data=summarize(events)
        self.assertEqual({'OwnUse':1},data['summary']['reasons'])
        self.assertEqual((1,1,17),tuple(data['summary'][k] for k in ('cancelled','expired','active')))
        self.assertEqual(12,len(page(data,{})['rows']))
        self.assertEqual(8,len(page(data,dict(offset='12'))['rows']))
        self.assertEqual(17,page(data,{'from':'75'})['total'])

    def test_open_log_incomplete_line_and_replacement(self):
        with tempfile.TemporaryDirectory() as work:
            folder=Path(work)
            p=folder/'commerce.jsonl'
            def load():
                return list(_tail(folder,p.name,project))
            p.write_text('{"roster":{}}\n{"tick":1',encoding='utf-8')
            self.assertEqual(1,len(load()))
            with p.open('a',encoding='utf-8') as f:
                f.write(',"type":"ShopPurchase","actorId":1,"entityId":1,"itemId":"x","quantity":1,"amountMinor":3,"reasonCode":"2"}\n')
            self.assertEqual(3,summarize(load())['summary']['shopPaidMinor'])
            p.write_text('{"roster":{}}\n',encoding='utf-8')
            self.assertEqual(1,len(load()))

    def test_matching_plans_mixed_and_paired(self):
        plans=[read(ROOT/'docs/research/e6-7/plans'/(v+'.json')) for v in ('V5','V6')]
        with tempfile.TemporaryDirectory() as work:
            root=Path(work)
            source=root/'base.json'
            baseline=read(ROOT/'config/vnext/economy.i4-mobile-equipment.json')
            baseline['id']='real-economy-v1-10'
            baseline['world']['rules']['startingSpecializations']=dict(version=1,industrialOpening=True,opening=dict(version=1))
            write(source,baseline)
            with patch('research_lab.economy_source',return_value=source):
                def jobs(plan):
                    return expand(plan,root)[2]
                a,b=[jobs(p)[0] for p in plans]
                self.assertEqual(dict(a['ordinary'],commerceVersion=1),b['ordinary'])
                self.assertNotIn('commerce',a['controllers'])
                self.assertEqual(dict(direct=True,preorders=True),b['controllers']['commerce'])
                v7=dict(plans[1],generations={str(i):'V7' for i in range(1,11)})
                modern=jobs(v7)[0]
                self.assertEqual({'V7'},set(modern['controllers']['generations'].values()))
                self.assertEqual(b['ordinary'],modern['ordinary'])
                v8=dict(v7,generations={str(i):'V8' for i in range(1,11)})
                self.assertEqual(modern['ordinary'],jobs(v8)[0]['ordinary'])
                self.assertEqual(jobs(v8)[0]['controllers']['commerce'],modern['controllers']['commerce'])
                self.assertEqual('V8',jobs(dict(v7,generations={**v7['generations'],'2':'V8'}))[0]['controllers']['generations']['2'])
                custom=jobs(dict(v7,generations={**v7['generations'],'2':'V6','3':'V5'}))[0]
                self.assertEqual('V6',custom['controllers']['generations']['2'])
                self.assertEqual('V5',custom['controllers']['generations']['3'])
                mixed=dict(plans[1],generations={**plans[1]['generations'],'2':'V5'},commerce=dict(direct=False))
                self.assertFalse(jobs(mixed)[0]['controllers']['commerce']['direct'])
                paired=dict({k:v for k,v in plans[0].items() if k not in ('generations','marketStyles')},factors=[dict(path='npc.generation',values=['V5','V6'])])
                self.assertEqual([0,1],[x['ordinary'].get('commerceVersion',0) for x in jobs(paired)])
                with self.assertRaises(ValueError):
                    jobs(dict(mixed,commerce=dict(direct=1)))

    def test_deadlines_and_sales_without_request(self):
        events=[offer(),offer(2,version=2,actor=1,lead=65,reason='Deadline'),
                offer(3,kind='Accepted',version=2,lead=65,contract=9),
                delivery(40,'DeliveryReceived',5,385,'Fulfilled'),
                dict(delivery(42,'ShopPurchase',1,77),actor=2),
                dict(delivery(43,'ShopPurchase',2,154),actor=3)]
        data=summarize(events)['summary']
        self.assertEqual((65,1,1,1),tuple(data[k] for k in ('meanLead','later','onTime','withoutRequest')))


class TransportReportTests(unittest.TestCase):
    def test_sample_reports_observed_sales_and_distance_in_separate_units(self):
        from collections import Counter
        from research_trading import snapshot, trading_tables
        sample=snapshot(dict(tick=120, ownerHaul=Counter(distance=80, empty=20, tasks=6, trips=3),
            trading=dict(dict.fromkeys("needs funded expired cancelled purchases units collected turnover imports exports started completed success result".split(),0),adaptive=[dict(actor=1,stats={},shelfSold=8,shelfUnitTicks=480)])))
        tables=trading_tables(sample)
        transport=dict(tables[1]['rows'])
        self.assertEqual(transport['Пустой пробег, %'],25)
        self.assertEqual(transport['Операций за рейс'],2)
        stats=dict(tables[2]['rows'])
        self.assertEqual(stats['Оборотов полочного запаса за период ≈'],2)
        sample['adaptive'][0].pop('shelfUnitTicks')
        self.assertEqual(dict(trading_tables(sample)[2]['rows'])['Оборотов полочного запаса за период ≈'],'—')

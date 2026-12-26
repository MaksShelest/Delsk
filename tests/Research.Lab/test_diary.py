"""Дневник E6.10. Воспроизведение готовых записей без вызова симуляции."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_diary import coins, describe, matches, page
from research_diary_export import Evidence, gaps
from research_lab import runner_protocol


class DiaryTests(unittest.TestCase):
    def setUp(self):
        temp=tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root=Path(temp.name)
        self.sample=dict(id=5, actor=7, firstTick=18000, lastTick=19500, repeats=300,
                         data=dict(category='market', action='Trial', status='declined', reason='NoSlot',
                                   plant=101, item='furniture', referenceImportMinor=11749))
        self.q=dict(id='s',job='a',attempt='1')

    def attempt(self,*args):
        return 'run'

    def file(self,key,name):
        path=self.root/Path(name).name
        if not path.is_file():
            raise ValueError()
        return path

    def test_market_volume_is_the_observed_estimate_and_unknown_stays_absent(self):
        r=self.sample
        r['data'].update(reason='DeliveryCost',item='gravel',signal='None')
        self.assertNotIn('доступного объёма',describe(r)['text'])
        r['data']['demand']=0
        self.assertIn('объёма — 0 шт.',describe(r)['text'])
        self.assertIn('доставку',describe(r)['text'])
        self.assertIn('нет сигнала в этой оценке',str(describe(r)['calculations']))
        self.assertTrue(matches(r,{'item':'щебень'}))

    def test_partial_calculation_and_distinct_failure(self):
        r=self.sample
        text=describe(r)
        self.assertIn('300',text['text'])
        self.assertIn('полки',text['text'])
        self.assertEqual(text['calculations'][0],'Импорт по справочнику · 117,49 мон.')
        self.assertNotIn('за минуту',str(text))
        self.assertEqual(coins(-1),'−0,01')
        self.assertTrue(matches(r,{'from':'19000','to':'19001','plant':'101','item':'мебель',
                                   'actor':'7','refused':'true','search':'полки'}))
        self.assertFalse(matches(r,dict(actor='8')))
        self.assertFalse(matches(r,{'from':'19501'}))
        r['data'].update(category='problem',status='failed',reason='InterruptedTravel')
        self.assertFalse(matches(r,dict(refused='true')))
        self.assertTrue(matches(r,dict(issues='true')))

    def test_pages_closed_and_active_with_partial_tail(self):
        path=self.root/'decision-journal.jsonl'
        path.write_text(''.join(json.dumps(dict(self.sample,id=i,firstTick=i))+'\n'
                                for i in reversed(range(1,85)))+'{"id":85',encoding='utf-8')
        (self.root/'decision-journal.open.jsonl').write_text(json.dumps(self.sample)+'\n',encoding='utf-8')
        args=dict(self.q,order='asc')
        ids=[]
        while True:
            result=page(self,args)
            self.assertLessEqual(len(result['records']),40)
            ids.extend(r['id'] for r in result['records'])
            if not result['next']:
                break
            args['cursor']=result['next']
        self.assertEqual(ids,list(range(1,85)))
        selected=page(self,dict(self.q,target='3'))
        self.assertEqual([r['id'] for r in selected['records']],[3])
        self.assertEqual(page(self,self.q)['records'][0]['id'],84)

    def test_cash_transfer_not_twice_and_no_capital_in_operating(self):
        e=Evidence()
        e.actors={100:1,200:2}
        for tick,reason in enumerate(['WholesalePayment','VehiclePurchase','ProvincialOperatingReserve'],1):
            e.ledger(dict(tick=tick,amountMinor=125,reason=reason,
                          creditAccount=dict(value=200 if tick==1 else 0),debitAccount=dict(value=100)))
        self.assertEqual(e.sales[2],{1})
        self.assertEqual(e.operating[1],{1:-125})
        self.assertEqual(e.operating[2],{1:125})
        self.assertEqual(e.invest,[(1,2,'VehiclePurchase',125)])
        self.assertEqual(list(gaps(1,'Finance',e.financial[1],603))[0]['ticks'],600)

    def test_recording_mode(self):
        plan=dict(ticks=600,recording='normal')
        self.assertEqual(runner_protocol(plan)['decisionJournal'],'strategic')
        self.assertEqual(runner_protocol(dict(plan,decisionJournal='off'))['decisionJournal'],'off')
        self.assertNotIn('decisionJournal',runner_protocol(dict(plan,profile=True)))

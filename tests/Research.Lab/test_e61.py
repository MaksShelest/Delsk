"""E6.1. Различаем отсутствие факта, несогласованную сводку и нулевое значение."""
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
import zipfile

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_analysis import Snapshot, economic_package
from research_industry import activity, industry
from research_windows import cycle_payments, export_windows, performance_windows, snapshot_detail, treasury
from test_living import diagnostics


class WindowTests(unittest.TestCase):
    def test_paid_budget_expires_and_public_staff_counts_once(self):
        data=diagnostics()
        for i,w in enumerate(data['industrial']['windows'],1):
            w.update(publicStaffTicks=200, unemployedTicks=800, netRecruitment=0)
            w['actors']['2'].update(lines={},productSalesMinor=0,productSalesUnits=0)
            w['living'].update(publicIncomeMinor=25*i, earnedMinor=225*i, wageBalanceMinor=145*i,
                               expiredMinor=3*i,budgetMinor=17*i)
        actual=industry(data)['totals']
        self.assertEqual((actual['publicStaff'],actual['publicIncomeMinor'],actual['expiredMinor']),(.4,50,6))
        for source,key in [(w,'publicStaffTicks'),(w['living'],'publicIncomeMinor'),(w['living'],'expiredMinor')]:
            source[key]+=1
            self.assertEqual(industry(data),{},key)
            source[key]-=1

    def test_different_capacity_denominators(self):
        self.assertEqual(activity(dict(lineTicks=10,advancedTicks=4,workPoints=300,enabledTicks=5)),
                         dict(advancePct=40,enabledAdvancePct=80,capacityPct=30))
        self.assertIsNone(activity(dict(lineTicks=8,advancedTicks=0,enabledTicks=0))['enabledAdvancePct'])

    def test_resumed_legacy_windows_exclude_unmeasured_fields(self):
        old=dict(startTick=0,endTick=5000,actors={'1':dict(ownerIdleTicks=0)},
                 production={'7':dict(haltTicks=0,inputs={'wire':dict(delivered=0,consumed=9)})})
        new=old|dict(startTick=5000,endTick=6000)
        data=dict(legacyThrough=5000,industrial=dict(windows=[old,new]),
                  routeCycles=[dict(status='completed',partial=True,delivered=7,wages=22)])
        first,last=export_windows(data)
        self.assertIsNone(first['actors']['1']['ownerIdleTicks'])
        self.assertIsNone(first['production']['7']['haltTicks'])
        item=first['production']['7']['inputs']['wire']
        self.assertIsNone(item['delivered'])
        self.assertEqual(item['consumed'],9)
        self.assertEqual(last['production']['7']['inputs']['wire']['delivered'],0)
        self.assertEqual(old['production']['7']['haltTicks'],0)
        cycles=snapshot_detail(data,None)['cycles']
        self.assertEqual((cycles['completed'],cycles['interrupted'],cycles['partial']),(0,0,1))

    def test_completed_cycle_only_and_distinct_statuses(self):
        c=dict(actor=1,route=5,end=100,status='completed',partial=False,wages=15,delivered=2)
        totals=cycle_payments([c,c|dict(end=101,partial=True),c|dict(status='open',end=None),c|dict(status='interrupted')])
        self.assertEqual(totals[0,1,5],dict(events=1,units=2,minor=15,partial=0))
        self.assertEqual(totals[100,1,5]['partial'],1)

    def test_treasury_periods_do_not_infer_missing_balances(self):
        p={'from':'actor-1','to':'Treasury','reason':'RoadRevenue:7','start':0,'end':100,'minor':50}
        rows=list(treasury([p,p|{'from':'Treasury','to':'WagesSink','reason':'OfficePay','minor':40},
                            p|dict(start=100,end=200)],[dict(tick=100,city=dict(treasury=60))],50))
        self.assertEqual((rows[0]['net'],rows[0]['residual'],rows[0]['regularExTax']),(10,0,50))
        self.assertIsNone(rows[1]['residual'])

    def test_intervals_and_export_without_extra_ticks(self):
        a=dict(tick=0,simulationSeconds=0,elapsedSeconds=0)
        b=dict(tick=1000,simulationSeconds=2,elapsedSeconds=3,scale=dict(postings=1))
        w=list(performance_windows([a,b,b|dict(elapsedSeconds=5)]))
        self.assertEqual((len(w),w[0]['ticksPerSecond'],w[1]['elapsedSeconds']),(2,500,2))
        self.assertIsNone(w[1]['ticksPerSecond'])
        self.assertIsNone(w[0]['state-hashMs'])

    def test_failed_zip_keeps_distinct_boundaries_and_sanitizes_stack(self):
        with tempfile.TemporaryDirectory() as temp:
            path=Path(temp)/'runs'/'a'/'1'
            path.mkdir(parents=True)
            def put(name,obj):
                (path/name).write_text(json.dumps(obj)+'\n',encoding='utf-8')
            put('run-progress.json',dict(tick=34,lastCompletedTick=34,checkpointTick=30))
            put('economy-samples.jsonl',dict(tick=33))
            put('run-failure.json',dict(executed=35,confirmed=34,diagnosticsTick=32,recoveryTick=30,
                canResume=True,fault=dict(exception='IOException',stage='write',stack=['Save.Flush','/HIDDEN/path'])))
            job=dict(id='a',status='failed',attempt=1,ticks=50)
            snapshot=Snapshot(Path(temp),dict(job=job,id='series'),1)
            buf=io.BytesIO()
            economic_package(snapshot,buf)
            with zipfile.ZipFile(buf) as archive:
                self.assertTrue(json.loads(archive.read('manifest.json'))['incomplete'])
                coverage=json.loads(archive.read('diagnostics.json'))['coverage']
                self.assertEqual([coverage[k] for k in ('executed','confirmed','sample','observed','recovery','target')],
                                 [35,34,33,32,30,50])
                self.assertTrue(coverage['canResume'])
                self.assertEqual(coverage['fault']['stack'],['Save.Flush',None])
                for name in archive.namelist():
                    self.assertNotIn(b'HIDDEN',archive.read(name))

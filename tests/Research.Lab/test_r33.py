import csv
import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))

from research_actor import finance, labor_history
from research_city_report import participant_rows, thin
from research_workspace import agent_chart


class ResearchAnalyticsTests(unittest.TestCase):
    def test_staffed_building_is_counted_once_including_secondary_workshops(self):
        state = dict(participants=[dict(id=2)], enterprises=[
            dict(ownerId=2, enabled=False, staff=0, reasonCode='UserPaused', workshops=[
                dict(enabled=False, staff=0, reasonCode='UserPaused'),
                dict(enabled=True, staff=4, reasonCode='Working'),
                dict(enabled=True, staff=5, reasonCode='NoInputs')]),
            dict(ownerId=2, enabled=True, staff=1, reasonCode='Working')])
        row, = participant_rows(state, {})
        self.assertEqual(row['staffedProductions'], 2)
        self.assertEqual(row['productionReasons'], ['UserPaused','Working','NoInputs','Working'])

    def test_purchase_reconciles_with_hold_and_principal_separate(self):
        wallet={'id':{'value':7},'balanceMinor':5500}
        purchase={'tick':3,'priceMinor':4000,'vehicleId':9,'commandId':'s1:1:4'}
        postings=[(1,7,8,500,'DeliveryFunding'),(2,8,7,500,'DeliveryRefund'),
                  (3,7,10,4000,'VehiclePurchase'),(4,7,11,500,'RoadPrincipal:14')]
        with tempfile.TemporaryDirectory() as temporary:
            path=Path(temporary)
            (path/'ledger.jsonl').write_text(''.join(json.dumps(dict(tick=t,debitAccount={'value':d},creditAccount={'value':c},
                amountMinor=a,reason=r))+'\n' for t,d,c,a,r in postings))
            summary=finance(path,wallet,10000,{10:{'kind':'Treasury'}},[purchase])
        self.assertEqual(0,summary['discrepancyMinor'])
        self.assertEqual(500,summary['categories']['escrow']['incomingMinor'])
        self.assertEqual(500,summary['categories']['operating']['outgoingMinor'])
        self.assertNotIn('receipts',summary['categories'])
        receipt=summary['vehicles'][0]['entries']
        self.assertEqual([(3,'Treasury')],[(p['ordinal'],p['counterpartyKind']) for p in receipt])

    def test_chart_keeps_brief_extrema_and_range_and_preserves_old_tick_shape(self):
        with tempfile.TemporaryDirectory() as temporary:
            path=Path(temporary)/'agents.csv'
            with path.open('w',newline='') as stream:
                writer=csv.writer(stream)
                writer.writerow(('tick','actor_id','cash_minor'))
                writer.writerows((tick,actor,{17:-900,24:2400}.get(tick,100))
                                 for tick in range(1,600) for actor in (1,2))
            stat=path.stat()
            result=agent_chart(path,stat.st_mtime_ns,stat.st_size,'cash_minor',1,599,'')
            self.assertEqual(1198,result['sourceRows'])
            ticks={r['tick'] for r in result['rows']}
            self.assertTrue({'1','17','24','599'}<=ticks)
            region=agent_chart(path,stat.st_mtime_ns,stat.st_size,'cash_minor',10,40,'1')
            self.assertTrue(all(r['actor_id']=='1' and 10<=int(r['tick'])<=40 for r in region['rows']))
        rows=[{'tick':i,'value':-100 if i==17 else 100} for i in range(600)]
        self.assertIn(rows[17],thin(rows,keys=('value',)))

    def test_employment_changes_use_adjacent_observations(self):
        with tempfile.TemporaryDirectory() as temporary:
            path=Path(temporary)
            (path/'labor.csv').write_text('tick,group_id,owner_id,headcount,capacity,reason\n'
                '4,100,1,1,5,NoInputs\n5,100,1,3,5,Ready\n6,100,1,2,5,Ready\n8,100,1,0,5,UserPaused\n')
            (group,)=labor_history(path,1)
        self.assertEqual((2,1,6,20),(group['added'],group['released'],group['staffedTicks'],group['capacityTicks']))
        self.assertEqual({'NoInputs':1,'Ready':2,'UserPaused':1},group['reasons'])

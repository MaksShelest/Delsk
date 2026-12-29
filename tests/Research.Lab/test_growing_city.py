"""Лабораторный отчёт отделяет факты от намерений контроллера."""
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_city_export import CityExport
from research_migration import export_migration, population_history
from research_lab import ROOT, expand, read


class GrowingCityTests(unittest.TestCase):
    def test_v17_separates_setup_and_regular_trips(self):
        from research_diary import business_details
        from research_business_export import PortfolioExport
        plan=dict(mode='Supply',capital=66000,owner=31,crew=1,payroll=1000,running=85,
                  setup=240,duration=128,working=11000,net=1500,reason='Feasible')
        info=dict(plan=plan,site=5,free=60,raw=1000,revenue=3800,own=0,batches=4)
        parts,calc=[],[]
        business_details('EntryTransport',info,parts,calc)
        self.assertIn('240 тиков',parts[0])
        self.assertIn('31 из 60 свободных тиков владельца',parts[0])
        exporter=PortfolioExport()
        exporter.decision(dict(id=1,actor=3,firstTick=1214,lastTick=1214,repeats=1,
            data=dict(category='business',action='EntryTransport',status='candidate',reason='Feasible',details=info)))
        row,=exporter.tables['entry-transport']
        self.assertEqual((240,31,128),(row['setup'],row['owner'],row['duration']))

    def test_v17_selected_entry_and_rejection_have_different_fields(self):
        from research_diary import describe
        for status,reason,fields,phrase in (
                ('selected','Diversify',dict(ready=170,payback=3192,cost=40465,reserve=9426,
                                            increment=31111),'окупаемости через 3192'),
                ('declined','WorkingReserve',dict(staff=1,workers=92,capital=71579,working=7630,
                                                  margin=836,ownerMinor=2234),'свободно в городе 92')):
            row=dict(id=49206,actor=4,firstTick=11343,lastTick=11343,repeats=1,
                     data=dict(category='business',action='EntryReview',status=status,reason=reason,
                               item='gravel',details=dict(recipe='crush_stone',demand=135,batches=62,**fields)))
            text=describe(row)
            self.assertIn(phrase,text['text'])
            self.assertTrue(any('Ввод' in line for line in text['calculations']))

    def test_v18_uses_development_profile_and_rejects_mixed_versions(self):
        plan=read(ROOT/'docs/research/e6-16/lab.json')
        self.assertEqual({'V18'},set(plan['generations'].values()))
        self.assertEqual('real-economy-v1-21',plan['economy'])
        with tempfile.TemporaryDirectory() as folder:
            for profile in ('real-economy-v1-18','real-economy-v1-19','real-economy-v1-20'):
                with self.assertRaisesRegex(ValueError,'1.21'):
                    expand(dict(plan,economy=profile),Path(folder))
            with self.assertRaisesRegex(ValueError,'1.20'):
                expand(dict(plan,generations={**plan['generations'],'2':'V17'}),Path(folder))

    def test_v17_uses_only_stable_economy(self):
        plan=read(ROOT/'docs/research/e6-15/lab.json')
        self.assertEqual({'V17'},set(plan['generations'].values()))
        self.assertEqual('real-economy-v1-20',plan['economy'])
        with tempfile.TemporaryDirectory() as folder:
            for profile in ('real-economy-v1-18','real-economy-v1-19'):
                with self.assertRaisesRegex(ValueError,'1.20'):
                    expand(dict(plan,economy=profile),Path(folder))

    def test_v16_uses_separate_economy_and_forecast(self):
        from research_catalog import POLICIES
        from research_diary import business_details
        plan=read(ROOT/'docs/research/e6-14/lab.json')
        self.assertEqual({'V16'},set(plan['generations'].values()))
        self.assertFalse(next(p for p in POLICIES if p['id']=='V16')['current'])
        with tempfile.TemporaryDirectory() as folder:
            self.assertEqual('real-economy-v1-19',plan['economy'])
            with self.assertRaisesRegex(ValueError,'1.19'):
                expand(dict(plan,economy='real-economy-v1-18'),Path(folder))
        parts,calc=[],[]
        business_details('OrderTerms',dict(target=dict(recipe='bake_bread',batches=50,reorder=10,
                         until=1720),need=7),parts,calc)
        self.assertIn('50 циклов',parts[0])
        self.assertIn('10 циклов',parts[0])
        self.assertIn('bake_bread',calc[0])

    def test_cooperation_requires_growing_city(self):
        from research_catalog import POLICIES
        plan=read(ROOT/'docs/research/e6-13-1/lab.json')
        self.assertEqual({'V15.1'},set(plan['generations'].values()))
        self.assertFalse(next(p for p in POLICIES if p['id']=='V15.1')['current'])
        with tempfile.TemporaryDirectory() as folder:
            self.assertEqual('real-economy-v1-18',plan['economy'])
            with self.assertRaisesRegex(ValueError,'1.18'):
                expand(dict(plan,economy='real-economy-v1-17'),Path(folder))

    def test_v15_is_experimental_and_has_its_own_plan(self):
        from research_catalog import POLICIES
        from research_diary import business_details
        from research_diary_export import decision_outcomes, Evidence
        plan=read(ROOT/'docs/research/e6-13/lab.json')
        self.assertEqual({'V15'},set(plan['generations'].values()))
        self.assertFalse(next(p for p in POLICIES if p['id']=='V15')['current'])
        self.assertNotIn('cityStrategy',plan)
        msg,calc=[],[]
        business_details('OwnerValue',dict(samples=12,busy=100,tasks=28,urgent=1,perMinute=1200,net=1200),msg,calc)
        self.assertTrue(msg and calc)
        evidence=Evidence()
        evidence.portfolio.tables['decision-alternatives'].append(dict(
            actor=1,id=5,through=200,goal='DispatchPaid',selected=True))
        evidence.operating[1].update({200:500,201:-100,1200:200,1201:300})
        self.assertEqual(100,next(decision_outcomes(evidence,1300))['operatingMinor'])
        self.assertFalse(next(decision_outcomes(evidence,700))['complete'])

    def test_bad_city_switches_are_not_ignored(self):
        plan=read(ROOT/'docs/research/e6-12/lab.json')
        with tempfile.TemporaryDirectory() as folder:
            for changes in (dict(cityTrial={'migration':1}),dict(cityTrial={'unknown':True}),
                            dict(economy='real-economy-v1-17')):
                with self.assertRaisesRegex(ValueError,'1.18'):
                    expand(dict(plan,**changes),Path(folder))

    def test_history_does_not_read_later_samples(self):
        base=dict(initial=20,maximum=40,enabled=True,employment=80,purchasing=75,food=95,other=50,
                  fiscal=60,roads=45,smoothed=65)
        checks=[dict(base,tick=200,before=20,rate=10,change=1,reason='Growth'),
                dict(base,tick=300,before=21,rate=0,change=0,reason='Food'),
                dict(base,tick=400,before=21,rate=-5,change=-1,reason='Crisis')]
        windows=[dict(startTick=0,endTick=400,cityChecks=checks)]
        source=dict(community=[dict(tick=t,city={}) for t in (100,200,300,400)],industrial=dict(windows=windows))
        observed=[r['city']['migration'] for r in population_history(source)]
        self.assertEqual(['Pending','Growth','Food','Crisis'],[r['reason'] for r in observed])
        self.assertEqual([0,1,1,1],[r['arrivals'] for r in observed])
        self.assertEqual([0,0,0,1],[r['departures'] for r in observed])
        self.assertFalse(any('migration' in r['city'] for r in source['community']))
        tables={}
        export_migration(lambda k,v,*_:tables.update({k:list(v)}),windows)
        self.assertEqual(['Food'],[r['reason'] for r in tables['migration-blockers']])
        self.assertEqual(20,tables['population-history'][-1]['residents'])

    def test_itinerary_counts_as_delegation_even_without_a_factory_trip(self):
        obj=CityExport()
        obj.event(dict(type='RouteDeparture',entityId=2,reasonCode='42'),1)
        obj.event(dict(type='RouteCompleted',entityId=2),1)
        diagnostics=dict(tick=40,vehicles={'42':dict(automaticTrips=0,handlingTicks=3)})
        tables={}
        obj.output(lambda k,v,*_:tables.update({k:list(v)}),diagnostics,{}, {},
                   dict(vehicles=[dict(owner=dict(value=1),id=42,modelId='sputnik20')]))
        row=tables['vehicle-usage'][0]
        self.assertEqual((1,1,0),(row['departures'],row['completedItineraries'],row['automaticTrips']))
        self.assertEqual(1,tables['owner-business-summary'][0]['everAutomatic'])

    def test_price_is_not_a_rotation_and_idle_is_not_a_trip(self):
        export=CityExport()
        for tick,item,price in ((1,'bread',300),(2,'bread',250),(4,'bread',0),(6,'pastry',800)):
            export.event(dict(type='ShelfChanged',entityId=1,tick=tick,itemId=item,amountMinor=price,
                              reasonCode='Open' if price else 'Closed'),1)
        export.event(dict(type='BuildingUpgraded',entityId=1,tick=8,reasonCode='2'),1)
        diagnostics=dict(tick=10,shops=[dict(shop=1,actor=1,level=2,shelves=[dict(shelf=dict(item='pastry',open=True))])],
                         vehicles={'42':dict(automaticTrips=0,handlingTicks=0,idle=dict(current=8,byReason={'Parked':8}))})
        tables={}
        export.output(lambda k,v,*_:tables.update({k:list(v)}),diagnostics,
                      dict(cityPolicy=dict(development=dict(extraShelf=True,startingCart=True))),{},
                      dict(vehicles=[dict(owner=dict(value=1),id=42,modelId='sputnik20')]))
        row=tables['owner-business-summary'][0]
        self.assertEqual((3,1,1,0,1),(row['slots'],row['rotations'],row['upgrades'],row['everAutomatic'],row['idleNow']))
        usage=tables['shelf-utilization'][0]
        self.assertEqual((22,7),(usage['slotTicks'],usage['occupiedTicks']))
        self.assertEqual('bread',tables['shelf-rotation'][0]['withdrawn'])

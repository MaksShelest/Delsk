"""Проверки сохранённой проекции и отчётов E6.7.9 без запуска нового мира."""
from pathlib import Path
import copy
import csv
import sys
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_lab import ROOT,read
from research_design import apply_design,economy_fields
from research_consumer import flows
from research_lab_presets import city_plan

DATA=ROOT/'docs/research/e6-7-9/data'


class Economy115Tests(unittest.TestCase):
    def setUp(self):
        self.profile=read(DATA/'profile-1.15.json')
        self.plan=city_plan(ticks=240)
        self.plan['economy']=self.profile['id']
        self.design=self.plan['design']=dict(version=1,economy={},actors=[
            dict(actorId=i+2,template='Medium',settings={}) for i in range(self.plan['ordinaryNpcCount'])])

    def test_editable_fields_keep_version_and_validate_contracts(self):
        fields=economy_fields(self.profile)
        key='rules.industry.city.policy.contracts'
        self.assertEqual(['Disabled','Recovery','Always'],fields[key]['range'])
        self.assertEqual(36,sum(k.startswith('rules.workshops.schedule.') for k in fields))
        self.assertNotIn('rules.workshops.cyclePercent',fields)
        for value in ('Recovery','Always','Disabled','unknown',False,0):
            changed=copy.deepcopy(self.profile)
            self.design['economy']={key:value}
            if value not in fields[key]['range']:
                with self.assertRaises(ValueError):
                    apply_design(self.plan,{},changed,{},{})
                continue
            apply_design(self.plan,{},changed,{},{})
            self.assertEqual(value,changed['world']['rules']['industry']['city']['policy']['contracts'])
            self.assertEqual(self.profile['id'],changed['id'])

    def test_funded_shares_are_checked_as_a_whole(self):
        self.design['economy']={'rules.industry.city.policy.shares.0':47}
        with self.assertRaisesRegex(ValueError,'Сумма долей'):
            apply_design(self.plan,{},self.profile,{},{})

    def test_aggregate_flows_include_savings_exactly_once(self):
        city=dict(total=100,initial=150,externalIn=0,externalOut=50,error=0)
        payments=[dict(reason=code,minor=n,**{'from':'WagesSink','to':'External' if code.endswith('Import') else 'actor-1'})
                  for code,n in [('ConsumerImport',30),('DurableImport',20),('ResidentPurchase',12),('DurablePurchase',6)]]
        report=flows(city,payments)
        self.assertEqual((50,18,-50),(report['consumerImports'],report['localResidents'],report['trade']))

    def test_population_and_goods_are_conserved_in_every_measured_world(self):
        with (DATA/'runs.csv').open(encoding='utf-8') as f:
            rows=list(csv.DictReader(f))
        self.assertEqual(9,len(rows))
        for r in rows:
            self.assertEqual(int(r['need']),sum(int(r[k]) for k in ('local','imports','unmet','pending')))
            self.assertEqual((0,0),(int(r['moneyError']),int(r['goodsError'])))
            if r['case'].startswith('C'):
                self.assertEqual(200,int(r['private'])+int(r['unemployed'])+82)
                self.assertEqual(int(r['net']),sum(int(r[k]) for k in ('wallet','regular','durable','savings')))

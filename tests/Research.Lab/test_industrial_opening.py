"""Настройки нового исследования, совместимость и однократный учёт оплаты."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_catalog import GENERATIONS, CURRENT, IDS, LEGACY, policy_label
from research_experiment import build_plan
from research_lab import ROOT, expand, read, write
from research_lab_presets import new_lab_plan, city_plan
from research_sectors import Sectors


class IndustrialOpeningTests(unittest.TestCase):
    def test_hybrid_label_is_bound_to_attempt_and_actor(self):
        from research_catalog import strategy_roles
        applied=dict(configuration=dict(version='v18-choice-1',actors={'1':dict(role='strategy'),'4':dict(role='consultant')}))
        roles=strategy_roles(applied)
        self.assertIn('стратег',policy_label('entrepreneur-v19-stock',roles['1']))
        self.assertIn('консультант',policy_label('entrepreneur-v18-development',roles['4']))
        self.assertIn('Алгоритмический',policy_label('entrepreneur-v19-stock',roles.get('2')))
        self.assertFalse(strategy_roles({}))
        self.assertFalse(strategy_roles(dict(strategy=applied['configuration'])))

    def test_explicit_lab_defaults_and_legacy_templates(self):
        plan = new_lab_plan()
        self.assertEqual('real-economy-v1-14',plan['economy'])
        self.assertEqual('fast',plan['researchMode'])
        self.assertEqual({str(i): 'V9' for i in range(1,5)},plan['generations'])
        self.assertEqual('V9',CURRENT)
        self.assertEqual(('V1','V2','V2P631','V2R6311','V5','V6','V7','V8','V9','V9E','V10','V11','V12','V13','V14','V15','V15.1','V16','V17','V18','V19','V20'),GENERATIONS)
        self.assertIn('V3',policy_label('entrepreneur-v2-planning-631'))
        self.assertIn('V2R6311',policy_label('entrepreneur-v2-recovery-6311'))
        self.assertEqual('real-economy-v1-8',city_plan()['economy'])
        self.assertNotIn('generations',city_plan())
        wizard = build_plan(dict(template='npc-count', profile=plan['economy']))['plan']
        self.assertEqual(max(wizard['factors'][0]['values']),len(wizard['generations']))
        self.assertEqual({CURRENT}, set(wizard['generations'].values()))

    def test_v10_trials_need_supply_and_keep_other_launches_unchanged(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder)
            baseline=read(ROOT/'config/vnext/economy.i4-mobile-equipment.json')
            profile='real-economy-v1-15-supply'
            baseline['id']=profile
            rules=baseline['world']['rules']
            rules['startingSpecializations']=dict(version=1,industrialOpening=True,opening=dict(version=1))
            rules['industry']=dict(supply=dict(serviceTicks=500))
            source=root/'base.json'
            write(source,baseline)
            with patch('research_lab.economy_source',return_value=source):
                plan=dict(new_lab_plan(),economy=profile,generations={str(i):'V10' for i in range(1,5)})
                def resolve(**opening):
                    return expand(dict(plan,opening=opening),root)[2][0]['ordinary']
                self.assertNotIn('productionTrial',resolve())
                for name,t,w in [('T170-neutral',170,5882),('T150-balanced',150,8000),('T170-full',170,10000)]:
                    self.assertEqual(dict(durationPercent=t,wageBasisPoints=w),resolve(productionTrial=name)['productionTrial'])
                for trial in ['T170',None,{},'T150-unknown']:
                    with self.assertRaises(ValueError):
                        resolve(productionTrial=trial)
                del rules['industry']['supply']
                write(source,baseline)
                with self.assertRaises(ValueError):
                    resolve()

    def test_living_requires_profile_and_composes_with_t100(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder)
            baseline=read(ROOT/'config/vnext/economy.i4-mobile-equipment.json')
            profile='real-economy-v1-16'
            baseline['id']=profile
            rules=baseline['world']['rules']
            rules['startingSpecializations']=dict(version=1,industrialOpening=True,opening=dict(version=1))
            rules['industry']=dict(supply=dict(serviceTicks=500))
            source=root/'base.json'
            write(source,baseline)
            with patch('research_lab.economy_source',return_value=source):
                plan=dict(new_lab_plan(),economy=profile,generations={str(i):'V11' for i in range(1,5)})
                with self.assertRaises(ValueError):
                    expand(plan,root)
                rules['industry']['supply']['living']=dict(importPercent=100)
                write(source,baseline)
                for mode in ('B','K','C','D','E','F','G','S','R','T','H','N'):
                    percent={'G':45,'F':68,'S':30}.get(mode,100)
                    a=expand(dict(plan,opening=dict(livingTrial=mode)),root)[2][0]
                    self.assertNotIn('productionTrial',a['ordinary'])
                    living=a['economy']['world']['rules']['industry']['supply']['living']
                    self.assertEqual(percent,living['importPercent'])
                    self.assertEqual(mode!='B',living['delegatePurchases'])
                    self.assertEqual(mode not in ('B','K'),living['delegateFleet'])
                    self.assertEqual(mode not in ('B','K','C','N'),living['invest'])
                    self.assertEqual(mode in ('T','H','N'),living['components'])
                    self.assertEqual(175 if mode in ('R','H','N') else 0,living['regionalMinor'])
                    self.assertEqual(mode not in ('B','K','C','D'),living['sharedMarket'])

    def test_start_filters_and_frozen_roles_are_independent_of_order(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder)
            baseline=read(ROOT/'config/vnext/economy.i4-mobile-equipment.json')
            baseline['world']['rules']['startingSpecializations']=dict(version=1,industrialOpening=True,opening=dict(version=1))
            baseline['id']=new_lab_plan()['economy']
            source=root/'base.json'
            write(source,baseline)
            with patch('research_lab.economy_source',return_value=source):
                def resolve(**opening):
                    return expand(dict(new_lab_plan(),opening=opening),root)[2][0]
                self.assertEqual(list(LEGACY),resolve(industries=list(reversed(LEGACY)))['ordinary']['availableIndustries'])
                role=list(IDS[4:])
                configured=resolve(industries=role,mode='manual',frozen=role)
                self.assertEqual(role,[a['industryId'] for a in configured['ordinary']['specializationRoster']])
                self.assertEqual(new_lab_plan()['generations'],configured['controllers']['generations'])
                for bad in ([],['food','food'],['unknown'],[None]):
                    with self.assertRaises(ValueError):
                        resolve(industries=bad)
                with self.assertRaises(ValueError):
                    resolve(industries=list(LEGACY),mode='manual',frozen=role)

    def test_one_sale_two_events_and_no_invented_finances(self):
        rules=dict(startingSpecializations=dict(opening=dict(version=1),industrialOpening=True),
                   development=dict(industries=[dict(id='woodworking',products=[dict(itemId='plank')])]))
        scenario=dict(economy=rules,buildings=[dict(id=8,ownerId=1)],startingSpecializationRoster=[
            dict(actorId=1,industryId='woodworking'),dict(actorId=2,industryId='chemical')])
        sectors=Sectors(scenario,dict(tick=12))
        for kind,actor in [('ShopPurchase',2),('ShopRevenue',1)]:
            sectors.observe(dict(type=kind,actorId=dict(value=actor),tick=7,itemId='plank',quantity=3,amountMinor=90,reasonCode='8'))
        result=sectors.report({}, {}, True)
        self.assertEqual(8,len(result['rows']))
        self.assertEqual(90,sum(row['salesMinor'] for row in result['rows']))
        self.assertEqual([dict(seller='woodworking',buyer='chemical',paidMinor=90)],result['links'])
        self.assertIsNone(result['rows'][0]['capitalMinor'])
        self.assertIsNone(result['rows'][0]['operatingMinor'])
        self.assertIsNone(result['rows'][0]['lineTicks'])
        self.assertFalse(sectors.report({}, {}, False))
        self.assertFalse(Sectors({},{}).report({}, {}, True))

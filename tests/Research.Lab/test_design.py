"""E4. Контракт плана с обычной картой и индивидуальными настройками."""
import copy
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from research_design import economy_fields
from research_lab import ROOT, Lab, command, expand, read, write
from research_lab_presets import INDUSTRIAL_PROFILE, city_plan, industrial_plans, real_economy_plans, sustainable_plans


class DesignTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.plan = city_plan(ticks=12)
        self.plan['design'] = dict(version=1, economy={}, actors=[
            dict(actorId=2, template='Hard', settings=dict(cashReserveMinor=4220)),
            dict(actorId=3, template='Medium', settings={}),
            dict(actorId=4, template='Easy', settings={})])
        source = patch('research_lab.economy_source', return_value=ROOT/'config/vnext/economy.i4-mobile-equipment.json')
        source.start()
        self.addCleanup(source.stop)

    def test_generations_round_trip_preserves_world_and_legacy_default(self):
        from research_lab_presets import entrepreneur_plans
        plans, guides = entrepreneur_plans()
        self.assertEqual(len(plans),4)
        control, new, pair, mixed = plans
        def arms(plan):
            saved = self.root/'plan.json'
            write(saved,plan)
            return expand(read(saved),self.root)[2]
        self.assertNotIn('generations',arms(self.plan)[0]['controllers'])
        self.assertEqual(set(guides),{p['id'] for p in plans})
        first, second = arms(pair)
        for key in ('ordinary','economy','electionPolicy'):
            self.assertEqual(first[key],second[key])
        self.assertEqual(first['controllers'],arms(control)[0]['controllers'])
        self.assertEqual(second['controllers'],arms(new)[0]['controllers'])
        versions = arms(mixed)[0]['controllers']['generations']
        self.assertEqual(5,list(versions.values()).count('V2'))
        self.assertEqual(5,list(versions.values()).count('V1'))
        self.assertEqual('V2',arms(dict(self.plan,generations={'1':'V2','2':'V1'}))[0]['controllers']['generations']['1'])
        for bad in ({'1':'V3'},{'30':'V2'},[],{'2':None}):
            with self.assertRaises(ValueError):
                arms(dict(self.plan,generations=bad))
        with self.assertRaises(ValueError):
            arms(dict(new,electionPolicy=dict(human='ballot-only',ballot='self',continueAfterVictory=True)))

    def test_planner_comparison_and_individual_versions(self):
        from research_lab_presets import planning_plans
        pair, mixed = planning_plans()[0]
        a, b = expand(pair,self.root)[2]
        self.assertEqual(a['ordinary'],b['ordinary'])
        self.assertEqual(set(a['controllers']['generations'].values()),{'V2'})
        self.assertEqual(set(b['controllers']['generations'].values()),{'V2P631'})
        recovered, sample = planning_plans(recovery=True)[0]
        self.assertNotEqual(pair['id'], recovered['id'])
        control, candidate = expand(recovered,self.root)[2]
        self.assertEqual(control['ordinary'],candidate['ordinary'])
        self.assertEqual(set(candidate['controllers']['generations'].values()),{'V2R6311'})
        self.assertEqual(sample['generations']['1'],'V2R6311')
        mixed['generations'].update({'1':'V2P631','2':'V2','3':'V1','4':'V2R6311'})
        lab = Lab(self.root, lambda *args: (0, {}))
        key = lab.enqueue(mixed)
        saved = Lab(self.root, lambda *args: (0, {}))
        cmd = command(self.root/key, saved.series[0]['jobs'][0], self.root/'out')
        self.assertEqual(mixed['generations'], read(Path(cmd[cmd.index('--controllers')+1]))['generations'])
        self.assertEqual(mixed, saved.views.series(key)['plan'])

    def test_mixed_generations_reach_runner_after_queue_reload(self):
        from research_lab_presets import entrepreneur_plans
        mixed = entrepreneur_plans()[0][-1]
        lab = Lab(self.root, lambda *args: (0, {}))
        key = lab.enqueue(mixed)
        saved = Lab(self.root, lambda *args: (0, {}))
        cmd = command(self.root/key, saved.series[0]['jobs'][0], self.root/'out')
        actual = read(Path(cmd[cmd.index('--controllers')+1]))
        self.assertEqual(mixed['generations'], actual['generations'])
        self.assertEqual(mixed, saved.views.series(key)['plan'])

    def test_opening_pins_override_fixed_choices_and_default_first_is_automatic(self):
        profile = read(ROOT/'config/vnext/economy.i4-mobile-equipment.json')
        profile['world']['rules']['startingSpecializations'] = dict(version=1, opening=dict(version=1))
        path = self.root/'opening.json'
        write(path,profile)
        with patch('research_lab.economy_source', return_value=path):
            def options(**opening):
                return expand(dict(self.plan,opening=opening),self.root)[2][0]['ordinary']
            self.assertNotIn('startingIndustry',options())
            self.assertEqual('random',options(mode='random')['specializationMode'])
            self.assertEqual(104,options(maximumPercent=104)['maximumSupportPercent'])
            self.assertEqual(100,options(bonus=False)['maximumSupportPercent'])
            self.plan['design']['actors'][0]['industry']='materials'
            fixed=options(mode='manual',frozen=['food','woodworking','dairy','food'])
            self.assertEqual(['food','materials','dairy','food'],[a['industryId'] for a in fixed['specializationRoster']])
            for bad in [dict(mode='manual'),dict(maximumPercent=121),dict(bonus='yes'),dict(frozen=['dairy'])]:
                with self.assertRaises(ValueError):
                    options(**bad)

    def test_real_economy_matrix_uses_the_same_roster_seed_and_time(self):
        plans = real_economy_plans()
        self.assertEqual(len(plans), 4)
        conditions = set()
        for plan in plans:
            self.assertEqual((plan['seeds'], plan['ticks'], plan['ordinaryDifficulty']), ([42], 10000, 'Medium'))
            self.assertEqual(plan['design'], plans[0]['design'])
            _, _, arms = expand(plan, self.root)
            self.assertEqual(['Strategic E3']*3, [a['template'] for a in arms[0]['controllers']['researchActors']])
            conditions.add((Path(plan['scenario']).name, plan['economy']))
        self.assertEqual(conditions, {(map_name, profile)
            for map_name in ['compact-valley-i6c8c.json', 'long-tract-v1.json']
            for profile in ['ordinary-current', 'real-economy-v1']})

    def test_sustainable_templates_change_only_the_declared_factor(self):
        plans = sustainable_plans()
        self.assertEqual(len(plans), 7)
        src = ROOT/'docs/research/e5-2/real-v1-1.json'
        old = ROOT/'docs/research/e5-1/real-v1.json'
        with patch('research_lab.economy_source', side_effect=lambda p, _: old if p['economy'] == 'real-economy-v1' else src):
            for plan in plans:
                with self.subTest(plan=plan['id']):
                    _, _, arms = expand(plan, self.root)
                    self.assertEqual(2 if plan['factors'] else 1, len(arms))
                    self.assertTrue(all(a['ordinary']['difficulty'] == 'Medium' for a in arms))
                    if plan['id'] == 'e52-pair':
                        self.assertEqual(['real-economy-v1', 'real-economy-v1-1'], [a['economy']['id'] for a in arms])
                    elif len(arms) == 2:
                        key = plan['factors'][0]['path'].split('.')[-1]
                        rules = [a['economy']['world']['rules']['enterpriseSupply'] for a in arms]
                        self.assertEqual(plan['factors'][0]['values'], [r.pop(key) for r in rules])
                        self.assertEqual(rules[0], rules[1])

    def test_axes_are_independent_and_do_not_mutate_source(self):
        self.plan['factors'] = [dict(path='world.population', values=[20, 30]),
                                dict(path='actor.3.template', values=['Medium', 'reference-v1'])]
        before = copy.deepcopy(self.plan)
        _, _, arms = expand(self.plan, self.root)
        self.assertEqual(self.plan, before)
        self.assertEqual([(20, 'Medium'), (20, 'reference-v1'), (30, 'Medium'), (30, 'reference-v1')],
                         [(a['economy']['world']['population'], a['controllers']['researchActors'][1]['template']) for a in arms])
        self.assertTrue(all(a['controllers']['researchActors'][0]['settings']['cashReserveMinor'] == 4220 for a in arms))

    def test_industrial_templates_follow_exported_fields_and_keep_comparisons_paired(self):
        # Фикстура структуры. Переставляем объекты, чтобы шаблон не мог полагаться на номер строки.
        original = ROOT/'docs/research/e5-2/real-v1-1.json'
        profile = read(original)
        profile['id'] = INDUSTRIAL_PROFILE
        w = profile['world']
        w['labor']['industrial'] = dict(retentionTicks=81, attritionTicks=180, migrationEmploymentPercent=80)
        w['rules']['workshops']['staffLimit'] = 20
        w['rules']['enterpriseSupply'].update(industrialPlanning=True, investmentHorizonTicks=24000)
        for rows in [w['recipes'], w['buildingTypes'], w['equipmentTypes'], w['rules']['fleet']['models']]:
            rows.reverse()
        src = self.root/'resolved.json'
        write(src, profile)
        fields = economy_fields(profile)
        staff = next(k for k, row in fields.items() if row['label'] == 'saw_planks' and row['key'] == 'requiredStaff')
        self.assertEqual([1,20], fields[staff]['range'])
        self.assertIs(fields['labor.industrial.useCalendarGrowth']['value'], False)
        self.assertIs(fields['rules.enterpriseSupply.useLegacyInvestment']['value'], False)
        self.assertEqual(fields['rules.enterpriseSupply.investmentHorizonTicks']['value'], 24000)
        self.assertIn('resources.0.public.regenerationTicks', fields)
        self.assertIn('items.0.unitVolume', fields)
        self.assertEqual([1,5], economy_fields(read(original))['recipes.0.requiredStaff']['range'])
        plans = {p['id']: p for p in industrial_plans(profile)}
        self.assertEqual(len(plans), 7)
        self.assertEqual(plans['e54-standard'], city_plan('e54-standard', 'E5.4 · Стандартная экономика',
                                                     map_path='scenarios/vnext/long-tract-v2.json', human='ballot-only') | dict(economy=INDUSTRIAL_PROFILE))
        self.assertEqual(plans['e54-industry']['ticks'], 30000)
        with patch('research_lab.economy_source', side_effect=lambda p, _: src if p['economy']==INDUSTRIAL_PROFILE else original):
            def arms(name):
                plan = plans['e54-'+name]
                before = copy.deepcopy(plan)
                result = expand(plan, self.root)[2]
                self.assertEqual(plan, before)
                return result
            for name in ('labor', 'transport'):
                control, *variants = arms(name)
                self.assertEqual(control['economy']['world'], w)
                changed = set()
                for variant in variants:
                    self.assertEqual(control['controllers'], variant['controllers'])
                    keys = [k for k, v in variant['factors'].items() if v != control['factors'][k]]
                    self.assertEqual(len(keys), 1)
                    key = keys[0]
                    changed.add(key)
                    expected = copy.deepcopy(w)
                    node = expected
                    *parts, field = key.split('.')[1:]
                    for part in parts:
                        node = node[int(part)] if isinstance(node, list) else node[part]
                    node[field] = variant['factors'][key]
                    self.assertEqual(variant['economy']['world'], expected)
                self.assertEqual(changed, set(control['factors']))
            self.assertIn('world.'+staff, arms('labor')[0]['factors'])
            self.assertEqual(81, arms('labor')[0]['factors']['world.labor.industrial.retentionTicks'])
            self.assertEqual(['woodworking', 'food', 'dairy', 'materials'],
                             [a['controllers']['researchActors'][0]['industry'] for a in arms('sectors')])
            small, large = arms('competition')
            self.assertEqual([6,10], [a['ordinary']['npcCount'] for a in (small, large)])
            self.assertEqual(small['controllers']['researchActors'], large['controllers']['researchActors'][:6])
            old, new = arms('versions')
            self.assertEqual(old['controllers'], new['controllers'])
            self.assertEqual(old['ordinary'], new['ordinary'])
            self.assertEqual([old['economy']['id'], new['economy']['id']], ['real-economy-v1-1', INDUSTRIAL_PROFILE])
            for key, value in [('ordinary.npcCount', 11), ('ordinary.npcCount', 2), ('actor.2.industry', 'unknown')]:
                with self.assertRaises(ValueError):
                    expand(self.plan | dict(factors=[dict(path=key, values=[value])]), self.root)

    def test_template_and_actor_identity_survive_the_queue(self):
        lab = Lab(self.root, lambda *args: (0, {}))
        saved = lab.views.save_profile(dict(kind='actor', name='Первый', value=self.plan['design']['actors'][0]))
        self.assertEqual(read(Path(saved[0]['path'])), self.plan['design']['actors'][0])
        key = lab.enqueue(self.plan)
        cmd = command(self.root/key, lab.series[0]['jobs'][0], self.root/'out')
        self.assertIn('--new-game', cmd)
        self.assertEqual(read(Path(cmd[cmd.index('--controllers')+1]))['researchActors'], self.plan['design']['actors'])

    def test_old_profile_and_named_template_survive_queue_reload_and_copy(self):
        plan = self.plan | dict(scenario='scenarios/vnext/long-tract-v1.json',
                                economy='ordinary-current', economyName='Мой старый профиль')
        lab = Lab(self.root, lambda *args: (0, {}))
        template = dict(profile=plan['economy'], name=plan["economyName"], changes={})
        lab.views.save_profile(dict(kind='balance', name=template['name'], value=template))
        key = lab.enqueue(plan)
        saved = Lab(self.root, lambda *args: (0, {}))
        duplicate = saved.views.manage(dict(action='duplicate', id=key))['plan']
        self.assertEqual(duplicate, plan)
        duplicate['economy'] = city_plan()['economy']
        self.assertNotEqual(duplicate['economy'], plan['economy'])
        self.assertEqual(saved.views.series(key)['plan'], plan)
        self.assertEqual(read(Path(saved.views.profiles()[0]['path'])), template)

    def test_no_unknown_economy_fields_or_oversized_designs(self):
        for factors in [[dict(path='world.rules.movement.version', values=[1])],
                        [dict(path='actor.5.template', values=['Easy'])],
                        [dict(path='actor.2.savingWeight', values=list(range(32))),
                         dict(path='actor.3.savingWeight', values=[1, 2, 3])]]:
            with self.subTest(factors=factors), self.assertRaises(ValueError):
                expand(self.plan | dict(factors=factors), self.root)

    def test_llm_template_requires_routing(self):
        self.plan['design']['actors'][0]['template'] = 'Medium+LLM'
        with self.assertRaisesRegex(ValueError, 'LLM'):
            expand(self.plan, self.root)

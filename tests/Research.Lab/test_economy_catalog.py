"""Идентификаторы старых планов не зависят от статуса следующего выпуска."""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from research_lab import (CLASSIC_ECONOMY, CURRENT_ECONOMY, ORDINARY_PROFILES, PROFILE_CATALOG,
                          current_profile, profile_label)


class EconomyCatalogTests(unittest.TestCase):
    def test_explicit_release_and_stable_lab_keys(self):
        self.assertEqual('real-economy-v1-8', CURRENT_ECONOMY)
        self.assertEqual('ordinary-current', CLASSIC_ECONOMY)
        self.assertEqual('i6c8d', ORDINARY_PROFILES['ordinary-current'])
        self.assertEqual('real-v1', ORDINARY_PROFILES['real-economy-v1'])
        self.assertEqual('real-v1-1', ORDINARY_PROFILES['real-economy-v1-1'])
        self.assertEqual('real-v1-2', ORDINARY_PROFILES['real-economy-v1-2'])
        self.assertEqual('real-v1-8', ORDINARY_PROFILES[CURRENT_ECONOMY])
        self.assertEqual('Классическая экономика', profile_label('vnext-i6c8d-economic-balance-1'))
        self.assertEqual('Реалистичная экономика 1.0', profile_label('real-economy-v1'))
        self.assertEqual('Реалистичная экономика 1.1', profile_label('real-economy-v1-1'))
        self.assertEqual('Реалистичная экономика 1.8', profile_label(CURRENT_ECONOMY))
        self.assertEqual('real-v1-11', ORDINARY_PROFILES['real-economy-v1-11'])
        self.assertEqual('Реалистичная экономика 1.11', profile_label('real-economy-v1-11'))
        for row in PROFILE_CATALOG:
            self.assertTrue(row['description'].strip() and row['version'].strip())
            self.assertEqual(profile_label(row['id']), profile_label(row['key']))

    def test_archived_economies_have_titles_without_becoming_new_game_choices(self):
        from research_lab import ROOT, read
        catalog = {row['id']: row for row in PROFILE_CATALOG}
        for source in (ROOT / 'config/vnext').glob('economy.*.json'):
            profile_id = read(source)['id']
            row = catalog[profile_id]
            self.assertEqual(source.relative_to(ROOT).as_posix(), row['source'])
            self.assertEqual(profile_label(profile_id), profile_label(row['source']))
            self.assertEqual('historical', row['status'])
            self.assertNotIn('choice', row)
            self.assertNotIn(row['key'], ORDINARY_PROFILES)
        for scenario in (ROOT / 'scenarios/vnext').glob('*.json'):
            if profile_id := read(scenario).get('economyProfileId'):
                self.assertIn(profile_id, catalog)
        for row in PROFILE_CATALOG:
            self.assertTrue(row['name'].strip())
            self.assertNotEqual(row['name'], row['id'])
            if row['status'] == 'historical' and 'choice' not in row:
                self.assertNotIn(row['key'], ORDINARY_PROFILES)
        self.assertEqual('Экономика соперников', profile_label('vnext-g1-npc-economy-1'))

    def test_current_first_then_numeric_releases_classic_and_custom(self):
        from research_lab_presets import ordered_profiles
        future = dict(key='future',version='1.10',choice=11,status='current',export='real-v1-10')
        old = [p | dict(status='historical') if p['status']=='current' else p for p in PROFILE_CATALOG]
        rows = ordered_profiles([*reversed(old),future | dict(key='1.9',version='1.9',status='historical'),future])
        self.assertEqual([p['version'] for p in rows[:11]],['1.10','1.9','1.8','1.7','1.6','1.5','1.4','1.3','1.2','1.1','1.0'])
        self.assertEqual([p['key'] for p in rows[11:13]],[CLASSIC_ECONOMY,'custom'])
        self.assertEqual(len(PROFILE_CATALOG)+2,len(rows))

    def test_current_is_not_guessed_from_version_or_position(self):
        old = [p | {'status':'historical'} if p['status'] == 'current' else p for p in PROFILE_CATALOG]
        release = dict(id='v1-10', key='released', version='1.10', choice=1+max(p.get('choice',0) for p in old), export='real-v1-10', status='current')
        experimental = dict(id='v9', key='candidate', version='9.0', status='research', export='candidate')
        self.assertEqual(release, current_profile([experimental, release, *old]))
        for bad in [old, [release, *PROFILE_CATALOG], [experimental | {'status':'current'}, *old],
                    [release | {'choice':-1}, *old], [release | {'choice':0}, *old],
                    [experimental | {'choice':3}, *PROFILE_CATALOG]]:
            with self.assertRaises(ValueError):
                current_profile(bad)

    def test_map_identity_dimensions_and_comparison_presets(self):
        from research_lab import ROOT, read
        from research_lab_presets import CITY_MAPS, city_plan, sustainable_plans
        self.assertEqual('scenarios/vnext/long-tract-v3.json', city_plan()['scenario'])
        self.assertEqual({'long_tract_v1', 'long_tract_v2', 'long_tract_v3', 'compact_valley_v2', 'compact_valley_i6c8c', 'woodland_region_i6c8c'},
                         {m['id'] for m in CITY_MAPS})
        for item in CITY_MAPS:
            source = read(ROOT/item['path'])
            self.assertEqual((item['id'], item['width'], item['height'], item['maxNpcs']+1),
                             (source['id'], source['mapWidth'], source['mapHeight'], source['layout']['maxParticipants']))
            for cells in item['preview'].values():
                self.assertTrue(cells and all(0 <= i < item['width']*item['height'] for i in cells))
        for plan in sustainable_plans():
            self.assertEqual('scenarios/vnext/long-tract-v1.json', plan['scenario'])
            self.assertEqual('real-economy-v1-1', plan['economy'])

    def test_wizard_reuses_ordinary_defaults_but_respects_old_profiles(self):
        from research_experiment import build_plan
        from research_lab_presets import city_plan
        current = build_plan(dict(template='wages'))['plan']
        for field in ('scenario', 'ticks', 'economy'):
            self.assertEqual(city_plan()[field], current[field])
        for key, expected in [('current', 'vnext-i6c8d-economic-balance-1'),
                              ('historical', 'vnext-i6c72-wages-1'),
                              ('real-economy-v1', 'real-economy-v1'), ('real-economy-v1-1', 'real-economy-v1-1')]:
            plan = build_plan(dict(template='wages', profile=key))['plan']
            self.assertEqual(expected, plan['science']['profileId'])
        with self.assertRaises(ValueError):
            build_plan(dict(template='wages', profile='historical', map=current['scenario']))

    def test_editable_industry_plans(self):
        from research_lab_presets import industry_plans
        plans, guides = industry_plans()
        self.assertEqual(len(plans), 8)
        self.assertEqual({p['id'] for p in plans}, set(guides))
        self.assertTrue(all(p['economy'] == 'real-economy-v1-7' and p['factors'] for p in plans))
        cases = {p['id']: p['factors'][0]['values'] for p in plans}
        self.assertEqual(cases['e564-size'], [3, 9])
        self.assertEqual(cases['e564-tech'], [False, True])
        self.assertEqual(cases['e564-profiles'], ['real-economy-v1-6', 'real-economy-v1-7'])

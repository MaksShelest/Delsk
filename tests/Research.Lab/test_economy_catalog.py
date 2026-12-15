"""Идентификаторы старых планов не зависят от статуса следующего выпуска."""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from research_lab import (CLASSIC_ECONOMY, CURRENT_ECONOMY, ORDINARY_PROFILES, PROFILE_CATALOG,
                          current_profile, profile_label)


class EconomyCatalogTests(unittest.TestCase):
    def test_explicit_release_and_stable_lab_keys(self):
        self.assertEqual('real-economy-v1-1', CURRENT_ECONOMY)
        self.assertEqual('ordinary-current', CLASSIC_ECONOMY)
        self.assertEqual('i6c8d', ORDINARY_PROFILES['ordinary-current'])
        self.assertEqual('real-v1', ORDINARY_PROFILES['real-economy-v1'])
        self.assertEqual('real-v1-1', ORDINARY_PROFILES[CURRENT_ECONOMY])
        self.assertEqual('Классическая экономика', profile_label('vnext-i6c8d-economic-balance-1'))
        self.assertEqual('Реалистичная экономика 1.0', profile_label('real-economy-v1'))
        self.assertEqual('Реалистичная экономика 1.1', profile_label(CURRENT_ECONOMY))
        for row in PROFILE_CATALOG:
            self.assertTrue(row['description'].strip() and row['version'].strip())
            self.assertEqual(profile_label(row['id']), profile_label(row['key']))

    def test_current_is_not_guessed_from_version_or_position(self):
        old = [p | {'status':'historical'} if p['status'] == 'current' else p for p in PROFILE_CATALOG]
        release = dict(id='v1-10', key='released', version='1.10', choice=3, export='real-v1-10', status='current')
        experimental = dict(id='v9', key='candidate', version='9.0', status='research', export='candidate')
        self.assertEqual(release, current_profile([experimental, release, *old]))
        for bad in [old, [release, *PROFILE_CATALOG], [experimental | {'status':'current'}, *old]]:
            with self.assertRaises(ValueError):
                current_profile(bad)

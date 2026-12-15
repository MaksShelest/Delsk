"""Идентификатор попытки принадлежит запущенным сборкам."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
import research_lab_launch as launch


class RunnerBuildTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.runner = self.root/'Research.Runner.dll'
        self.runner.write_bytes(b'runner')
        self.core = self.root/'Simulation.Core.dll'
        self.core.write_bytes(b'core')
        self.stamp = self.root/'startup'/'runner-stamp.json'
        self.stamp.parent.mkdir()
        for key, value in (('RUNNER', self.runner), ('source_fingerprint', lambda: 'c'*64),
                           ('git_head', lambda: 'a'*40), ('git_dirty', lambda: False)):
            mock = patch.object(launch, key, value)
            mock.start()
            self.addCleanup(mock.stop)

    def test_clean_checkout_and_old_receipt_do_not_verify_unknown_dll(self):
        self.assertIsNone(launch.runner_build(self.root)['commit'])
        self.stamp.write_text('{"commit":"unverified"}', encoding='utf-8')
        self.assertFalse(launch.fresh(self.root))
        self.assertIsNone(launch.runner_build(self.root)['commit'])
        launch.write_build_stamp(self.stamp, launch.build_inputs())
        self.assertTrue(launch.fresh(self.root))
        with patch.object(launch, 'git_head', return_value='b'*40):
            self.assertEqual('a'*40, launch.runner_build(self.root)['commit'])
            self.core.write_bytes(b'different-core')
            build = launch.runner_build(self.root)
            self.assertFalse(launch.fresh(self.root))
            self.assertEqual('dll-mismatch', build['reason'])
            self.assertIsNone(build['commit'])

    def test_unstable_or_dirty_tree_never_produces_a_verified_commit(self):
        with patch.object(launch, 'git_dirty', return_value=True):
            before = launch.build_inputs()
            launch.write_build_stamp(self.stamp, before)
            self.assertIsNone(launch.runner_build(self.root)['commit'])
        self.assertFalse(launch.fresh(self.root))
        launch.write_build_stamp(self.stamp, before)
        self.assertEqual('checkout-changed', launch.runner_build(self.root)['reason'])
        with self.assertRaises(ValueError):
            launch.write_build_stamp(self.stamp, before | dict(sources='d'*64))

    def test_developer_bundle_identified_without_git_or_sdk(self):
        launch.write_build_stamp(self.runner.with_name('runner-stamp.json'), launch.build_inputs(), self.runner)
        with patch.object(launch, 'git_head', return_value=None):
            build = launch.runner_build(self.root)
        self.assertEqual('a'*40, build['commit'])
        self.assertEqual(launch.runner_digest(), build['assembliesSha256'])
        import hashlib
        hashes = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in self.root.glob('*.dll')}
        passport = dict(sha=build['commit'], build=build, binaries=hashes)
        manifest = dict(commit=build['commit'])
        self.assertEqual(build['commit'], launch.verified_attempt_commit(passport, manifest))
        self.assertIsNone(launch.verified_attempt_commit(passport, dict(commit='b'*40)))
        hashes['Simulation.Core.dll'] = 'e'*64
        self.assertIsNone(launch.verified_attempt_commit(passport, manifest))

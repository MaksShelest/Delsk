"""Один и тот же родитель и дочерний процесс на Windows и Linux."""
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from run_research_series import run_checked

CHILD = """
import json, sys, time
from pathlib import Path
path, mode = Path(sys.argv[1]), sys.argv[2]
start = time.monotonic()
while True:
    seconds = time.monotonic() - start
    if mode == 'cooperative' and path.with_name('run-timeout.json').exists():
        path.with_name('partial').write_text('ok')
        sys.exit(2)
    if mode == 'resume' and seconds >= 3.4:
        break
    if mode == 'lost' and seconds > .3:
        time.sleep(18)
        break
    pause = min(seconds, 3) if mode not in ('wait','cooperative') else 0
    status = 'paused' if pause == seconds else 'waiting-model'
    path.write_text(json.dumps(dict(version=3, status=status, elapsedSeconds=seconds,
                                    pauseSeconds=pause)), encoding='utf-8')
    time.sleep(.12)
"""


class ActiveBudgetTests(unittest.TestCase):
    def run_child(self, mode, interactive=True):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)/'run-progress.json'
            result = run_checked(mode, 2, folder, [sys.executable, '-c', CHILD, str(path), mode],
                               lab_progress=path if interactive else None, lab_grace=1)
            if mode == 'cooperative':
                self.assertEqual('ok', path.with_name('partial').read_text())
            return result

    def test_no_hidden_limit(self):
        from research_lab import run_budget
        from research_lab_presets import city_plan
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)/'run-progress.json'
            plan = city_plan()
            self.assertIsNone(plan['timeoutSeconds'])
            budget = run_budget(plan, {}, path.parent, [], interactive=True)
            self.assertIsNone(budget)
            code, meta = run_checked('unlimited', budget, folder,
                                     [sys.executable,'-c','import time; time.sleep(.5)'],
                                     lab_progress=path, lab_grace=1)
            self.assertEqual(0, code)
            self.assertIsNone(meta['budget']['limitSeconds'])
            self.assertIsNone(meta['budget']['remainingSeconds'])
            self.assertFalse(meta.get('forced') or meta.get('timed_out'))
            self.assertFalse(path.with_name('run-timeout.json').exists())

    def test_recovery_tick_identifies_the_remaining_file(self):
        import hashlib
        from research_lab import checkpoint_path, checkpoint_files, verified_tick
        with tempfile.TemporaryDirectory() as folder:
            attempt = Path(folder)/'2'
            main = checkpoint_path(attempt)
            backup = main.with_suffix('.json.bak')
            def store(path,tick):
                content = str(tick).encode()
                path.write_bytes(content)
                return dict(tick=tick,bytes=len(content),sha256=hashlib.sha256(content).hexdigest())
            progress = dict(checkpointTick=2000,recoveryFile=store(main,2000),recoveryBackup=store(backup,1000))
            def current():
                return verified_tick(attempt,progress,checkpoint_files(attempt))
            self.assertEqual(2000,current())
            main.write_bytes(b'0000')
            self.assertEqual(1000,current())
            backup.unlink()
            self.assertIsNone(current())

    def test_limit_with_partial_export_stays_timeout(self):
        code, meta = self.run_child('cooperative')
        self.assertEqual((124, 2, True, False), (code, meta['child_exit_code'], meta['timed_out'], meta['forced']))

    def test_long_pause_then_resume(self):
        code, meta = self.run_child('resume')
        self.assertEqual(0, code)
        self.assertGreater(meta['elapsed_seconds'], 3)
        self.assertGreater(meta['budget']['remainingSeconds'], 0)
        self.assertFalse(meta['budget']['paused'])

    def test_wait_counts_and_ci_uses_hard_limit(self):
        code, meta = self.run_child('wait')
        self.assertEqual(124, code)
        self.assertEqual('active-limit', meta['budget']['reason'])
        self.assertTrue(meta['forced'])
        self.assertEqual(124, self.run_child('resume', interactive=False)[0])

    def test_lost_heartbeat(self):
        code, meta = self.run_child('lost')
        self.assertEqual(124, code)
        self.assertEqual('heartbeat-lost', meta['budget']['reason'])

    def test_estimate_uses_progress_before_timeout_only_in_ui(self):
        from research_lab import run_budget
        plan = dict(ticks=10000, mode='algorithmic', ordinaryNpcCount=3)
        job = dict(plan, factors={}, status='running', diagnostics={
            '1':dict(kind='timeout', tick=9488, activeSeconds=1061, elapsedSeconds=2000)})
        series = [dict(plan=plan,jobs=[job])]
        self.assertEqual(1061, run_budget(plan,job,Path('.'),series))
        self.assertEqual(int(61 + 20000 * 1061/9488),run_budget(plan,job,Path('.'),series,interactive=True))
        self.assertIn('тайм-аута', job['budgetSource'])
        self.assertEqual(75,run_budget(dict(plan,timeoutSeconds=75),job,Path('.'),series,interactive=True))

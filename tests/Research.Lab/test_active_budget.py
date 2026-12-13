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
    if mode == 'resume' and seconds >= 3.4:
        break
    if mode == 'lost' and seconds > .3:
        time.sleep(18)
        break
    pause = min(seconds, 3) if mode != 'wait' else 0
    status = 'paused' if pause == seconds else 'waiting-model'
    path.write_text(json.dumps(dict(version=3, status=status, elapsedSeconds=seconds,
                                    pauseSeconds=pause)), encoding='utf-8')
    time.sleep(.12)
"""


class ActiveBudgetTests(unittest.TestCase):
    def run_child(self, mode, interactive=True):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)/'run-progress.json'
            return run_checked(mode, 2, folder, [sys.executable, '-c', CHILD, str(path), mode],
                               lab_progress=path if interactive else None)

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
        self.assertEqual(124, self.run_child('resume', interactive=False)[0])

    def test_lost_heartbeat(self):
        code, meta = self.run_child('lost')
        self.assertEqual(124, code)
        self.assertEqual('heartbeat-lost', meta['budget']['reason'])

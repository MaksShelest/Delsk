"""Проверки выдачи контрольной точки и сохранения исходных данных."""
import io
import json
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
import sys
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'scripts'))
from research_inspection import catalog, package
from research_lab import write
from research_workspace import Workspace


class InspectionTests(unittest.TestCase):
    def test_running_attempt_exposes_only_installed_checkpoints(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            series = dict(id='series', name='Малая долина', plan={'id': 'r31'},
                          jobs=[dict(id='case', attempt=2, seed=17, status='running')])
            lab = SimpleNamespace(workspace=root, series=[series])
            lab.views = Workspace(lab)
            attempt = root/'series/runs/case/2'
            folder = attempt/'world-checkpoints'
            payload = b'authoritative checkpoint sample'
            row = dict(tick=600, file='t600.checkpoint.json', bytes=len(payload), stateHash='a'*64, votingPending=False)
            pending = dict(row, tick=1200, file='t1200.checkpoint.json')
            write(folder/'index.json', dict(version=1, points=[row, pending], unavailable=[]))
            (folder/row['file']).write_bytes(payload)
            (folder/'t1200.checkpoint.json.tmp').write_bytes(b'incomplete')
            write(attempt/'run-progress.json', {'tick': 1093})
            details = catalog(lab, 'series', 'case', 2)
            self.assertEqual(1093, details['horizon'])
            self.assertEqual([600], [p['tick'] for p in details['points']])
            self.assertFalse(details['canReconstruct'])
            with package(lab, 'series', 'case', 2, 600, None) as stream:
                with zipfile.ZipFile(io.BytesIO(stream.read())) as archive:
                    self.assertEqual(payload, archive.read('checkpoint.json'))
                    descriptor = json.loads(archive.read('inspection.json'))
                    self.assertEqual(('17', 600, 2), (descriptor['seed'], descriptor['tick'], descriptor['attempt']))
                    self.assertNotIn('economyName', descriptor)
            series['plan']['economyName'] = 'Мой вариант лесопилки'
            with package(lab, 'series', 'case', 2, 600, None) as stream:
                with zipfile.ZipFile(stream) as archive:
                    self.assertEqual('Мой вариант лесопилки', json.loads(archive.read('inspection.json'))['economyName'])
                    self.assertEqual(payload, archive.read('checkpoint.json'))
            self.assertEqual(payload, (folder/row['file']).read_bytes())
            with self.assertRaises(ValueError):
                package(lab, 'series', 'case', 2, 1200, None)
            self.assertEqual([], catalog(lab, 'series', 'case', 1)['points'])

"""E4.1. Снимок исследователя не меняет попытку и не использует открытую форму."""
import hashlib
import gzip
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from research_analysis import Filtered, Snapshot, check_stream, economic_package


class AnalysisTests(unittest.TestCase):
    def test_decision_archive_filter_scans_keys_across_a_read_boundary(self):
        prefix = b' ' * (1024**2 - 1)
        with self.assertRaises(Filtered):
            check_stream(io.BytesIO(prefix + b'SK-' + b'0' * 12))
        sample = prefix + b'ExampleKeyWithNoPrefix'
        self.assertEqual((len(sample), hashlib.sha256(sample).hexdigest()), check_stream(io.BytesIO(sample)))

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.run = self.root/'runs/j/1'
        self.run.mkdir(parents=True)
        self.job = dict(id='j', attempt=1, status='running', arm='arm-0', ticks=50, seed=201, mode='hybrid',
                        modelProvider='openai', modelStudy='continue', modelWait=True)
        self.meta = dict(id='fixture', plan=dict(scenario='test-map', modelData={'apiKey':'HIDDEN'},
                         design=dict(economy={'population':25})), job=self.job)
        (self.root/'inputs').mkdir()
        self.write(self.root/'inputs/model.json', dict(openAi=dict(model='local-fixture', headers={'Authorization':'HIDDEN'}),
                   authToken='HIDDEN', runtime=dict(timeoutMilliseconds=5000)))
        self.write(self.run/'run-progress.json',dict(version=3, tick=12, lastCompletedTick=12, startTick=10, elapsedSeconds=8,
                   pauseSeconds=3, activeSeconds=5, modelWaitSeconds=2, ticksPerSecond=.4, status='running',
                   decisions=dict(requests=2, resolved=2, appliedDecisions=1, fallbacks=1, fallbackReasons={'HttpTimeout':1})))
        self.rows = self.run/'economy-samples.jsonl'
        self.rows.write_bytes(b'{"tick":10}\n{"tick":12,"cityCapitalMinor":700,"participants":[{"actor":2,"cashMinor":0,"propertyMinor":51,"capitalMinor":82}]}\n{"tick":13}\n{"tick":')
        (self.run/'performance.jsonl').write_bytes(b'{"tick":12,"elapsedSeconds":8}\n{"tick":12,"elapsedSeconds":10}\n')

    def write(self, file, value):
        file.write_text(json.dumps(value), encoding='utf-8')

    def snapshot(self):
        return Snapshot(self.root, self.meta, 1)

    def test_fresh_counters_match_reopened_json_without_mutating_the_job(self):
        counts = {2: 17, 3: 0}
        self.job.update(status='succeeded', metrics=dict(fullEconomy=dict(personalIdleSamples=counts,
                        zeroCashSamples={2: 1}, minimumObservedCashMinor={2: -4}, secret='HIDDEN')))
        fresh = self.snapshot()
        reopened = Snapshot(self.root, json.loads(json.dumps(self.meta)), 1)
        self.assertEqual(fresh.meta, reopened.meta)
        _, _, data = self.archive(fresh)
        metrics = json.loads(data['selection.json'])['job']['metrics']['fullEconomy']
        self.assertEqual({'2': 17, '3': 0}, metrics['personalIdleSamples'])
        self.assertEqual({2: 17, 3: 0}, counts)
        counts['2'] = 3
        with self.assertRaises(ValueError):
            self.snapshot()

    def test_previous_attempt_has_its_own_selection(self):
        self.job.update(attempt=2, status='succeeded', metrics={2:'LATER','2':'conflict'}, logs=['LATER'],
                        diagnostics={'1':dict(kind='timeout'), '2':dict(kind='LATER')},
                        attemptStartTicks={'1':10,'2':12}, attemptOrigins={'1':None,'2':1})
        text, index, data = self.archive(self.snapshot())
        job = json.loads(data['selection.json'])['job']
        self.assertEqual((1, 'timeout', 10, 12), (job['attempt'], job['status'], index['startTick'], index['tick']))
        self.assertNotIn(b'LATER', data['selection.json'])
        self.assertIn('попытка 1', text)
        self.assertEqual(2, self.job['attempt'])

    def archive(self, snap):
        stream = io.BytesIO()
        snap.package(stream)
        with zipfile.ZipFile(stream) as archive:
            self.assertIsNone(archive.testzip())
            data = {n:archive.read(n) for n in archive.namelist()}
        manifest = json.loads(data['manifest.json'])
        report = data['report.md'].decode()
        self.assertIn(manifest['snapshotId'], report)
        self.assertNotIn(b'HIDDEN', b''.join(data.values()))
        return report, manifest, data

    def test_economic_export_reads_only_completed_samples_across_states(self):
        for state in ('running', 'paused', 'stopped', 'succeeded'):
            with self.subTest(state=state):
                self.job['status'] = state
                snap = Snapshot(self.root, json.loads(json.dumps(self.meta)), 1)
                snap.package = lambda *args: self.fail('unexpected full archive')
                progress, stream = [], io.BytesIO()
                self.assertEqual(economic_package(snap, stream, progress.append), len(stream.getvalue()))
                self.assertGreaterEqual(len(progress), 3)
                with zipfile.ZipFile(stream) as archive:
                    self.assertIsNone(archive.testzip())
                    data = {n:archive.read(n) for n in archive.namelist()}
                self.assertNotIn(b'HIDDEN', b''.join(data.values()))
                self.assertFalse(any(n.endswith(('.jsonl', '.log', '.gz')) for n in data))
                manifest = json.loads(data['manifest.json'])
                self.assertEqual(12, manifest['tick'])
                self.assertEqual(2, manifest['tables']['economy'])
                self.assertEqual(['10', '12'], [r.split(',')[0] for r in data['economy.csv'].decode().splitlines()[1:]])
                self.assertIsNone(manifest['tables']['transport'])

    def test_running_freezes_tick_size_and_heartbeat(self):
        snap = self.snapshot()
        with self.rows.open('ab') as out:
            out.write(b'12,"cityCapitalMinor":999}\n')
        self.write(self.run/'run-progress.json', dict(tick=40))
        text, index, data = self.archive(snap)
        self.assertIn('Промежуточный снимок', text)
        self.assertIn('t12 из 50', text)
        self.assertIn('| 2 | 0,00 | 0,51 | 0,82 |', text)
        self.assertIn('1/2 (50.0%)', text)
        self.assertIn('HttpTimeout', text)
        self.assertIn('local-fixture', text)
        self.assertIn('Старт t10', text)
        self.assertEqual(12, json.loads(data['runs/j/1/run-progress.json'])['tick'])
        name = 'runs/j/1/economy-samples.jsonl'
        self.assertIn(name, index['excluded'])
        self.assertEqual(2, index['files'][name]['rows'])
        self.assertEqual(12, index['files'][name]['last'])
        self.assertNotIn(b'999', data[name])
        self.assertEqual(1, len(data['runs/j/1/performance.jsonl'].splitlines()))

    def test_partial_states_and_old_result(self):
        self.write(self.run/'summary.json', dict(tick=50, failure='Authorization: Bearer HIDDEN'))
        self.write(self.run/'manifest.json', dict(model=dict(configuration=dict(openAi=dict(model='actual'))),
                   requestJson=json.dumps({'api_key':'HIDDEN'})))
        (self.run/'stderr.log').write_bytes(b'warning\nX-API-Key: HIDDEN\n')
        (self.run/'decisions.jsonl.gz').write_bytes(gzip.compress(b'{"token":"HIDDEN"}\n'))
        (self.run/'performance.jsonl').unlink()
        for status in ('paused','cancelled','failed','succeeded'):
            with self.subTest(status=status):
                self.job.update(status=status)
                self.write(self.run/'run-progress.json', dict(version=2, status=status, tick=50))
                before = {f:f.read_bytes() for f in self.run.iterdir()}
                text, index, data = self.archive(self.snapshot())
                self.assertEqual(status, index['status'])
                self.assertIn('runs/j/1/performance.jsonl', index['excluded'])
                self.assertIn('30 / 60 с — нет данных', text)
                self.assertEqual(status=='succeeded', '· Итог ·' in text)
                if status != 'paused':
                    self.assertIn('actual', text)
                    self.assertIn('runs/j/1/decisions.jsonl.gz', index['excluded'])
                    self.assertEqual(b'warning\n', data['runs/j/1/stderr.log'])
                self.assertEqual(before, {f:f.read_bytes() for f in self.run.iterdir()})

    def test_missing_data_does_not_invent_zero(self):
        self.rows.write_bytes(b'')
        (self.run/'run-progress.json').unlink()
        text, index, _ = self.archive(self.snapshot())
        self.assertIsNone(index['tick'])
        self.assertIn('в монетах — нет данных', text)
        self.assertIn('Средняя нет данных', text)

    def test_paused_algorithmic_snapshot(self):
        self.job.update(mode='algorithmic', ticks=10000)
        def sample(tick, seconds, status, ms):
            return dict(version=3, status=status, tick=tick, elapsedSeconds=seconds,
                        phases=dict(observations=dict(calls=tick, milliseconds=ms)),
                        scale=dict(tick=5180))

        rows = [sample(5110, 310, 'running', 100),
                dict(sample(5180, 349, 'running', 33000), ticksPerSecond30=1.872376, ticksPerSecond60=2.940779)]
        rows += [sample(5187, t, 'paused', 35000) for t in range(353, 464, 5)]
        self.rows.write_bytes(b'{"tick":5160,"cityCapitalMinor":-123}\n')
        (self.run/'performance.jsonl').write_text(''.join(json.dumps(r)+'\n' for r in rows), encoding='utf-8')
        self.write(self.run/'run-progress.json', rows[-1])
        text, index, data = self.archive(self.snapshot())
        self.assertIn('Перед паузой, последнее измерение t5180', text)
        self.assertIn('t5180–t5187', text)
        self.assertIn('| observations | 7 | 2000 |', text)
        self.assertEqual(1, text.count('| paused |'))
        self.assertIn('−1,23', text)
        self.assertIn('экономика до t5160', text)
        self.assertIn('измерен на t5180', text)
        self.assertIn('/runs/j/1/manifest.json', text)
        self.assertNotIn('Отправлено', text)
        self.assertEqual('paused', index['status'])
        self.assertIn(b'-123', data['runs/j/1/economy-samples.jsonl'])
        saved = dict(tick=5187, ticksPerSecond30=1.7, ticksPerSecond60=2.9)
        self.write(self.run/'run-progress.json', dict(rows[-1], beforePause=saved))
        text, _, data = self.archive(self.snapshot())
        self.assertIn('последнее измерение t5187', text)
        self.assertEqual(saved, json.loads(data['runs/j/1/run-progress.json'])['beforePause'])

    def test_timeout_dominates_stale_heartbeat_and_distinguishes_save_errors(self):
        import base64
        import hashlib
        self.job.update(status='timeout')
        self.write(self.run/'run-progress.json',dict(tick=12, status='running', heartbeatAt='2026-01-01T10:00:00Z'))
        save = self.run.parent/'1-world.save.json'
        backup = self.run.parent/'1-world.save.json.bak'
        raw = base64.b64encode(gzip.compress(b'{"password":"HIDDEN"}'))
        self.write(save, dict(formatVersion=2, payloadJson=raw.decode(), sha256=hashlib.sha256(raw).hexdigest()))
        self.write(backup, dict(formatVersion=2, payloadJson=raw.decode(), sha256='wrong'))
        text, index, data = self.archive(self.snapshot())
        self.assertIn('Истёк лимит родителя', text)
        self.assertNotIn('Состояние исполнения Runner — running', text)
        self.assertIn('секретов', index['excluded']['runs/j/1-world.save.json'])
        self.assertIn('контрольная сумма', index['excluded']['runs/j/1-world.save.json.bak'])
        self.assertNotIn('runs/j/1-world.save.json',data)

"""Доступ к сохранённым попыткам через тот же HTTP-сервер, что у браузера."""
import gzip
import hashlib
import io
import json
from pathlib import Path
import re
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.request import Request, urlopen
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from research_lab import Lab, write
from research_lab_server import make_server


class SavedResultsTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        # Windows может вернуть короткий путь 8.3. Lab хранит развёрнутый путь.
        self.root = Path(temp.name).resolve()
        jobs = [dict(id=name, status='succeeded', attempt=n, ticks=100, mode='algorithmic')
                for name, n in [('first', 2), ('second', 1)]]
        series = dict(id='study', plan={}, jobs=jobs)
        write(self.root/'queue.json', [series])
        write(self.root/'study/series.json', series)
        for job, number, tick in [('first', 1, 25), ('first', 2, 100), ('second', 1, 100)]:
            run = self.root/'study/runs'/job/str(number)
            write(run/'run-progress.json', dict(tick=tick, startTick=0))
            write(run/'summary.json', dict(tick=tick, status='cancelled' if tick == 25 else 'succeeded'))
            write(run/'manifest.json', dict(version=1))
            write(run/'resolved-settings.json', dict(version=1))
            for name in ('performance','commands','events','economy-samples'):
                (run/(name+'.jsonl')).write_bytes((json.dumps(dict(tick=tick, elapsedSeconds=1, job=job))+'\n').encode())
            (run/'agents.csv').write_bytes(b'tick,actor_id\n')
            (run/'metrics.csv').write_bytes(b'tick\n')
        self.run = run
        self.lab = Lab(self.root)
        self.server = make_server(self.lab, 0)
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)
        threading.Thread(target=self.server.serve_forever, args=(.03,), daemon=True).start()
        self.url = f'http://127.0.0.1:{self.server.server_port}'
        with urlopen(self.url+'/', timeout=5) as response:
            self.token = re.search("const token='([^']+)'", response.read().decode())[1]

    def get(self, route='/api/analysis', job='second', attempt=1, expected=200):
        path = self.url+route+f'?id=study&job={job}&attempt={attempt}'
        try:
            response = urlopen(Request(path, headers={'X-Lab-Token':self.token}), timeout=5)
        except HTTPError as error:
            response = error
        with response:
            data = response.read()
            self.assertEqual(expected, response.status, data[:250])
            if response.headers.get_content_type() == 'application/zip':
                self.header = json.loads(response.headers.get('X-Delsk-Export','{}'))
                with zipfile.ZipFile(io.BytesIO(data)) as archive:
                    self.assertIsNone(archive.testzip())
                    return {name:archive.read(name) for name in archive.namelist()}
            return json.loads(data) if response.headers.get_content_type() == 'application/json' else data

    def sources(self):
        return {p:(p.stat().st_mtime_ns, p.read_bytes()) for p in self.root.rglob('*')
                if p.is_file() and 'diagnostics' not in p.parts}

    def check_error(self, result, stage):
        details = result['details']
        diagnostic = Path(details['diagnosticFile'])
        self.assertEqual(self.root/'diagnostics', diagnostic.parent)
        record = json.loads(diagnostic.read_bytes())
        self.assertEqual('study', record['series'])
        self.assertEqual(stage, record['issues'][0]['stage'])
        self.assertNotIn('HIDDEN', str(record)+str(result))
        return record

    def test_node_page_preserves_boundaries_and_limits(self):
        from research_decision_archive import NodePage
        rows = [dict(kind=0,json='"42,] Привет"'),None,dict(kind=1,children=[0],shape=0)]
        raw = json.dumps(rows,ensure_ascii=False,indent=2).encode()
        page = NodePage(raw,3)
        self.assertEqual(rows,[page[i] for i in range(3)])
        with self.assertRaises(ValueError):
            page[3]
        with self.assertRaises(ValueError):
            NodePage(raw,2)
        with self.assertRaises(ValueError):
            NodePage(raw+b'[]',3)

    def test_indexed_turn_export_actor_and_closed_archive(self):
        from research_decision_archive import NAME
        from research_decisions import history
        path = self.run/NAME
        def row(actor,root):
            data = dict(tick=42,actor=dict(value=actor),observation=None,feedback=[],commandIds=[],
                        decision=dict(goal='G',actions=[],modelTrace=None))
            return dict(metadata=json.dumps(data,separators=(',',':')),roots=[root])
        with zipfile.ZipFile(path,'w') as archive:
            archive.writestr('index.json',json.dumps(dict(version=1,nodePage=2048,turnPage=128,rows=[[42,1],[42,2]],
                                                           fields=['balance'],shapes=[],nodes=2,newline='\n')))
            archive.writestr('nodes/0',json.dumps([dict(kind=0,json='7'),dict(kind=0,json='9')]))
            archive.writestr('turns/0',json.dumps([row(1,0),row(2,1)]))
        storage = dict(version=2,format='indexed-dag',compressedBytes=path.stat().st_size,
                       archiveSha256=hashlib.sha256(path.read_bytes()).hexdigest(),turns=2)
        write(self.run/'decisions-storage.json',storage)
        write(self.run/'export-complete.json',dict(complete=True,tick=100,controllerDecisionTurns=2,controllerHistory=NAME))
        self.assertEqual(1,history(self.run,2,first=42,last=42)['rows'][0]['offset'])
        self.assertFalse(history(self.run,2,first=43)['rows'])
        self.assertTrue(history(self.run,2,cursor=1,detail=True)['indexed'])
        with self.assertRaises(ValueError):
            history(self.run,1,cursor=1,detail=True)
        url = self.url+'/api/decision-export?id=study&job=second&attempt=1&cursor=1&actor='
        with urlopen(Request(url+'2',headers={'X-Lab-Token':self.token}),timeout=5) as response:
            self.assertEqual({'balance':9},json.loads(response.read())['observation'])
        with self.assertRaises(HTTPError):
            urlopen(Request(url+'1',headers={'X-Lab-Token':self.token}),timeout=5)
        entry = 'runs/second/1/'+NAME
        self.assertEqual(path.read_bytes(),self.get('/api/analysis.zip')[entry])
        storage['archiveSha256']='a'*64
        write(self.run/'decisions-storage.json',storage)
        self.assertNotIn(entry,self.get('/api/analysis.zip'))
        with self.assertRaises(ValueError):
            history(self.run,1)

    def test_external_checkpoint_transfers_required_pages_and_detects_corruption(self):
        from research_lab import verified_tick
        path = self.run.with_name('1-world.save.json')
        directory = path.with_name(path.name+'.parts')
        directory.mkdir()
        data = gzip.compress(b'{"tick":100}')
        digest = hashlib.sha256(data).hexdigest()
        page = directory/(digest+'.gz')
        page.write_bytes(data)
        index = json.dumps([dict(sha256=digest,bytes=len(data),plain=12)])
        write(path,dict(formatVersion=4,payloadJson=index,sha256=hashlib.sha256(index.encode()).hexdigest()))
        proof = dict(recoveryFile=dict(tick=100,bytes=path.stat().st_size,pageBytes=len(data),
                                       sha256=hashlib.sha256(path.read_bytes()).hexdigest()))
        self.assertEqual(100,verified_tick(self.run,proof,[path]))
        package = self.get('/api/analysis.zip')
        self.assertEqual(data,package['runs/second/'+directory.name+'/'+page.name])
        self.assertEqual(path.read_bytes(),package['runs/second/'+path.name])
        page.write_bytes(bytes(len(data)))
        self.assertIsNone(verified_tick(self.run,proof,[path]))
        self.assertNotIn('runs/second/'+path.name,self.get('/api/analysis.zip'))

    def test_selected_job_and_attempt_only(self):
        before = self.sources()
        for job, number, tick in [('first', 2, 100), ('first', 1, 25), ('second', 1, 100)]:
            result = self.get(job=job, attempt=number)
            self.assertEqual('ready', result['details']['reportState'])
            self.assertIn('resources.json', result['details']['optionalMissing'])
            package = self.get('/api/analysis.zip', job, number)
            manifest = json.loads(package['manifest.json'])
            self.assertFalse(manifest['incomplete'])
            self.assertEqual((job, number, tick), (manifest['job'],manifest['attempt'],manifest['tick']))
            name = f'runs/{job}/{number}/events.jsonl'
            self.assertEqual((self.root/'study'/name).read_bytes(), package[name])
            self.assertEqual([name], [n for n in package if n.endswith('/events.jsonl')])
        self.check_error(self.get(attempt=2, expected=400), 'selection')
        self.check_error(self.get(job='../first', expected=400), 'selection')
        self.assertEqual(before, self.sources())

    def test_report_exception_still_returns_safe_primary_data(self):
        before = self.sources()
        with patch('research_analysis_report.report', side_effect=RuntimeError('HIDDEN prompt: authorization')):
            record = self.check_error(self.get(expected=500), 'report')
            self.assertEqual(('second','1','RuntimeError'), (record['job'],record['attempt'],record['issues'][0]['exception']))
            data = self.get('/api/analysis.zip')
            manifest = json.loads(data['manifest.json'])
            self.assertNotIn('report.md', data)
            self.assertIn('report.md', manifest['excluded'])
            self.assertNotIn(b'HIDDEN', b''.join(data.values()))
            self.assertEqual('saved', manifest['dataState'])
            for meta in (manifest, self.header):
                self.assertEqual('failed', meta['reportState'])
                self.assertTrue(meta['incomplete'])
            name = 'runs/second/1/commands.jsonl'
            self.assertEqual(hashlib.sha256(data[name]).hexdigest(), manifest['files'][name]['sha256'])
            series = self.get('/archives/study.zip')
            self.assertEqual(series['study/'+name], data[name])
            self.assertEqual(data[name], self.get('/files/study/'+name))
        self.assertEqual(before, self.sources())

    def test_corrupt_missing_and_packaging_errors(self):
        (self.run/'events.jsonl').unlink()
        (self.run/'summary.json').write_bytes(b'{"token":"HIDDEN"')
        result = self.get('/api/analysis/status')
        details = result['details']
        self.assertEqual('partial', details['dataState'])
        self.assertIn('events.jsonl', details['missing'])
        issue = self.check_error(result, 'format')['issues'][0]
        self.assertEqual('JSONDecodeError', issue['exception'])
        self.assertEqual('runs/second/1/summary.json', issue['file'])
        self.assertNotIn('runs/second/1/summary.json', self.get('/api/analysis.zip'))
        self.assertTrue(self.header['incomplete'])
        with patch('research_analysis.Snapshot.package', side_effect=OSError('HIDDEN')):
            self.check_error(self.get('/api/analysis.zip', expected=500), 'package')
        self.run.rename(self.run.with_name('offline'))
        self.check_error(self.get(expected=404), 'missing')
        self.run.mkdir()
        self.assertEqual('missing', self.get('/api/analysis.zip', expected=404)['details']['dataState'])

    def test_compressed_history_requires_matching_checksum(self):
        rows = b'{"tick":100}\n'
        compressed = gzip.compress(rows)
        name = 'runs/second/1/decisions.jsonl.gz'
        (self.run/'decisions.jsonl.gz').write_bytes(compressed)
        write(self.run/'export-complete.json', dict(complete=True, tick=100, controllerHistory='decisions.jsonl.gz'))
        storage = dict(compressedBytes=len(compressed), uncompressedBytes=len(rows), sha256=hashlib.sha256(rows).hexdigest())
        write(self.run/'decisions-storage.json', storage)
        self.assertEqual(compressed, self.get('/api/analysis.zip')[name])
        self.assertEqual(compressed, self.get('/files/study/'+name))
        write(self.run/'decisions-storage.json', storage | dict(sha256='wrong'))
        data = self.get('/api/analysis.zip')
        self.assertNotIn(name, data)
        self.assertIn('SHA-256', json.loads(data['manifest.json'])['excluded'][name])
        self.assertTrue(self.header['incomplete'])

    def test_read_failure_and_denied_diagnostics_do_not_block_other_files(self):
        open_file = Path.open
        def guarded(path, *args, **kwargs):
            if path.name == 'manifest.json' or path.parent.name == 'diagnostics':
                raise PermissionError('HIDDEN')
            return open_file(path, *args, **kwargs)
        with patch.object(Path, 'open', guarded):
            status = self.get('/api/analysis/status')['details']
            self.assertEqual('read', status['issues'][0]['stage'])
            self.assertEqual('partial', status['dataState'])
            self.assertIsNone(status['diagnosticFile'])
            data = self.get('/api/analysis.zip')
            self.assertIn('runs/second/1/commands.jsonl', data)
            self.assertNotIn('runs/second/1/manifest.json', data)
            self.assertNotIn(b'HIDDEN', b''.join(data.values()))
            self.assertTrue(self.header['incomplete'])

"""E6.7.4. Настоящий процесс анализа, локальный HTTP и отдельное хранилище."""
import errno
import io
import json
from pathlib import Path
import re
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import Request, urlopen
import zipfile

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_analysis import capture, economic_package
from research_exports import TTL, ROOT
from research_lab import Lab, write
from research_lab_server import make_server


def example(root):
    jobs = []
    for i, job in enumerate(('first','second')):
        jobs.append(dict(id=job, attempt=1, seed=40+i, arm=f'arm-{i}', ticks=100, status='succeeded',
                         mode='algorithmic', metrics={}))
        folder = root/'study/runs'/job/'1'
        write(folder/'summary.json', dict(tick=100,status='succeeded'))
        write(folder/'run-progress.json',dict(tick=100, startTick=0, configHash='c'*64))
        write(folder/'manifest.json',dict(version=1,apiKey='HIDDEN'))
        write(folder/'resolved-settings.json',dict(version=1))
        for name in ('performance','commands','events','economy-samples'):
            (folder/(name+'.jsonl')).write_text(json.dumps(dict(tick=100,elapsedSeconds=1,job=job))+'\n')
        (folder/'agents.csv').write_text('tick,actor_id\n')
        (folder/'metrics.csv').write_text('tick\n')
    series=dict(id='study',name='Study',plan=dict(id='example',seeds=[40,41],ticks=100),jobs=jobs)
    write(root/'study/series.json',series)
    write(root/'queue.json',[series])


class ExportTests(unittest.TestCase):
    def setUp(self):
        temp=tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root=Path(temp.name).resolve()
        example(self.root)
        self.lab=Lab(self.root)
        self.job,self.other=self.lab.series[0]['jobs']
        self.first=dict(id='study',job='first',attempt=1)
        self.second=dict(self.first,job='second')
        self.start()
        self.addCleanup(self.shutdown)

    def start(self):
        self.server=make_server(self.lab,0)
        threading.Thread(target=self.server.serve_forever,args=(.02,),daemon=True).start()
        self.url=f'http://127.0.0.1:{self.server.server_port}'
        with urlopen(self.url+'/',timeout=5) as r:
            self.token=re.search("const token='([^']+)'",r.read().decode())[1]
        self.jobs=self.lab.exports

    def shutdown(self):
        self.server.shutdown()
        self.server.server_close()

    def api(self, route, data=None, expected=200, token=True):
        headers={'X-Lab-Token':self.token} if token else {}
        try:
            r=urlopen(Request(self.url+'/api/'+route,json.dumps(data).encode() if data else None,headers),timeout=10)
        except HTTPError as error:
            r=error
        with r:
            raw=r.read()
            self.assertEqual(expected,r.status,raw[:200])
            return json.loads(raw) if r.headers.get_content_type()=='application/json' else raw

    def wait(self, ids, expected='ready'):
        deadline=time.monotonic()+15
        while time.monotonic()<deadline:
            jobs=self.jobs.status(ids)['jobs']
            if jobs and jobs[0]['state'] in ('ready','cancelled','failed'):
                self.assertEqual(expected,jobs[0]['state'],jobs[0])
                return jobs[0]
            time.sleep(.025)
        self.fail((self.jobs.warning,jobs))

    def test_auto_delivery_equivalent_to_direct_restart_auth_and_changes(self):
        self.api('exports',self.first,403,False)
        for status in ('paused','running','failed','cancelled','timeout'):
            self.jobs.finished('study',dict(self.job,status=status))
        self.assertFalse(self.jobs.pending or self.jobs.tasks)
        self.jobs.finished('study',self.job)
        t=self.wait(self.first)
        self.assertTrue(t['auto'])
        self.assertEqual(set(t['materials']),{'summary','md','zip'})
        self.assertEqual(len(self.jobs.tasks),1)
        route='exports/file?'+urlencode(dict(self.first,uid=t['uid']))
        self.api(route,expected=403,token=False)
        self.api(route.replace('job=first','job=second'),expected=400)
        raw=self.api(route)
        self.assertIn(b'first',self.api(route+'&material=md'))
        direct=io.BytesIO()
        economic_package(capture(self.lab,'study','first',1),direct)
        with zipfile.ZipFile(io.BytesIO(raw)) as z, zipfile.ZipFile(direct) as ref:
            self.assertIsNone(z.testzip())
            self.assertEqual(z.namelist(),ref.namelist())
            self.assertNotIn(b'HIDDEN',b''.join(z.read(n) for n in z.namelist()))
            for name in z.namelist():
                if name.endswith('.csv') or name in ('settings.json','analysis.json'):
                    self.assertEqual(z.read(name),ref.read(name))
        self.assertEqual(self.api('exports',self.first)['hits'],1)
        diagnostic=self.api('exports/diagnostic?'+urlencode(self.first))
        self.assertNotIn(self.token,json.dumps(diagnostic))
        self.assertTrue(diagnostic['transfers'][0]['ok'])
        self.api('preferences',dict(pins=[dict(key='id:city-speed',label='Скорость')],automatic=False))
        self.shutdown()
        self.start()
        self.assertEqual(self.api(route),raw)
        self.assertEqual(self.api('storage')['pins'][0]['key'],'id:city-speed')
        self.jobs.finished('study',self.other)
        self.assertFalse(self.jobs.pending)
        source=self.root/'study/runs/first/1/manifest.json'
        write(source,dict(version=2))
        self.api(route,expected=400)
        self.assertNotEqual(self.api('exports',self.first)['uid'],t['uid'])
        self.wait(self.first)
        self.job['seed']+=1
        self.assertNotEqual(self.api('exports',self.first)['key'],t['key'])

    def test_rotation_lease_ttl_and_unrelated_paths(self):
        self.jobs.finished('study',self.job)
        first=self.wait(self.first)
        with self.jobs.lease(dict(self.first,uid=first['uid'])) as path:
            self.jobs.finished('study',self.other)
            second=self.wait(self.second)
            self.assertTrue(path.is_file())
        self.assertFalse(path.exists())
        self.assertEqual(len(self.jobs.tasks),1)
        extra=self.root/ROOT/('a'*32)
        extra.mkdir()
        (extra/'archive.zip').write_bytes(b'user')
        source=self.root/'study/runs/first/1'
        for name in ('recovery.bak','original.jpg','finance.csv','recovery.parts/part.gz'):
            file=source/name
            file.parent.mkdir(exist_ok=True)
            file.write_bytes(b'keep')
        self.jobs.tasks[second['uid']]['last']-=TTL+1
        self.assertEqual(self.api('storage')['cacheBytes'],0)
        self.assertEqual(self.api('exports/clear',dict(clear=True))['cacheBytes'],0)
        self.assertEqual((extra/'archive.zip').read_bytes(),b'user')
        self.assertEqual(len([p for p in source.rglob('*') if p.is_file() and p.read_bytes()==b'keep']),4)

    def test_queued_cancel_retry_single_worker_and_partial_pause(self):
        gate, entered=threading.Event(),threading.Event()
        real=self.jobs.process
        def delayed(t):
            entered.set()
            gate.wait(5)
            if t['state']=='working':
                real(t)
        with patch.object(self.jobs,'process',delayed):
            t=self.api('exports',self.first)
            self.assertTrue(entered.wait(5))
            try:
                self.assertEqual(self.api('exports',self.first)['uid'],t['uid'])
                queued=self.api('exports',dict(self.second,kind='full'))
                self.assertEqual(queued['state'],'queued')
                self.assertEqual(self.jobs.running,t['uid'])
                self.api('exports/cancel',dict(self.first,uid=t['uid']))
                self.wait(self.first,'cancelled')
            finally:
                gate.set()
            self.wait(self.second)
        with self.jobs.lease(dict(self.second,uid=queued['uid'])) as path, zipfile.ZipFile(path) as z:
            self.assertIn('runs/second/1/commands.jsonl',z.namelist())
        self.job['status']='paused'
        self.api('exports',self.first)
        paused=self.wait(self.first)
        self.assertTrue(paused['incomplete'])
        self.job['status']='succeeded'
        self.api('exports',self.first)
        final=self.wait(self.first)
        self.assertFalse(final['incomplete'])
        self.assertNotEqual(paused['key'],final['key'])

    def test_disk_failure_bad_sources_and_link_cannot_evict_ready(self):
        self.jobs.finished('study',self.job)
        first=self.wait(self.first)
        old=self.root/ROOT/first['uid']/'archive.zip'
        with patch('research_exports.subprocess.Popen',side_effect=OSError(errno.ENOSPC,'HIDDEN')):
            self.api('exports',self.second)
            failed=self.wait(self.second,'failed')
            self.assertIn('места',failed['error'])
            self.assertNotIn('HIDDEN',str(failed))
        source=self.root/'study/runs/second/1/summary.json'
        raw=source.read_bytes()
        source.write_bytes(b'{')
        self.jobs.finished('study',self.other)
        end=time.monotonic()+5
        while len(self.jobs.status(self.second)['jobs'])<2 and time.monotonic()<end:
            time.sleep(.02)
        self.wait(self.second,'failed')
        self.assertTrue(old.exists())
        source.write_bytes(raw)
        self.api('exports',self.second)
        self.wait(self.second)
        old.unlink()
        try:
            old.symlink_to(source)
        except OSError:
            self.skipTest('Ссылки недоступны на этом томе')
        self.api('exports/file?'+urlencode(dict(self.first,uid=first['uid'])),expected=400)
        self.jobs.storage(clear=True)
        self.assertEqual(source.read_bytes(),raw)

    def test_idle_automatic_job_promoted_by_explicit_request_and_restart_cleanup(self):
        self.lab.active['other']=object()
        self.jobs.finished('study',self.job)
        end=time.monotonic()+3
        while not self.jobs.tasks and time.monotonic()<end:
            time.sleep(.02)
        self.assertEqual(self.jobs.status(self.first)['jobs'][0]['state'],'queued')
        t=self.api('exports',self.first)
        ready=self.wait(self.first)
        self.assertEqual(ready['uid'],t['uid'])
        self.lab.active.clear()
        path=self.root/ROOT/t['uid']
        # Отказ записи нового времени не мешает чтению предыдущего проверенного ZIP.
        with patch('research_exports.put',side_effect=OSError(errno.ENOSPC,'HIDDEN')):
            self.assertEqual(t['uid'],self.api('exports',self.first)['uid'])
            self.assertEqual(self.api('exports/file?'+urlencode(dict(self.first,uid=t['uid']))),
                             (path/'archive.zip').read_bytes())
        self.shutdown()
        entry=json.loads((path/'ready.json').read_bytes())
        entry['last']-=TTL+1
        write(path/'ready.json',entry)
        self.start()
        self.assertFalse(path.exists())
        self.assertFalse(self.jobs.status(self.first)['jobs'])
        self.assertTrue((self.root/'study/runs/first/1/events.jsonl').is_file())

    def test_interrupted_publication_and_bad_index_are_recoverable(self):
        self.api('exports',self.first)
        t=self.wait(self.first)
        self.shutdown()
        path=self.root/ROOT/t['uid']
        (path/'ready.json').write_bytes(b'{')
        (path/'writing.tmp').write_bytes(b'incomplete')
        self.start()
        self.assertFalse(path.exists())
        self.api('exports',self.first)
        self.assertNotEqual(t['uid'],self.wait(self.first)['uid'])

"""Адресное управление попытками, бюджет и общий лимит локальных исполнителей."""
import json
import os
from pathlib import Path
import socket
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch, Mock
sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_lab import DEFAULT, Lab
import research_resources as rr
import research_executors as ex
from research_calibration import saved


class Resources(unittest.TestCase):
    def setUp(self):
        temp=tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root=Path(temp.name)

    def test_cgroup_after_export_preserves_active_and_dirty_memory(self):
        stats=self.root/'memory.stat'
        self.assertEqual(4,rr.cgroup_available(self.root,100,96,80))
        stats.write_text('file 75\ninactive_file 30\n')
        self.assertEqual(4,rr.cgroup_available(self.root,100,96,80))
        stats.write_text('file 75\ninactive_file 30\nactive_file 45\nfile_mapped 2\n'
                         'file_dirty 10\nfile_writeback 3\nshmem 2\nunevictable 1\n')
        self.assertEqual(16,rr.cgroup_available(self.root,100,96,80))
        self.assertEqual(5,rr.cgroup_available(self.root,100,96,5))
        stats.write_text('file 75\ninactive_file 10\nfile_mapped 0\nfile_dirty 16\n'
                         'file_writeback 0\nshmem 0\nunevictable 0\n')
        self.assertEqual(4,rr.cgroup_available(self.root,100,96,80))

    @patch('research_resources.memory',return_value=dict(availableMiB=12288))
    def test_preview_balanced_and_matching_calibration(self,unused):
        hw=dict(availableCpu=8,physical=8,efficiency={0:4,1:4},limitMiB=16384,availableMiB=12288)
        policy=rr.validate(dict(mode='auto'))
        plan=dict(mode='algorithmic',ticks=1000,ordinaryNpcCount=6)
        profile=dict(singleWorkers=4,workers=2,worlds=2,plan=rr.signature(plan))
        self.assertEqual(1,rr.preview(hw,policy,None,plan,1)['workers'])
        self.assertEqual(4,rr.preview(hw,policy,profile,plan,1)['workers'])
        self.assertEqual(2,rr.preview(hw,policy,profile,plan,7)['worlds'])
        self.assertEqual(1,rr.preview(hw,policy,profile,plan|dict(ticks=2000),1)['workers'])
        self.assertEqual(2,rr.preview(hw,policy,None,plan|dict(ticks=15000),7)['worlds'])
        model_profile=profile|dict(modelLimit=2,modelEndpoints=[])
        self.assertEqual(2,rr.preview(hw,policy,model_profile,plan|dict(mode='hybrid'),7)['worlds'])
        self.assertEqual(1,rr.preview(hw,policy,profile,plan|dict(mode='hybrid'),7)['worlds'])
        self.assertIsNone(rr.admission(hw|dict(systemCpu=99),policy,[{}],plan)[0])

    @patch('research_resources.cpu_times',side_effect=[(20,100),(30,140)])
    def test_monitor_and_history(self,unused):
        monitor=rr.Monitor(dict(gpus=[]))
        self.assertIsNone(monitor.sample()['systemCpu'])
        monitor.last-=3
        self.assertEqual(dict(systemCpu=75,gpus=[]),monitor.sample())
        path=self.root/'samples.jsonl'
        path.write_text(''.join(json.dumps(dict(elapsedSeconds=i,status=phase,ticksPerSecond=4))+'\n'
                                for i,phase in enumerate(['running','paused','paused','checkpointing']))+'{')
        self.assertEqual([[0,4,'running'],[1,4,'paused'],[3,4,'checkpointing']],rr.speed_history(path))

    def test_limit_topology_memory_and_stale_profile(self):
        hw=rr.hardware()|dict(availableCpu=1,physical=None,limitMiB=8192)
        p=rr.validate(dict(mode='manual',workers=8,cpu=8,worlds=4))
        self.assertEqual(1,rr.limits(hw,p)['workers'])
        hw['availableCpu']=8
        self.assertLessEqual(rr.limits(hw,rr.validate(dict(mode='max')))['cpu'],2)
        self.assertEqual(4,rr.limits(hw,p)['workers'])
        self.assertEqual(2,rr.limits(hw,p)['worlds'])
        self.assertEqual(4,rr.limits(hw,p|dict(workers=2))['worlds'])
        with patch.object(rr,'memory',return_value=dict(availableMiB=850)):
            self.assertIsNone(rr.admission(hw,p,[],{})[0])
        self.assertIsNone(rr.admission(hw,p|dict(memoryMiB=256),[],{})[0])
        with patch.object(rr.shutil,'which',return_value=None):
            self.assertEqual([],rr.nvidia())
            with self.assertRaisesRegex(ValueError,'ollama'):
                ex.launch({},[],1)
        (self.root/'calibration.local.json').write_text('{"identity":{}}')
        with patch('research_calibration.identity',return_value={'machine':'new'}):
            self.assertIsNone(saved(self.root,hw))

    @patch('research_lab.measure',return_value=dict(capitalMinor=10))
    @patch('research_resources.memory',return_value=dict(availableMiB=6100,totalMiB=8200,limitMiB=None))
    def test_concurrent_publication_failure_restart_and_address(self,*unused):
        entered=threading.Barrier(3)
        release=threading.Event()
        self.addCleanup(release.set)
        def run(name,timeout,logs,cmd):
            if name.startswith('validate'):return 0,{}
            folder=Path(cmd[cmd.index('--output')+1])
            folder.mkdir(parents=True)
            entered.wait(4)
            release.wait(5)
            return (1 if 's43' in name else 0),{}
        lab=Lab(self.root,run)
        lab.hardware.update(availableCpu=2)
        lab.configure(dict(mode='manual',worlds=2,cpu=2))
        key=lab.enqueue(DEFAULT|dict(factors=[],seeds=[42,43,44],recordWorld=False))
        lab.start()
        entered.wait(5)
        first,second,third=lab.series[0]['jobs']
        self.assertEqual(0,third['attempt'])
        lab.configure(dict(mode='background'))
        lab.views.control(key,'paused',first['id'],1)
        with self.assertRaises(ValueError):lab.views.control(key,'cancelled',first['id'],2)
        lab.views.control(key,'cancelled',first['id'],1)
        self.assertFalse(lab.paused)
        self.assertFalse((self.root/key/'runs'/second['id']/'1/control.json').exists())
        self.assertNotIn(next(iter(lab.active)),json.dumps(lab.snapshot()))
        lab.pause()
        t=lab.thread
        release.set()
        t.join(6)
        self.assertFalse(t.is_alive())
        self.assertNotIn('publicationError',lab.series[0])
        recovered=Lab(self.root,run)
        self.assertEqual(['succeeded','failed','queued'],[j['status'] for j in recovered.series[0]['jobs']])
        self.assertEqual(2,len(list(self.root.rglob('resources.json'))))
        self.assertEqual([],list(self.root.rglob('*.tmp')))

    def pool(self,digests,**kwargs):
        endpoints=[dict(id=str(i),url=f'http://127.0.0.1:{17890+i}/') for i in range(len(digests))]
        p=ex.Pool()
        self.addCleanup(p.close)
        def fake(url,path):
            return dict(models=[dict(name='test',digest=digests[int(ex.address(url)[1])-17890],context_length=4096)])
        with patch.object(ex,'request',side_effect=fake):
            p.start(rr.validate(dict(endpoints=endpoints,**kwargs)),[])
        for name in ['a','b','c']:
            p.register(dict(token=name,attempt=1,job=name),self.root)
        return p

    def request(self,name):
        return dict(token=name,actor=2,id=name,provider='ollama',endpoint='http://localhost:17890/',
                    context=4096,model='test',requestedTick=2)

    def test_digest_context_order_and_late_reply(self):
        for digests in [('one','two'),('one',None),('one','one')]:
            p=self.pool(digests,pins={'b':'1'})
            msg=self.request('b')
            self.assertIsNone(p.acquire(msg|dict(context=512),lambda:False))
            a=p.acquire(self.request('a'),lambda:False)
            b=p.acquire(msg,lambda:False)
            if digests[0]==digests[1]:
                self.assertEqual('1',b['executor'])
                self.assertTrue(p.release(b))
            else:
                self.assertIsNone(b)
            p.cancel('a')
            self.assertFalse(p.release(a))
            self.assertTrue(a['late'])
            self.assertEqual([],p.snapshot()['active'])

    def test_overload_disconnect_and_slot_recovery(self):
        p=self.pool(['one'],queue=1)
        connection=socket.create_connection(p.service.server_address,timeout=2)
        self.addCleanup(connection.close)
        connection.sendall((json.dumps(self.request('a'))+'\n').encode())
        self.assertIn(b'17890',connection.recv(4096))
        waited=[]
        t=threading.Thread(target=lambda:waited.append(p.acquire(self.request('b'),lambda:False)))
        t.start()
        for _ in range(100):
            if p.pending:break
            time.sleep(.005)
        self.assertIsNone(p.acquire(self.request('c'),lambda:False))
        p.cancel('b')
        t.join(2)
        self.assertEqual([None],waited)
        connection.close()
        for _ in range(100):
            if not p.active:break
            time.sleep(.005)
        self.assertEqual([],p.snapshot()['active'])
        self.assertEqual(1,p.finish('c')['rejected'])
        self.assertEqual(1,p.finish('a')['errors'])

    def test_managed_uuid_is_local_to_child(self):
        with socket.socket() as test:
            test.bind(('127.0.0.1',0))
            url='http://127.0.0.1:'+str(test.getsockname()[1])+'/'
        uid='GPU-12345678'
        item=dict(url=url,gpu=uid,managed=True,id='test')
        before=os.environ.get('CUDA_VISIBLE_DEVICES')
        child=Mock()
        child.poll.return_value=None
        with patch.object(ex.shutil,'which',return_value='ollama'),patch.object(ex.subprocess,'check_output',
          return_value='OLLAMA_HOST OLLAMA_NUM_PARALLEL'),patch.object(ex.subprocess,'Popen',return_value=child) as start,patch.object(ex,'request',return_value=dict(version='test')):
            for devices in [[dict(uuid=uid),dict(uuid='other')],[dict(uuid='other'),dict(uuid=uid)]]:
                proc,_=ex.launch(item,devices,1)
                self.assertEqual(uid,start.call_args.kwargs['env']['CUDA_VISIBLE_DEVICES'])
                self.assertEqual(before,os.environ.get('CUDA_VISIBLE_DEVICES'))
                ex.stop(proc)
            self.assertEqual(2,child.terminate.call_count)
        with self.assertRaises(ValueError):
            rr.validate(dict(endpoints=[item,item|dict(id='second',url='http://127.0.0.1:18001/')]))

    def test_deadline_while_another_world_owns_the_slot(self):
        p=self.pool(['one'])
        a=p.acquire(self.request('a'),lambda:False)
        with socket.create_connection(p.service.server_address,timeout=1) as client:
            client.sendall((json.dumps(self.request('b'))+'\n').encode())
            client.settimeout(.18)
            with self.assertRaises(socket.timeout):
                client.recv(256)
        with p.cv:
            self.assertTrue(p.cv.wait_for(lambda:not p.pending,timeout=2))
        self.assertEqual(1,p.finish('b')['rejected'])
        p.release(a)
        c=p.acquire(self.request('c'),lambda:False)
        self.assertTrue(p.release(c))

    def test_disconnect_after_grant_does_not_authorize_late_reply(self):
        p=self.pool(['one'])
        with socket.create_connection(p.service.server_address,timeout=2) as client:
            client.sendall((json.dumps(self.request('a'))+'\n').encode())
            self.assertIn(b'17890',client.recv(2048))
            p.cancel('a')
            client.sendall(b'Completed\n')
            self.assertEqual(b'\x00',client.recv(1))
        self.assertFalse(p.snapshot()['active'])
        result=json.loads((self.root/'executor-requests.jsonl').read_text(encoding='utf-8'))
        self.assertTrue(result['late'])
        self.assertNotIn('token',result)

    def test_openai_original_endpoint_only_without_proof(self):
        p=ex.Pool()
        self.addCleanup(p.close)
        endpoints=[dict(id=str(n),provider='openai',url=f'http://127.0.0.1:{17890+n}/v1/')
                   for n in range(2)]
        with patch.object(ex,'request',return_value={'data':[{'id':'test'}]}):
            p.start(rr.validate(dict(endpoints=endpoints,pins={'b':'1'})),[])
        for job in ['a','b']:
            p.register(dict(token=job,job=job,attempt=1),self.root)
        request=self.request('a')|dict(provider='openai',context=None)
        a=p.acquire(request,lambda:False)
        self.assertEqual('0',a['executor'])
        self.assertTrue(p.release(a))
        self.assertIsNone(p.acquire(request|dict(token='b'),lambda:False))

    def test_calibration_cancel_does_not_publish_a_series(self):
        import research_calibration as calibration
        lab=Lab(self.root)
        block=threading.Event()
        def trial(hw,late,cancel,notify):
            block.set()
            self.assertTrue(cancel.wait(3))
            return {}
        with patch.object(calibration,'measure',side_effect=trial):
            calibration.start(lab)
            self.assertTrue(block.wait(2))
            with self.assertRaises(ValueError):lab.start()
            calibration.start(lab,cancel=True)
            lab.probe_thread.join(3)
        self.assertFalse(lab.tuning['running'])
        self.assertFalse((self.root/'calibration.local.json').exists())
        self.assertEqual([],lab.series)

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

    def test_limit_topology_memory_and_stale_profile(self):
        hw=rr.hardware()|dict(availableCpu=1,physical=None,limitMiB=8192)
        p=rr.validate(dict(mode='manual',workers=8,cpu=8,worlds=4))
        self.assertEqual(1,rr.limits(hw,p)['workers'])
        hw['availableCpu']=8
        self.assertLessEqual(rr.limits(hw,rr.validate(dict(mode='max')))['cpu'],2)
        self.assertEqual(4,rr.limits(hw,p)['worlds'])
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

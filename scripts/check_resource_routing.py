"""Два настоящих Runner и локальные HTTP-фикстуры. Нейросеть не требуется."""
import argparse
from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer
import json
from pathlib import Path
import threading
import time
from research_lab import Lab, DEFAULT, read, write
from research_executors import request


class Handler(BaseHTTPRequestHandler):
    def log_message(self,*args):
        pass

    def send(self,value):
        body=json.dumps(value).encode()
        self.send_response(200)
        self.send_header('Content-Length',str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        self.send(dict(models=[dict(name='fixture',digest=self.server.digest,context_length=4096)]))

    def do_POST(self):
        server=self.server
        body=json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        assert self.path=='/api/chat' and body['model']=='fixture' and 'gpu_id' not in body
        assert body['options']==dict(num_ctx=4096,num_predict=512,temperature=0,seed=42)
        fields=body['format']['properties']
        with lock:
            server.busy+=1
            server.peak=max(server.peak,server.busy)
            server.calls+=1
            first=server.calls==1
            if first:
                started.append(server.key)
        try:
            if first and server.synchronize:
                barrier.wait(5)
            if server.failure and first:
                self.send_error(503)
                return
            time.sleep(server.delay)
            if first:
                finished.append(server.key)
            response={k:fields[k]['enum'][0] for k in ('decisionId','actorId','observationVersion','sessionEpoch')}
            response.update(optionId=next((v for v in fields['optionId']['enum'] if v!='hold'),'hold'),
                            reasonSummary='fixture')
            self.send(dict(done=True,message=dict(role='assistant',content=json.dumps(response)),
                           prompt_eval_count=100,eval_count=30))
        except (BrokenPipeError,ConnectionResetError):
            pass
        finally:
            with lock:
                server.busy-=1


def exercise(root,servers,name,dual=False,failure=False):
    global barrier
    barrier=threading.Barrier(2)
    started.clear()
    finished.clear()
    items=[]
    for s in servers:
        s.calls=s.busy=s.peak=0
        s.failure=failure
        s.synchronize=dual
        s.delay=.36 if s.key=='a' else .04
        items.append(dict(id=s.key,url=f'http://127.0.0.1:{s.server_port}/',model='fixture'))
    lab=Lab(root/name)
    if lab.hardware['availableCpu']<2:
        raise ValueError('Для двух Runner нужно два доступных CPU')
    lab.configure(dict(mode='manual',worlds=2,cpu=2,workers=1,endpoints=items if dual else items[:1],
                       pins={'arm-0-s42-r0':'a','arm-0-s43-r0':'b'} if dual else {}))
    config=dict(policy=dict(minimumIntervalTicks=30,applyDelayTicks=2,decisionTtlTicks=2,
                            budgetPeriodTicks=120,maximumRequestsPerPeriod=2),
                runtime=dict(queueCapacity=3,timeoutMilliseconds=8000),
                bindings={'2':dict(endpoint=items[0]['url'],model='fixture'),'3':None,'4':None})
    key=lab.enqueue(DEFAULT|dict(mode='hybrid',scenario='scenarios/city-corridor-v1.json',
             factors=[],ticks=60,seeds=[42,43],modelData=config,recordWorld=True))
    lab.start()
    worker=lab.thread
    if worker:
        worker.join(70)
        if worker.is_alive():
            lab.request_stop()
            raise TimeoutError('Проверка маршрутизации')
    counts=[]
    hashes=[]
    for j in lab.series[0]['jobs']:
        assert j['status']=='succeeded',j.get('error')
        folder=lab.workspace/key/'runs'/j['id']/'1'
        rows=[json.loads(line) for line in (folder/'executor-requests.jsonl').read_text().splitlines()]
        summary=read(folder/'resources.json')['executors']
        assert len(rows)==summary['requests']>0
        assert all(r['job']==j['id'] and r['actor']==2 and r['attempt']==1 and r['tick']>=0 for r in rows)
        assert all(r['executor']==('b' if dual and j['seed']==43 else 'a') for r in rows)
        assert read(folder/'manifest.json')['timingPolicy']=='ResearchWaitAtDecision-v1'
        counts.append([len(rows),summary['errors']])
        hashes.append(read(folder/'summary.json')['stateHash'])
    assert bool(sum(row[1] for row in counts))==failure,counts
    assert [s.peak for s in servers]==[1,int(dual)]
    if dual:
        assert finished[0]=='b',finished
    for item in items:
        assert request(item['url'],'/api/tags')['models']
    return dict(counts=counts,hashes=hashes,firstCompletion=list(finished),peak=[s.peak for s in servers])


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output',type=Path,required=True)
    root=parser.parse_args().output
    root.mkdir(exist_ok=False,parents=True)
    started,finished=[],[]
    lock=threading.Lock()
    servers=[]
    try:
        for key in ('a','b'):
            s=ThreadingHTTPServer(('127.0.0.1',0),Handler)
            s.key=key
            s.digest='a'*64
            servers.append(s)
            threading.Thread(target=s.serve_forever,daemon=True).start()
        single=exercise(root,servers,'single')
        dual=exercise(root,servers,'dual',dual=True)
        assert single['hashes']==dual['hashes']
        failed=exercise(root,servers,'failure',failure=True)
        write(root/'gate.json',dict(fixture=True,single=single,dual=dual,failure=failed))
        print('Два Runner, общий слот, два исполнителя и HTTP 503 проверены')
    finally:
        for server in servers:
            server.shutdown()
            server.server_close()

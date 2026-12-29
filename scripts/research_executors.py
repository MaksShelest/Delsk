"""Диспетчер слотов внутри владельца очереди. Тексты запросов остаются в Runner."""
import collections
import copy
import http.client
import json
import os
import re
import select
import shutil
import socket
import socketserver
import subprocess
import threading
import time
from pathlib import Path
from urllib.parse import urlsplit


def address(url):
    u=urlsplit(url)
    if not u.port and u.port is not None:
        raise ValueError('Некорректный порт')
    if (u.scheme not in ('http','https') or u.hostname not in ('127.0.0.1','localhost','::1') or
        u.username is not None or u.query or u.fragment or u.path not in ('','/','/v1/')):
        raise ValueError('Исполнитель должен использовать локальный HTTP endpoint')
    return (u.scheme,u.port or (443 if u.scheme=='https' else 80))


def validate(policy):
    items=policy['endpoints']
    if (not isinstance(items,list) or len(items)>16 or not isinstance(policy['pins'],dict)
            or type(policy['sticky']) is not bool):
        raise ValueError('Неверные настройки исполнителей')
    names=set()
    ports=set()
    managed=set()
    for e in items:
        if not isinstance(e,dict) or set(e)-{'id','url','gpu','managed','slots','model','context','preload','provider','testedMiB'}:
            raise ValueError('Неизвестный параметр исполнителя')
        for field in ('id','url','model','gpu','provider'):
            if not isinstance(e.get(field,''),str):
                raise ValueError('Неверный формат исполнителя')
        if not re.fullmatch('[a-zA-Z0-9_-]{1,48}',e.get('id','')) or e['id'] in names:
            raise ValueError('Нужен уникальный ID исполнителя')
        names.add(e['id'])
        key=address(e.get('url',''))
        if e.get('provider','ollama')=='ollama' and urlsplit(e['url']).path not in ('','/'):
            raise ValueError('Для Ollama укажите корень сервера')
        if key in ports:
            raise ValueError('Повтор порта исполнителя')
        ports.add(key)
        if e.get('provider','ollama') not in ('ollama','openai') or any(type(e.get(k,False)) is not bool for k in ('managed','preload')):
            raise ValueError('Неверный тип исполнителя')
        slots=e.get('slots',1)
        if type(slots) is not int or not 1<=slots<=8 or (slots>1 and
                (type(e.get('testedMiB')) is not int or e['testedMiB']<1)):
            raise ValueError('Для нескольких слотов укажите измеренный пик testedMiB')
        if e.get('managed'):
            if e.get('gpu') in managed:
                raise ValueError('Один собственный процесс на UUID')
            managed.add(e.get('gpu'))
            if (not re.fullmatch(r'GPU-[0-9a-fA-F-]{8,64}',e.get('gpu','')) or
                not e['url'].startswith('http://127.0.0.1:') or urlsplit(e['url']).path not in ('','/') or
                e.get('provider','ollama')!='ollama' or key[1]<1024):
                raise ValueError('Нужны UUID NVIDIA и свободный адрес http://127.0.0.1:порт/')
        if e.get('preload') and (not e.get('managed') or not e.get('model') or
            type(e.get('context')) is not int or not 256<=e['context']<=4096):
            raise ValueError('Предзагрузка требует собственного сервера, модели и контекста')
    if any(not isinstance(v,str) or v not in names for v in policy['pins'].values()):
        raise ValueError('Назначение ссылается на отсутствующего исполнителя')


def request(url,path,body=None,timeout=2):
    address(url)
    u=urlsplit(url)
    cls=http.client.HTTPConnection if u.scheme=='http' else http.client.HTTPSConnection
    conn=cls(u.hostname,u.port,timeout=timeout)
    try:
        conn.request('GET' if body is None else 'POST',path,
                     json.dumps(body) if body else None,{'Content-Type':'application/json'})
        response=conn.getresponse()
        if response.status!=200:
            raise ValueError(f'HTTP {response.status}')
        return json.loads(response.read(2*1024*1024))
    finally:
        conn.close()


def descendants(pid):
    if os.name=='nt':
        text=subprocess.check_output(['powershell.exe','-NoProfile','-NonInteractive','-Command',
            'Get-CimInstance Win32_Process | ForEach-Object { "$($_.ProcessId) $($_.ParentProcessId)" }'],
            text=True,timeout=5)
        pairs=[tuple(map(int,x.split())) for x in text.splitlines()]
    else:
        pairs=[]
        for path in Path('/proc').glob('[0-9]*/stat'):
            try:
                pairs.append((int(path.parent.name),int(path.read_text().rsplit(')',1)[1].split()[1])))
            except (OSError,ValueError,IndexError):
                continue
    ids={pid}
    for _ in range(8):
        ids.update(child for child,parent in pairs if parent in ids)
    return ids


def confirm(process,uid):
    if process.poll() is not None:
        return None
    ids=descendants(process.pid)
    rows=subprocess.check_output(['nvidia-smi','--query-compute-apps=pid,gpu_uuid,used_memory',
        '--format=csv,noheader,nounits'],text=True,timeout=4)
    for row in rows.splitlines():
        pid,gpu,mib=map(str.strip,row.split(','))
        if pid.isdigit() and int(pid) in ids and gpu==uid and process.poll() is None:
            return dict(pid=int(pid),uuid=gpu,vramMiB=int(mib) if mib.isdigit() else None)
    return None


def launch(item,devices,threads):
    exe=shutil.which('ollama')
    if not exe:
        raise ValueError('ollama не найден в PATH')
    gpu=next((x for x in devices if x['uuid']==item['gpu']),None)
    if gpu is None:
        raise ValueError('Нет NVIDIA с указанным UUID')
    if item.get('slots',1)>1 and (gpu.get('freeMiB') or 0)<item['testedMiB']:
        raise ValueError('Нет подтверждённого запаса VRAM')
    url=urlsplit(item['url'])
    with socket.socket() as test:
        test.bind((url.hostname,url.port))
    env=os.environ|dict(OLLAMA_HOST=url.netloc,CUDA_VISIBLE_DEVICES=item['gpu'],
        OLLAMA_NUM_PARALLEL=str(item.get('slots',1)),OLLAMA_MAX_LOADED_MODELS='1',
        OMP_NUM_THREADS=str(threads))
    help_text=subprocess.check_output([exe,'serve','--help'],env=env,stderr=subprocess.STDOUT,timeout=5,text=True)
    if 'OLLAMA_HOST' not in help_text or 'OLLAMA_NUM_PARALLEL' not in help_text:
        raise ValueError('Версия ollama serve не сообщает поддержку OLLAMA_HOST / OLLAMA_NUM_PARALLEL')
    process=subprocess.Popen([exe,'serve'],env=env,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    try:
        for _ in range(50):
            if process.poll() is not None:
                raise ValueError('ollama serve завершился при запуске')
            try:
                version=request(item['url'],'/api/version',timeout=.25)['version']
                return process,version
            except (OSError,http.client.HTTPException):
                time.sleep(.1)
        raise ValueError('Ollama не подтвердил готовность')
    except Exception:
        stop(process)
        raise


def stop(process):
    if process.poll() is None:
        process.terminate()
        try:
            process.wait(5)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(3)


class Handler(socketserver.StreamRequestHandler):
    def handle(self):
        pool=self.server.pool
        self.request.settimeout(4)
        ticket=None
        try:
            req=json.loads(self.rfile.readline(8192))
            ticket=pool.acquire(req,lambda: bool(select.select([self.request],[],[],0)[0]))
            if not ticket:
                self.wfile.write(b'{}\n')
                return
            self.wfile.write((json.dumps(dict(url=ticket['url'],queue=ticket['waitMs'],
                                              threads=ticket.get('threads'),hold=ticket.get('hold',False)))+'\n').encode())
            self.request.settimeout(125)
            result=self.rfile.readline(512).decode().strip()
            ticket['outcome']=result or 'Disconnected'
            valid=pool.release(ticket)
            ticket=None
            self.wfile.write(bytes([int(valid)]))
        except (ValueError,KeyError,OSError,TypeError):
            pass
        finally:
            if ticket:
                pool.release(ticket)


class Pool:
    def __init__(self):
        self.cv=threading.Condition()
        self.pending=[]
        self.active={}
        self.sessions={}
        self.servers={}
        self.items={}
        self.policy=None
        self.service=None
        self.monitor=None
        self.stop_monitor=threading.Event()
        self.start_lock=threading.Lock()
        self.last=None
        self.assignments={}
        self.results={}
        self.rejections=collections.Counter()

    def start(self,policy,devices):
        with self.start_lock:
            if self.service:
                return
            validate(policy)
            self.policy=policy
            self.items={}
            self.rejections.clear()
            from research_resources import nvidia
            if any(e.get('managed') for e in policy['endpoints']):
                devices=[d for d in nvidia() if any(d['uuid']==g['uuid'] for g in devices)]
            for raw in policy['endpoints']:
                item=dict(slots=1,**{k:v for k,v in raw.items() if k!='slots'})
                item.update(slots=raw.get('slots',1),confirmed=None,models={},loaded={},error=None,completed=0)
                try:
                    if item.get('managed'):
                        process,version=launch(item,devices,policy['modelCpu'])
                        self.servers[item['id']]=process
                        item.update(pid=process.pid,version=version)
                    self.probe(item)
                    if item.get('managed') and item.get('preload') and item['model'] not in item['loaded']:
                        raise ValueError('Не подтверждена загрузка модели')
                except (OSError,ValueError,subprocess.SubprocessError,http.client.HTTPException,KeyError,TypeError,AttributeError) as error:
                    item['error']=str(error)
                with self.cv:
                    self.items[item['id']]=item
            self.service=socketserver.ThreadingTCPServer(('127.0.0.1',0),Handler)
            self.service.daemon_threads=True
            self.service.pool=self
            threading.Thread(target=self.service.serve_forever,args=(.1,),daemon=True).start()

            if self.items:
                self.stop_monitor.clear()
                self.monitor=threading.Thread(target=self.refresh,daemon=True)
                self.monitor.start()

    def refresh(self):
        # Опрос вне блокировки очереди и вне срока конкретного HTTP-запроса.
        while not self.stop_monitor.wait(8):
            with self.cv:
                items=list(self.items.values())
            for e in items:
                if self.stop_monitor.is_set():
                    return
                if e.get('error') or e.get('provider')=='openai':
                    continue
                try:
                    data=self.loaded(e['url'])
                except (ValueError,OSError,KeyError,http.client.HTTPException,TypeError):
                    data={}
                with self.cv:
                    e['loaded']=data
            self.verify()

    @staticmethod
    def loaded(url):
        return {m['name']:dict(context=m.get('context_length'),digest=m.get('digest'),vram=m.get('size_vram'))
                for m in request(url,'/api/ps')['models']}

    def probe(self,e):
        url=e['url']
        if e.get('provider')=='openai':
            e['models']={m['id']:None for m in request(url,'/v1/models')['data']}
            return
        tags=request(url,'/api/tags')['models']
        e['models']={m['name']:m.get('digest') for m in tags}
        model=e.get('model')
        if model and model not in e['models']:
            raise ValueError('Модель не установлена: '+model)
        if e.get('preload'):
            request(url,'/api/generate',dict(model=model,prompt='',stream=False,keep_alive=-1,
                    options=dict(num_ctx=e['context'],num_thread=self.policy['modelCpu'])),timeout=30)
        try:
            e['loaded']=self.loaded(url)
        except (ValueError,OSError,KeyError,http.client.HTTPException):
            e['loaded']={}

    def register(self,grant,out):
        with self.cv:
            self.sessions[grant['token']]=(grant,out)
            self.results[grant['token']]=dict(requests=0,queueMs=0.,executionMs=0.,errors=0,rejected=0)
            return {'DELSK_SLOTS':str(self.service.server_address[1]),'DELSK_ATTEMPT':grant['token']}

    def cancel(self,token):
        with self.cv:
            self.sessions.pop(token,None)
            for key in list(self.assignments):
                if key[0]==token:
                    self.assignments.pop(key)
            self.cv.notify_all()

    def candidates(self,r,grant):
        actor=str(r['actor'])
        key=address(r['endpoint'])
        source=next((e for e in self.items.values() if address(e['url'])==key),None)
        if source is None:
            alias='local-'+str(key[1])+'-'+key[0]
            while alias in self.items:
                alias+='-'
            requested=r.get('strategySlots') or 1
            if type(requested) is not int or not 1<=requested<=8:return
            source=dict(id=alias,url=r['endpoint'],slots=requested,models={},loaded={},completed=0,provider=r['provider'])
            self.items[alias]=source
        if r.get('strategySlots') is not None:
            # Привязка уже записана в плане. Другие профили, теги и шардирование
            # внешнего сервера не меняем. Все миры делят один лимит на порт.
            slots=r['strategySlots']
            if (r['provider']=='openai' and source.get('provider')=='openai' and
                    type(slots) is int and 1<=slots<=8 and not source.get('managed')):
                source['slots']=min(source['slots'],slots)
                yield source
            return
        pin=self.policy['pins']
        target=(pin.get(grant['job']+'/'+actor) or pin.get(grant['job']) or pin.get(actor)
                or self.assignments.get((r['token'],actor)))
        model=r['model']
        def identity(item):
            digest=item['models'].get(model)
            row=item['loaded'].get(model,{})
            return (digest if digest and digest==row.get('digest') and row.get('context')==r.get('context')
                    and r.get('context') and item.get('provider','ollama')==r['provider'] else None)
        base=identity(source)
        for e in self.items.values():
            if target and e['id']!=target:
                continue
            if e.get('error') or e.get('provider','ollama')!=r['provider'] or e.get('model',model)!=model:
                continue
            if e.get('managed') and (e['id'] not in self.servers or self.servers[e['id']].poll() is not None):
                continue
            if e is source or base and base==identity(e):
                yield e

    def acquire(self,r,disconnected):
        now=time.monotonic()
        token=r['token']
        with self.cv:
            if token not in self.sessions:
                return None
            def reject(reason):
                self.rejections[reason]+=1
                self.results[token]['rejected']+=1
                return None
            if len(self.pending)>=self.policy['queue']:
                return reject('Очередь заполнена')
            grant,path=self.sessions[token]
            self.pending.append(r)
            try:
                while token in self.sessions and not disconnected():
                    choices=list(self.candidates(r,grant))
                    if not choices:
                        return reject('Нет совместимого исполнителя')
                    busy=collections.Counter(t['executor'] for t in self.active.values())
                    def free(q):
                        return [e for e in self.candidates(q,self.sessions[q['token']][0])
                                if busy[e['id']]<e['slots']]
                    order=sorted((q for q in self.pending if q['token'] in self.sessions),
                                 key=lambda q:q['token']==self.last)
                    if next((q for q in order if free(q)),None) is r:
                        e=min(free(r),key=lambda x:((busy[x['id']]+1)*x.get('latencyMs',1000),x['completed'],x['id']))
                        self.last=token
                        e['lastAssignment']=dict(series=grant.get('series'),job=grant['job'],attempt=grant['attempt'],
                                                 actor=r['actor'],model=r['model'])
                        if self.policy['sticky']:
                            self.assignments[token,str(r['actor'])]=e['id']
                        ticket=dict(r,tick=r.get('requestedTick'),series=grant.get('series'),job=grant['job'],attempt=grant['attempt'],executor=e['id'],url=e['url'],
                            digest=e['models'].get(r['model']),started=time.monotonic(),
                            waitMs=(time.monotonic()-now)*1000,path=path)
                        if e.get('managed'):
                            ticket['threads']=self.policy['modelCpu']
                            ticket['hold']=e.get('preload',False)
                        self.active[token,r['id']]=ticket
                        return ticket
                    self.cv.wait(.1)
                if token in self.sessions:
                    return reject('Отмена или истёк срок ожидания')
                return None
            finally:
                self.pending.remove(r)
                self.cv.notify_all()

    def release(self,ticket):
        with self.cv:
            if not self.active.pop((ticket['token'],ticket['id']),None):
                return
            e=self.items[ticket['executor']]
            latency=(time.monotonic()-ticket.pop('started'))*1000
            e['latencyMs']=.75*e.get('latencyMs',latency)+.25*latency
            e['completed']+=1
            if ticket.get('outcome')!='Completed':
                e['lastError']=ticket.get('outcome','Cancelled')
            ticket['executionMs']=latency
            ticket['late']=ticket['token'] not in self.sessions
            stats=self.results.get(ticket['token'])
            if stats is not None:
                stats['requests']+=1
                stats['queueMs']+=ticket['waitMs']
                stats['executionMs']+=latency
                stats['errors']+=int(ticket.get('outcome')!='Completed' or ticket['late'])
            ticket.pop('token')
            path=ticket.pop('path')
            with (path/'executor-requests.jsonl').open('a',encoding='utf-8') as stream:
                stream.write(json.dumps(ticket,ensure_ascii=False)+'\n')
            self.cv.notify_all()
            return not ticket['late']

    def verify(self):
        for key,proc in list(self.servers.items()):
            if self.stop_monitor.is_set():
                break
            try:
                device=confirm(proc,self.items[key]['gpu'])
                with self.cv:
                    self.items[key]['confirmed']=device
            except (OSError,ValueError,subprocess.SubprocessError):
                pass

    def finish(self,token):
        self.cancel(token)
        self.verify()
        with self.cv:
            return dict(items=copy.deepcopy(list(self.items.values())),**self.results.pop(token,{}))

    def snapshot(self):
        with self.cv:
            return dict(items=copy.deepcopy(list(self.items.values())),waiting=len(self.pending),rejections=dict(self.rejections),
                active=[{k:v for k,v in t.items() if k not in ('token','path')} for t in self.active.values()])

    def close(self):
        with self.start_lock:
            self.stop_monitor.set()
            if self.monitor is not None:
                self.monitor.join()
                self.monitor=None
            if self.service:
                self.service.shutdown()
                self.service.server_close()
                self.service=None
            for key,process in self.servers.items():
                stop(process)
                self.items[key]['stopped']=True
            self.servers.clear()
            with self.cv:
                self.results.clear()

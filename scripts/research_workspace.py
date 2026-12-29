"""Research workspace files and views. No economic calculations.
Author: Шелестов Максим Евгеньевич.
"""
import copy
import csv
from functools import lru_cache
import gzip
import io
import json
from pathlib import Path
import re
import shutil
import urllib.request
from urllib.parse import urlsplit
import uuid


CHART_METRICS = {'cash_minor', 'stock_base_value_minor', 'headcount', 'stock_units', 'enterprises', 'equipment'}


@lru_cache(maxsize=32)
def agent_chart(path, _stamp, _size, metric, first, last, actor):
    count, horizon = 0, None
    bounds = {}
    buckets = {}
    width = max(1, (last-first+24)//24)
    with path.open(encoding='utf-8', newline='') as stream:
        for row in csv.DictReader(stream):
            if not row.get('tick') or not row.get('actor_id'):
                continue
            tick = int(row['tick'])
            count += 1
            horizon = tick if horizon is None else max(tick,horizon)
            actor_id = row['actor_id']
            value = row.get(metric)
            if not first <= tick <= last or actor and actor != actor_id or not value:
                continue
            value = int(value)
            point = (tick,value)
            start,end = bounds.setdefault(actor_id,(point,point))
            bounds[actor_id] = (min(start,point),max(end,point))
            key = (actor_id,(tick-first)//width)
            low,high = buckets.get(key,(point,point))
            buckets[key] = (point if value<low[1] else low,point if value>high[1] else high)
    selected = {(actor_id,tick,value) for (actor_id,_),pair in buckets.items() for tick,value in pair}
    selected.update((actor_id,tick,value) for actor_id,pair in bounds.items() for tick,value in pair)
    rows = [dict(tick=str(tick),actor_id=actor_id,**{metric:str(value)})
            for actor_id,tick,value in sorted(selected,key=lambda p:(p[1],int(p[0])))]
    return dict(rows=rows,sourceRows=count,horizon=horizon,metric=metric)


@lru_cache(maxsize=8)
def actor_report(folder, actor, _stamp, _size):
    from research_actor import final_actor
    return final_actor(folder, actor)


def model_tags(endpoint, provider='ollama'):
    paths = {'ollama': '/api/tags', 'openai': '/v1/models'}
    if provider not in paths:
        raise ValueError('Неизвестный провайдер локальной модели')
    url = urlsplit(endpoint)
    if (url.scheme not in ('http', 'https') or url.hostname not in ('localhost', '127.0.0.1', '::1')
            or url.username or url.password or url.path not in ('', '/') or url.query or url.fragment):
        raise ValueError('Используйте локальный адрес сервера без пути и учётных данных')
    class NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, *args):
            return None
    client = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    with client.open(endpoint.rstrip('/')+paths[provider], timeout=3) as response:
        raw = response.read(65537)
        if len(raw)>65536:
            raise ValueError('Слишком большой список моделей')
        payload = json.loads(raw)
        if provider == 'openai':
            return {'models': [{'name': model['id']} for model in payload['data']]}
        return payload


def prepare_participants(plan, scenario, controllers, economy):
    """Resolve startup data only; the actual runner validates it after applying economy."""
    from research_lab import fields, integer
    if 'participants' not in plan:
        return None
    members=plan['participants']
    if not isinstance(members,list) or not 2<=len(members)<=16:
        raise ValueError('Нужны человек и 1–15 NPC')
    result=[]
    npcs=[]
    template=controllers['npcs'][0]
    for index, member in enumerate(members):
        fields(member,['id','cashMinor','inventoryCapacity','position','preferredInput','difficulty'],
               ['id','cashMinor','inventoryCapacity','position'])
        if not integer(member['id'],1,16) or member['id']!=index+1 or not integer(member['cashMinor'],0,2**53-1) or not integer(member['inventoryCapacity'],1,10**9):
            raise ValueError('Участники: последовательные ID с 1, точные деньги и положительная вместимость')
        fields(member['position'],['x','z'],['x','z'])
        if not all(integer(member['position'][k],0,scenario['mapWidth' if k=='x' else 'mapHeight']-1) for k in ('x','z')):
            raise ValueError('Старт вне карты')
        preference=member.get('preferredInput','wood' if index%2 else 'grain')
        if preference not in {n['itemId'] for n in scenario['resourceNodes']}:
            raise ValueError('Предпочтение должно соответствовать доступному сырью')
        difficulty=member.get('difficulty','Medium')
        if difficulty not in ('Easy','Medium','Hard'):
            raise ValueError('Неизвестная сложность')
        result.append(dict(id=index+1,cashMinor=member['cashMinor'],position=member['position'],
                           inventoryCapacity=member['inventoryCapacity'],publicPreferenceItem=preference if index else ''))
        if index:
            npc=copy.deepcopy(template)
            npc.update(actorId=index+1,preferredInput=preference,difficulty=difficulty)
            npc.pop('planning',None)
            npcs.append(npc)
    if len({(m['position']['x'],m['position']['z']) for m in result})!=len(result):
        raise ValueError('Стартовые клетки должны различаться')
    controllers.update(humanActorId=1,npcs=npcs)
    return dict(participants=result)


def binary_hashes():
    from research_lab import ROOT,digest
    folder=ROOT/'src/Research.Runner/bin/Release/net10.0'
    return {p.name:digest(p) for p in sorted(folder.glob('*.dll'))}


def compatible(lab,left,right,left_arm,right_arm):
    """Pair only equivalent inputs after removing explicitly declared factors."""
    from research_lab import read
    if 'hiring' in left['plan'] or 'hiring' in right['plan']:
        return False
    if left.get('binaries')!=right.get('binaries') or left['plan']['ticks']!=right['plan']['ticks']:
        return False
    if left['plan'].get('measurementTick') != right['plan'].get('measurementTick'):
        return False
    l_job=next((j for j in left['jobs'] if j.get('arm')==left_arm),{})
    r_job=next((j for j in right['jobs'] if j.get('arm')==right_arm),{})
    if l_job.get('mode')==r_job.get('mode')=='hybrid' and l_job.get('strategy')!=r_job.get('strategy'):
        return False
    if left['plan']['mode'] == right['plan']['mode'] == 'hybrid' and any(
            left['plan'].get(key) != right['plan'].get(key) for key in ('modelStudy', 'modelTiming')):
        return False
    if {j.get('modelWait', False) for j in left['jobs']} != {j.get('modelWait', False) for j in right['jobs']}:
        new_matched_study = (left['plan'].get('modelStudy') and right['plan']['mode'] == 'algorithmic' or
                             right['plan'].get('modelStudy') and left['plan']['mode'] == 'algorithmic')
        if not new_matched_study:
            return False
    factors={f['path'] for s in (left,right) for f in s['plan']['factors']}
    # Составные изменения (например, все версии рецепта) разрешены одной валидацией серии.
    if 'design' in left['plan'] or 'design' in right['plan']:
        if left['id'] == right['id']:
            return True
        if left['plan'].get('design') != right['plan'].get('design') or factors:
            return False
    if factors & {'world.rebalance', 'model.selection'} and left['id'] != right['id']:
        return False
    def normalized(series,arm):
        folder=lab.workspace/series['id']/'inputs'
        scenario=read(folder/'scenario.json')
        economy=read(folder/arm/'economy.json')
        controllers=read(folder/arm/'controllers.json')
        setup=read(folder/arm/'setup.json') if (folder/arm/'setup.json').exists() else None
        ordinary=read(folder/arm/'ordinary.json') if (folder/arm/'ordinary.json').exists() else None
        election_policy=read(folder/arm/'electionPolicy.json') if (folder/arm/'electionPolicy.json').exists() else None
        for path in factors:
            if path == 'world.rebalance':
                # Единственная разрешённая база этой серии проверена при построении вариантов.
                economy = None
                continue
            if path == 'model.selection':
                continue
            if ordinary is not None and path=='ordinary.npcCount':
                ordinary.pop('npcCount', None)
                continue
            if ordinary is not None and path=='npc.productionPolicy':
                ordinary.pop('npcProductionPolicy', None)
                continue
            if ordinary is not None and path=='npc.difficulty':ordinary.pop('difficulty',None)
            if path in ('npc.difficulty','npc.negotiationsEnabled'):
                for npc in controllers['npcs']:
                    npc.pop(path.split('.')[1],None)
                    if path=='npc.difficulty':npc.pop('planning',None)
            elif economy is not None:
                parts=path.split('.');node=economy
                for part in parts[:-1]:node=node.get(part,{})
                node.pop(parts[-1],None)
        return scenario,economy,controllers,setup,ordinary,election_policy
    return normalized(left,left_arm)==normalized(right,right_arm)


def validate_recording(folder):
    summary=json.loads((folder/'summary.json').read_text(encoding='utf-8'))
    if not (folder/'world-index.jsonl').exists():
        raise ValueError('Не найдена запись мира')
    expected=0
    offset=0
    with (folder/'world-index.jsonl').open(encoding='utf-8') as index, (folder/'world-frames.jsonl').open('rb') as frames:
        for line in index:
            row=json.loads(line)
            if row['tick']!=expected or row['offset']!=offset or not 0<row['length']<4*1024*1024:
                raise ValueError('Неполная последовательность кадров')
            data=frames.read(row['length'])
            frame=json.loads(data)
            if len(data)!=row['length'] or frame['tick']!=expected or not data.endswith(b'\n'):
                raise ValueError('Неполный кадр мира')
            if expected==summary['tick'] and frame['stateHash']!=summary['stateHash']:
                raise ValueError('Последний кадр не совпал с итогом')
            expected+=1
            offset+=row['length']
        if frames.read(1) or expected!=summary['tick']+1:
            raise ValueError('Запись мира не дошла до конечного шага')


class Workspace:
    def __init__(self,lab):
        self.lab=lab

    def series(self,key):
        found=next((s for s in self.lab.series if s['id']==key),None)
        if found is None:
            raise ValueError('Неизвестный опыт')
        return found

    def folder(self,key):
        self.series(key)
        root = self.lab.workspace.resolve()
        path = root/key
        if path.is_symlink() or path.resolve() != path or path.parent != root:
            raise ValueError('Недопустимая папка опыта')
        return path

    def file(self,key,relative,*,download=False):
        base=self.folder(key)
        relative=str(relative).replace('\\','/').lstrip('/')
        parts=relative.split('/')
        if not parts or any(part in ('', '..') or part.endswith(':') for part in parts):
            raise ValueError('Неизвестный файл опыта')
        path=base.joinpath(*parts)
        supported = path.suffix in ('.json','.jsonl','.csv','.log') or download and path.name in ('decisions.jsonl.gz','decisions.dag.zip')
        if not supported or not path.resolve().is_relative_to(base) or path.is_symlink() or not path.is_file():
            raise ValueError('Неизвестный файл опыта')
        return path

    def describe(self,key):
        base=self.folder(key)
        files=[]
        for path in sorted(base.rglob('*')):
            if path.is_file() and not path.is_symlink() and path.resolve().is_relative_to(base):
                files.append(dict(path=path.relative_to(base).as_posix(),bytes=path.stat().st_size))
        return dict(files=files,bytes=sum(f['bytes'] for f in files),series=copy.deepcopy(self.series(key)))

    def manage(self,data):
        from research_lab import write
        action=data['action']
        with self.lab.lock:
            selected=data.get('selected',[data.get('id')])
            rows=[self.series(key) for key in selected]
            if action not in ('rename','archive','restore','delete','duplicate'):
                raise ValueError('Неизвестное действие')
            if action!='rename' and any(j['status']=='running' for s in rows for j in s['jobs']):
                raise ValueError('Сначала остановите активный опыт')
            if action=='rename':
                name=data['name'].strip()
                if not 1<=len(name)<=120:raise ValueError('Название: 1–120 символов')
                rows[0]['name']=name
            elif action in ('archive','restore'):
                for s in rows:s['archived']=action=='archive'
            elif action=='delete':
                # Resolve all targets before mutating. Only known workspace-owned series.
                paths=[self.folder(s['id']) for s in rows]
                for path in paths:
                    shutil.rmtree(path)
                self.lab.series=[s for s in self.lab.series if s not in rows]
            elif action=='duplicate':
                return dict(plan=copy.deepcopy(rows[0]['plan']))
            self.lab.save()
            return self.lab.snapshot()

    def control(self,key,action,job_id=None,attempt=None):
        from research_lab import write
        if action not in ('paused','running','cancelled'):
            raise ValueError('Неизвестная команда')
        with self.lab.lock:
            if self.lab.stopping and action != 'cancelled':
                raise ValueError('Лаборатория завершает работу')
            series=self.series(key)
            if 'hiring' in series['plan']:
                raise ValueError('Короткие эпизоды найма выполняются целиком. Можно поставить на паузу очередь.')
            jobs=[j for j in series['jobs'] if j['status']=='running' and
                  (job_id is None or j['id']==job_id and j['attempt']==attempt)]
            if not jobs:raise ValueError('Активной попытки нет')
            if action=='cancelled':
                for grant in self.lab.active.values():
                    if grant['series']==key and (job_id is None or grant['job']==job_id):
                        self.lab.pool.cancel(grant['token'])
            if action=='cancelled' and job_id is None:
                self.lab.paused=True
            for job in jobs:
                out=self.folder(key)/'runs'/job['id']/str(job['attempt'])
                write(out/'control.json',dict(action=action))
        return dict(action=action)

    def preview(self,key,relative,cursor=0,tail=False):
        path=self.file(key,relative)
        size=path.stat().st_size
        cursor=max(0,int(cursor))
        # Конец журнала, а не весь файл: большой stdout не должен подвешивать страницу.
        if str(tail).lower() in ('1','true','yes') or tail is True:
            cursor=max(0,size-64*1024)
        with path.open('rb') as stream:
            stream.seek(cursor)
            raw=stream.read(64*1024)
            # Text pages end at a complete UTF-8 character.
            while raw:
                try:text=raw.decode('utf-8-sig' if cursor==0 else 'utf-8');break
                except UnicodeDecodeError as e:
                    if e.start<len(raw)-4:raise ValueError('Файл не UTF-8')
                    raw=raw[:-1]
            else:text=''
        return dict(text=text,cursor=cursor,nextCursor=cursor+len(raw),hasMore=cursor+len(raw)<path.stat().st_size,size=path.stat().st_size)

    def attempt(self,key,job_id,attempt):
        s=self.series(key)
        job=next((j for j in s['jobs'] if j['id']==job_id),None)
        if job is None or not 1<=int(attempt)<=job['attempt']:
            raise ValueError('Неизвестная попытка')
        return f"runs/{job_id}/{int(attempt)}"

    def world(self,key,job,attempt,tick,checkpoint=False):
        prefix=self.attempt(key,job,attempt)
        tick=int(tick)
        try:
            index=self.file(key,prefix+'/world-index.jsonl')
        except ValueError:
            index=None
        if index and not checkpoint:
            with index.open(encoding='utf-8') as stream:
                row=next((r for line in stream if line.endswith('\n') and (r:=json.loads(line))['tick']==tick),None)
            if row:
                with self.file(key,prefix+'/world-frames.jsonl').open('rb') as stream:
                    stream.seek(row['offset'])
                    return json.loads(stream.read(row['length'])) | {'source': 'frame'}
        from research_inspection import frame
        return frame(self.lab,key,job,attempt,tick)

    def chart(self,key,job,attempt,metric='cash_minor',first=0,last=10000,actor='',view='cumulative'):
        from research_charts import METRICS, chart_source, source_chart
        from research_lab import read_metadata
        first,last=int(first),int(last)
        if (metric not in CHART_METRICS | METRICS or not 0 <= first <= last <= 1_000_000
                or view not in ('cumulative','interval') or actor and actor not in {str(n) for n in range(1,17)}):
            raise ValueError('Недопустимый показатель или интервал графика')
        prefix=self.attempt(key,job,attempt)
        name = 'agents.csv' if metric in CHART_METRICS else chart_source(metric)
        def artifact(filename):
            try: return self.file(key,prefix+'/'+filename)
            except ValueError: return None
        if metric=='population' and (metrics:=artifact('metrics.csv')):
            from research_charts import population_chart
            samples=artifact('economy-samples.jsonl')
            result=population_chart(metrics,metrics.stat().st_mtime_ns,samples,
                samples.stat().st_mtime_ns if samples else None,first,last)
            if result:return result
        if name=='model-decisions.jsonl' and artifact('strategy.jsonl'):
            name='strategy.jsonl'
        file = artifact(name)
        if file is None and name == 'decisions.jsonl' and (marker := artifact('decisions-storage.json')):
            for archive in ('decisions.dag.zip','decisions.jsonl.gz'):
                compressed = marker.with_name(archive)
                if not compressed.is_symlink() and compressed.is_file():
                    file = compressed
                    break
        if file is None:
            return dict(rows=[],sourceRows=0,horizon=None,metric=metric,source=name)
        stat=file.stat()
        if name == 'agents.csv':
            return agent_chart(file,stat.st_mtime_ns,stat.st_size,metric,first,last,actor) | {'source':name}
        horizon = None
        try:
            marker = artifact('run-progress.json') or artifact('summary.json')
            if marker is not None:
                horizon = read_metadata(marker).get('tick')
        except (OSError,ValueError):
            pass
        state = (artifact('final-state.json') if name == 'ledger.jsonl' else
                 artifact('summary.json') if name == 'economy-diagnostics.json' else None)
        return source_chart(file,(stat.st_mtime_ns,stat.st_size),metric,first,last,actor,view,
                            horizon,state,state.stat().st_mtime_ns if state else None)

    def overview_charts(self, key, job, attempt, first, last, view):
        from research_charts import overview_legacy_metrics, overview_samples
        first, last = int(first), int(last)
        if not 0 <= first <= last <= 1_000_000 or view not in ('cumulative', 'interval'):
            raise ValueError('Недопустимый интервал графика')
        folder = self.attempt(key, job, attempt)
        try:
            path = self.file(key, folder+'/economy-samples.jsonl')
        except ValueError:
            cash = self.chart(key, job, attempt, 'cash_minor', first, last)
            metrics = {'cash_minor':cash}
            try:
                path = self.file(key, folder+'/metrics.csv')
            except ValueError:
                pass
            else:
                stat = path.stat()
                metrics.update(overview_legacy_metrics(path, (stat.st_mtime_ns, stat.st_size), first, last, view))
            return dict(actors=sorted({r['actor_id'] for r in cash['rows']}, key=int), metrics=metrics)
        stat = path.stat()
        overview=overview_samples(path, (stat.st_mtime_ns, stat.st_size), first, last, view)
        population=self.chart(key,job,attempt,'population',first,last)
        return overview|dict(metrics=overview['metrics']|dict(population=population))

    def actor(self,key,job,attempt,actor):
        prefix=self.attempt(key,job,attempt)
        if not 1<=int(actor)<=16:
            raise ValueError('Недопустимый участник')
        try:
            marker=self.file(key,prefix+'/summary.json')
        except ValueError:
            return {'available':False,'reason':'Итоговое состояние ещё не выгружено.'}
        sources=('final-state.json','economy-diagnostics.json','events.jsonl','ledger.jsonl','agents.csv',
                 'candidate-trace.jsonl','candidate-trace-index.json','model-study.json',
                 'fleet.json','development.json','public-economy.json','scenario.json','negotiations.json','labor.csv','roads.json','services.json')
        stamps=tuple((p.stat().st_mtime_ns,p.stat().st_size) for name in sources
                     if (p:=marker.parent/name).is_file() and not p.is_symlink())
        return actor_report(marker.parent,int(actor),marker.stat().st_mtime_ns,stamps)

    def decision_history(self, key, job_id, attempt, actor, first=0, last=1_000_000, cursor=0,
                         mode='', search='', detail=False):
        from research_decisions import history
        series = self.series(key)
        base = self.folder(key)
        folder = base/self.attempt(key, job_id, attempt)
        if folder.resolve() != folder:
            raise ValueError('Недопустимая папка попытки')
        job = next(j for j in series['jobs'] if j['id'] == job_id)
        origins = job.get('attemptOrigins', {})
        starts = job.get('attemptStartTicks', {})
        ancestors = []
        number = int(attempt)
        cutoff = 1_000_001
        while str(number) in starts and (parent := origins.get(str(number))) is not None and 1 <= parent < number:
            path = base/self.attempt(key, job_id, parent)
            if path.resolve() != path:
                break
            cutoff = min(cutoff, starts[str(number)])
            ancestors.append((path, cutoff))
            number = parent
        return history(folder, int(actor), int(first), int(last), int(cursor), mode, search, detail, ancestors)

    def journal(self,key,job,attempt,kind,cursor=0,actor='',search='',important='false',tick=''):
        # live-* пишет наблюдатель с кадрами мира. Обычная запись оставляет итоговые events/decisions.
        names={'events':('live-events.jsonl','events.jsonl'),'decisions':('live-decisions.jsonl','decisions.jsonl'),
               'models':('model-transcripts.jsonl',),'candidate-trace':('candidate-trace.jsonl',)}
        if kind not in names:raise ValueError('Неизвестный журнал')
        prefix=self.attempt(key,job,attempt)
        path=None
        for name in names[kind]:
            try:path=self.file(key,prefix+'/'+name)
            except ValueError:continue
            else:break
        compressed=False
        if path is None and kind=='decisions':
            try: parent=self.file(key,prefix+'/decisions-storage.json').parent
            except ValueError: pass
            else:
                for archive in ('decisions.dag.zip','decisions.jsonl.gz'):
                    candidate=parent/archive
                    if candidate.is_file() and not candidate.is_symlink():
                        path=candidate
                        compressed=True
                        break
        if path is None:return dict(rows=[],nextCursor=0,hasMore=False)
        rows=[]
        from research_decision_archive import MetadataStream, NAME
        if path.name == NAME:
            reader = MetadataStream(path,int(actor) if actor else None,int(tick) if tick else 0,int(tick) if tick else 1_000_000)
        else:
            reader = gzip.open(path,'rb') if compressed else path.open('rb')
        with reader as stream:
            stream.seek(max(0,int(cursor)))
            for _ in range(1000):
                raw=stream.readline(2*1024*1024)
                if not raw:break
                if not raw.endswith(b'\n'):break
                row=json.loads(raw)
                if len(raw) > 8192 or path.name == NAME:
                    decision=row.get('decision') if isinstance(row.get('decision'), dict) else {}
                    actions=decision.get('actions') if isinstance(decision.get('actions'), list) else []
                    row=dict(tick=row.get('tick'), actor=row.get('actor', row.get('actorId')),
                             decision=dict(goal=decision.get('goal'), reason=decision.get('reason'),
                                           actions=[item.get('kind') for item in actions if isinstance(item, dict)]),
                             omitted='Полное наблюдение не отправлено в браузер. Файл журнала на диске сохранён.')
                actor_id=row.get('actorId',row.get('actor',{}))
                actor_id=actor_id.get('value','') if isinstance(actor_id,dict) else actor_id
                if actor and str(actor_id)!=actor:continue
                if tick and str(row.get('tick'))!=tick:continue
                text=raw.decode('utf-8').lower()
                if search.lower() not in text:continue
                if important=='true' and not any(term in text for term in ('reject','fail','invalid','timeout','cancel','fallback')):continue
                rows.append(row)
                if len(rows)>=100:break
            position=stream.tell()
            more=bool(stream.peek(1)) if compressed else position<path.stat().st_size
        return dict(rows=rows,nextCursor=position,hasMore=more)

    def profiles(self):
        from research_lab import read
        file=self.lab.workspace/'profiles.json'
        return read(file) if file.exists() else []

    def save_profile(self,data):
        from research_lab import write
        if data['kind']=='strategy':
            from research_strategy import validate_profile, CREDENTIAL
            validate_profile(data['value'])
            if not isinstance(data['name'],str) or not data['name'].isprintable() or len(data['name'])>64 or CREDENTIAL.search(data['name']):
                raise ValueError('Выберите короткое название профиля до 64 символов')
        elif data['kind'] not in ('economy','model','actor','balance'):
            raise ValueError('Неизвестный тип профиля')
        name=str(data['name']).strip()
        if not 1<=len(name)<=120:raise ValueError('Название: 1–120 символов')
        values=self.profiles()
        key=uuid.uuid4().hex
        relative=f"profiles/{key}.json"
        write(self.lab.workspace/relative,data['value'])
        values.append(dict(id=key,name=name,kind=data['kind'],path=str(self.lab.workspace/relative)))
        write(self.lab.workspace/'profiles.json',values)
        return values

"""Локальная проба отдельными процессами без изменения пользовательских сохранений."""
import json
import os
import subprocess
import tempfile
import threading
import time
from pathlib import Path
from research_resources import memory, MIB, signature
from research_lab_launch import ROOT, RUNNER, runner_digest

VERSION=3


def identity(hw):
    return dict(machine=hw['machine'],binary=runner_digest(),runtime=subprocess.check_output(
        ['dotnet','--list-runtimes'],text=True,timeout=6).strip(),version=VERSION)


def saved(root,hw):
    path=root/'calibration.local.json'
    if path.exists():
        try:
            profile=json.loads(path.read_text(encoding='utf-8'))
            if profile['identity']==identity(hw):
                return profile
        except (ValueError,OSError,KeyError,subprocess.SubprocessError):
            pass
    return None


def group(commands,workers,cancel,deadline,folder):
    start=time.monotonic()
    jobs=[]
    lag=0
    try:
        for i,cmd in enumerate(commands):
            log=folder/f'{i}.log'
            with log.open('wb') as stream:
                jobs.append((log,subprocess.Popen(cmd,stdout=stream,stderr=subprocess.STDOUT,
                    env=os.environ|{'DELSK_WORKERS':str(workers)})))
        while any(p.poll() is None for _,p in jobs):
            t=time.monotonic()
            if cancel.wait(.05):
                raise ValueError('Подбор отменён')
            if t>=deadline:
                raise ValueError('Истёк бюджет калибровки')
            lag=max(lag,time.monotonic()-t-.05)
        results=[]
        for path,p in jobs:
            lines=path.read_text(encoding='utf-8',errors='replace').splitlines()
            if p.returncode or not lines:
                raise ValueError('Проба не завершилась. '+ ' '.join(lines[:2])[:320])
            results.append(json.loads(lines[-1]))
        return dict(worlds=len(jobs),workers=workers,seconds=time.monotonic()-start,
                    hostLagMs=round(lag*1000,2),runs=results)
    finally:
        for _,p in jobs:
            if p.poll() is None:
                p.kill()
                p.wait()


def measure(hw,late,cancel,notify,seconds=120):
    deadline=time.monotonic()+seconds
    cap=min(hw['physical'] or 1, hw['availableCpu'])
    rows=[]
    with tempfile.TemporaryDirectory(prefix='delsk-trial-') as name:
        folder=Path(name)
        notify('Подготовка раннего состояния')
        cp=folder/'early.json'
        group([['dotnet',str(RUNNER),'--scenario',str(ROOT/'scenarios/presentation-map-one-v3.json'),
            '--controllers',str(ROOT/'scenarios/baseline-controllers.json'),'--mode','headless','--script','baseline',
            '--ticks','60','--seed','42','--checkpoint',str(cp),'--output',str(folder/'start')]],1,cancel,deadline,folder)
        for source in [cp]+([late] if late else []):
            baseline=None
            cmd=['dotnet',str(RUNNER),'--resource-trial',str(source)]
            for worlds,workers in [(1,1),(1,2),(1,4),(2,1),(4,1),(2,2)]:
                if worlds*workers>cap:
                    continue
                if worlds>1 and worlds*peak>max(0,(memory()['availableMiB'] or 0)-768):
                    continue
                notify(f'Миров {worlds}, работников {workers} · '+('ранняя проба' if source==cp else 'поздняя проба'))
                row=group([cmd]*worlds,workers,cancel,deadline,folder)
                runs=row['runs']
                peak=max(x['peak'] for x in runs)/MIB
                baseline=baseline or (runs[0]['hash'],runs[0]['controllers'])
                if any((x['hash'],x['controllers'])!=baseline for x in runs):
                    raise ValueError('Расхождение состояния пробы')
                row.update(start=runs[0]['start'],rate=72*worlds/max(x['elapsed'] for x in runs),
                           peakMiB=sum(x['peak'] for x in runs)/MIB)
                rows.append(row)
    baseline=next(r for r in rows if r['start']==rows[-1]['start'])
    candidates=[baseline]
    for r in rows:
        if (r['start']==baseline['start'] and r['hostLagMs']<100 and r['rate']>baseline['rate']*1.05 and
            r['worlds']*r['workers']<=max(1,cap-1) and r['peakMiB']<(hw['availableMiB'] or 0)*.7 and
            max(x['elapsed'] for x in r['runs'])<baseline['runs'][0]['elapsed']*1.6 and
            (r['workers']==1 or all(x['checks'] for x in r['runs']))):
            candidates.append(r)
    best=max(candidates,key=lambda r:r['rate'])
    single=max((r for r in candidates if r['worlds']==1),key=lambda r:r['rate'])
    return dict(workload=dict(seed=42,warm=24,ticks=72,lateTick=rows[-1]['start'] if late else None),
                identity=identity(hw),singleWorkers=single['workers'],peakPerWorld=best['peakMiB']/best['worlds'],
                worlds=best['worlds'],workers=best['workers'],rows=rows,
                late=bool(late),budgetSeconds=seconds,created=time.time())


def start(lab,cancel=False):
    from research_lab import write
    with lab.lock:
        if cancel:
            if getattr(lab,'cancel_probe',None):
                lab.cancel_probe.set()
            return {}
        if lab.thread or lab.stopping or (lab.tuning or {}).get('running'):
            raise ValueError('Завершите активные прогоны или дождитесь подбора')
        lab.cancel_probe=threading.Event()
        lab.tuning=dict(running=True,message='Подготовка')
        choices=[]
        for series in lab.series:
            for job in series['jobs']:
                if job.get('mode')!='algorithmic' or job.get('status')!='succeeded':
                    continue
                folder=lab.workspace/series['id']/'runs'/job['id']
                path=folder/(str(job['attempt'])+'-world.save.json')
                data=folder/str(job['attempt'])/'run-progress.json'
                if path.is_file() and data.is_file() and path.resolve()==path:
                    try:
                        tick=json.loads(data.read_text(encoding='utf-8')).get('checkpointTick') or 0
                        if tick>=10000:
                            choices.append((tick,path,signature(series['plan'])))
                    except (OSError,ValueError):
                        pass
        def run():
            try:
                trial=measure(lab.hardware,max(choices)[1] if choices else None,lab.cancel_probe,
                              lambda msg:lab.tuning.update(message=msg))
                trial['plan']=max(choices)[2] if choices else None
                # Только наблюдавшиеся данные. При подборе модель не вызывается.
                model=[]
                for path in lab.workspace.glob('*/runs/*/*/resources.json'):
                    if lab.cancel_probe.is_set():
                        raise ValueError('Подбор отменён')
                    try:
                        data=json.loads(path.read_text(encoding='utf-8'))
                        if (data.get('hardware',{}).get('machine')!=lab.hardware['machine'] or
                            data.get('requested',{}).get('endpoints')!=lab.policy['endpoints']):
                            continue
                        x=data.get('executors',{})
                        if x.get('requests'):
                            model.append(dict(time=data['finished'],count=x['requests'],queue=x['queueMs'],
                                delay=x['executionMs'],failed=x.get('errors',0)+x.get('rejected',0),
                                fallbacks=(data['progress'].get('decisions') or {}).get('fallbacks')))
                    except (OSError,ValueError,TypeError,KeyError):
                        continue
                sample=sorted(model,key=lambda x:x['time'])[-8:]
                trial.update(modelSamples=sample,modelEndpoints=lab.policy['endpoints'],
                    modelLimit=1 if not sample or any(x['failed'] or x['fallbacks'] or x['queue']>.2*x['delay']
                        for x in sample) else max(1,sum(e.get('slots',1) for e in lab.policy['endpoints'])))
                with lab.lock:
                    if lab.cancel_probe.is_set():
                        raise ValueError('Подбор отменён')
                    write(lab.workspace/'calibration.local.json',trial)
                    lab.calibrated=trial
                    lab.tuning=dict(running=False,message='Профиль сохранён для режима Авто')
            except Exception as error:
                lab.tuning=dict(running=False,message=str(error))
        lab.probe_thread=threading.Thread(target=run,daemon=False)
        lab.probe_thread.start()
        return lab.tuning

"""Сравнение прогнозов по доступному префиксу. Файлы мира читаются без запуска симуляции."""
import argparse
import csv
import io
import json
from pathlib import Path
import statistics as stat
import subprocess
import tempfile
import zipfile

from run import DOC, save

METHODS = ['window','average','linear','adaptive']


def synthetic(kind):
    goal = 300 if kind=='short' else 30000
    t = sim = paused = 0
    points = []
    def add(phase):
        points.append(dict(Run=kind,Start=0,Target=goal,Tick=t,Simulation=sim,Save=now-sim-paused,
                           Interval=2000 if kind=='saves' else 0,Now=now,Phase=phase,Rate=None,Synthetic=True,
                           Active=now-paused))
    now = 0
    add('running')
    while t<goal:
        fraction = t/goal
        speed = dict(slower=100/(1+3*fraction),faster=100/(4-3*fraction),
                     jump=80 if t<10000 else 30, recovery=30 if 10000<=t<20000 else 80,
                     unstable=[45,62,55,80,54,71,65,58][sim%8],
                     parallel=35 if 5000<=t<16000 else 60).get(kind, 50)
        now += 1
        sim += 1
        if not (kind=='stalled' and 150<=sim<180):
            t = min(goal,t+round(speed))
        add('running')
        if kind=='saves' and t%2000==0 and t<goal:
            add('checkpointing')
            now+=4
            add('running')
        if kind=='pause' and t==10000:
            add('paused')
            now+=600
            paused+=600
            add('running')
    return points


def historical(path, interval):
    start,observed_interval=None,0
    if path.suffix.lower()=='.zip':
        with zipfile.ZipFile(path) as z:
            def csvfile(name):
                exact=[n for n in z.namelist() if n.split('/')[-1]==name+'.csv']
                if len(exact)!=1:
                    return []
                return list(csv.DictReader(io.StringIO(z.read(exact[0]).decode('utf-8-sig'))))
            rows=csvfile('performance')
            checkpoints=csvfile('checkpoints')
            windows=csvfile('performance-windows')
            if not rows:
                raise ValueError('Нужен экономический ZIP с одной таблицей performance.csv')
            if not interval and checkpoints:
                observed_interval=int(checkpoints[0]['tick'])
            # В старой выгрузке checkpointSeconds есть только в завершённых окнах.
            elapsed={}
            cost=0
            for w in windows:
                cost+=float(w.get('checkpointSeconds') or 0)
                elapsed[int(w['end'])]=cost
            meta=json.loads(z.read('manifest.json')) if 'manifest.json' in z.namelist() else {}
            goal=int(rows[0].get('target') or meta.get('target') or 0)
            if goal<=0:
                raise ValueError('Не указан плановый горизонт')
            start=meta.get('startTick')
            key=path.stem
    else:
        rows=[json.loads(line) for line in path.read_text().splitlines()]
        goal=rows[0]['target']
        key=path.parents[1].name
        elapsed={}
    points=[]
    for r in rows:
        def number(k):
            return float(r[k]) if r.get(k) not in (None,'','null') else None
        tick=int(r['tick'])
        phase=r.get('phase') or 'running'
        rate=(number('ticksPerSecond60') or number('ticksPerSecond30')) if number('ticksPerSecond30') else None
        if phase not in ('running','waiting-model','voting') or (number('stalledSeconds') or 0)>=5:
            rate=None
        now=number('elapsedSeconds')
        if now is None or number('simulationSeconds') is None:
            continue
        saving=number('checkpointSeconds')
        if saving is None:
            saving=max((v for k,v in elapsed.items() if k<tick),default=0)
        if not interval and tick>=observed_interval and saving>0:
            interval=observed_interval
        points.append(dict(Run=key,Start=int(r.get('startTick') or start or rows[0]['tick']),Target=goal,Tick=tick,
            Simulation=number('simulationSeconds'),Save=saving,Interval=interval,Now=now,Phase=phase,
            Rate=rate,Synthetic=False,Active=now-(number('pauseSeconds') or 0)))
    if not points or points[-1]['Tick']!=goal or any(p['Tick']<p['Start'] for p in points):
        raise ValueError('Нужен завершённый прогон')
    return points


def forecast(runs):
    code=Path('src/Research.Runner/ActiveClock.cs').resolve()
    with tempfile.TemporaryDirectory() as work:
        root=Path(work)
        project=root/'Replay.csproj'
        project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup><Compile Include="{code}"/><Compile Include="{DOC/'tools/EtaReplay.cs'}"/></ItemGroup>
</Project>""")
        subprocess.run(['dotnet','build',project,'-c','Release','-v:q'],check=True)
        source=''.join(json.dumps(p)+'\n' for run in runs for p in run)
        result=subprocess.run(['dotnet',root/'bin/Release/net10.0/Replay.dll'],input=source,
                              text=True,stdout=subprocess.PIPE,check=True)
        return iter(json.loads(x) for x in result.stdout.splitlines())


def scores(points, output):
    # Факт нужен только при вычислении ошибки. Прогноз строится до этой операции.
    block=[]
    samples=[]
    last=points[0]
    sampled=-1
    for p in points:
        tick,goal,sim=p['Tick'],p['Target'],p['Simulation']
        result=next(output)
        if p['Run']=='stalled' and 156<sim<180:
            assert result['chosen'] is None
        if p['Phase']=='paused':
            block=[]
            last=p
        if tick-last['Tick']>=500:
            block.append(((tick+last['Tick'])/2,(sim-last['Simulation'])/(tick-last['Tick'])))
            last=p
        rate=result['rate']
        if not rate or result['chosen'] is None or tick<=p['Start'] or tick>=goal or sampled==tick:
            continue
        sampled=tick
        remaining=goal-tick
        avg=remaining*sim/(tick-p['Start'])
        plain=avg
        if len(block)>=3:
            slope,intercept=stat.linear_regression(*zip(*block))
            plain=max(0,remaining*(intercept+slope*(tick+remaining/2)))
        samples.append((p['Active'],tick/goal,[remaining/rate,avg,plain,result['chosen']]))
    end=next(p['Active'] for p in points if p['Tick']==p['Target'])
    return [(frac,end-now,pred) for now,frac,pred in samples if end>now]


def summary(rows):
    if not rows:
        return {'observations':0}
    out=dict(observations=len(rows))
    for i,method in enumerate(METHODS):
        err=[(pred[i]-actual,actual) for _,actual,pred in rows]
        out[method]=dict(mae=round(stat.mean(abs(v) for v,_ in err),3),
            bias=round(stat.mean(v for v,_ in err),3),medae=round(stat.median(abs(v) for v,_ in err),3),
            mape=round(stat.mean(abs(v)/t for v,t in err)*100,2),medape=round(stat.median(abs(v)/t for v,t in err)*100,2))
    return out


def recorded(args):
    groups={}
    if args.read_timing:
        with args.read_timing.open(encoding='utf-8',newline='') as f:
            for row in csv.DictReader(f):
                point={k:(v if k in ('Run','Phase') else json.loads(v) if v else None) for k,v in row.items()}
                groups.setdefault(point['Run'],[]).append(dict(point,Synthetic=False))
    result=list(groups.values())+[historical(p,0 if p.suffix.lower()=='.zip' else 1000) for p in args.files]
    if args.save_timing and result:
        with args.save_timing.open('w',encoding='utf-8',newline='') as f:
            out=csv.DictWriter(f,[k for k in result[0][0] if k!='Synthetic'],extrasaction='ignore',lineterminator='\n')
            out.writeheader()
            for group in result:
                out.writerows(group)
    return result


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output',type=Path)
    parser.add_argument('files',type=Path,nargs='*')
    parser.add_argument('--save-timing',type=Path)
    parser.add_argument('--read-timing',type=Path)
    args=parser.parse_args()
    runs=[synthetic(k) for k in ('steady','slower','faster','jump','recovery','unstable','stalled','short','saves','pause','parallel')]
    runs.extend(recorded(args))
    assert len({r[0]['Run'] for r in runs})==len(runs)
    forecasts=forecast(runs)
    reports={}
    history=[]
    for run in runs:
        data=scores(run,forecasts)
        if not run[0]['Synthetic']:
            history.extend(data)
        reports[run[0]['Run']]={'all':summary(data),**{str(n):summary([x for x in data if n/4<=x[0]<(n+1)/4]) for n in range(4)}}
    reports['recorded']={'all':summary(history),**{str(n):summary([x for x in history if n/4<=x[0]<(n+1)/4]) for n in range(4)}}
    save(args.output,reports)
    for k,v in reports.items():
        print(k,v['all']['observations'],[v['all'].get(m,{}).get('mae') for m in METHODS])

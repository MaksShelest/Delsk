"""Сопоставление стоимости Runner и фаз алгоритма по паспорту каждого запуска."""
import argparse
from pathlib import Path
from portfolio import read, rows
from proof import save


def costs(path):
    d=path/'run'
    info=read(path/'cost.json')
    s=read(d/'summary.json')
    r=read(d/'run-progress.json')
    assert s['status']=='succeeded' and info['exit']==0 and r['tick']==s['tick']
    n=r['tick']-r['startTick']
    diag=read(d/'economy-diagnostics.json')
    windows=[w for w in diag['industrial']['windows'] if w['startTick']>=r['startTick']]
    assert sum(w['endTick']-w['startTick'] for w in windows)==n

    def total(k):
        return sum(a[k] for w in windows for a in w['actors'].values())

    def elapsed(key):
        return round(r['phases'].get(key,{}).get('milliseconds',0)/1000,3)

    routes=sum(e['type']=='RouteCompleted' and e['tick']>r['startTick'] for e in rows(d/'events.jsonl'))
    data=dict(world=path.name,revision=info['revision'],workers=r['workerLimit'],start=r['startTick'],
        end=r['tick'],cpu=info['cpu'],wall=info['seconds'],simulation=round(r['simulationSeconds'],3),
        tps=round(n/r['simulationSeconds'],3),export=round(r['exportSeconds'],3),
        peakMiB=round(info['rssKiB']/1024,2),gcPause=round(r['gc']['pauseMs']/1000,3),
        units=total('outputUnits'),work=total('advancedTicks'),line=total('lineTicks'),
        plants=len({x['enterprise'] for x in windows[-1]['production'].values()}),
        completedRoutes=routes,
        calls=r['phases']['v2-operations']['calls'],state=s['stateHash'],controller=s['controllerStateHash'])
    for k in ('core-step','observations','policy-and-feedback','v2-strategy','v2-operations',
              'decision-journal','economy-observation','history-record'):
        data[k]=elapsed(k)
    return data


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('csv',type=Path)
    p.add_argument('sources',nargs='+',type=Path)
    args=p.parse_args()
    save(args.csv,(costs(path) for path in args.sources))

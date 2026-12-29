"""E6.18. Новый мир или продолжение из согласованной точки восстановления."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent/'e6-10'))
import bench


def plan(a):
    spec = json.loads((HERE.parent/'e6-16/lab.json').read_bytes())
    name={'21':'1.21','22':'1.22','23':'1.23 · отраслевые циклы','23-income70':'1.23 · бюджет 70%',
          '23-city':'1.23 · малая смена'}.get(a.economy,a.economy)
    title=f'E6.18.1 · {a.policy} · {name} · ×{a.speed:g} · seed {a.seed} · {a.ticks} тиков'
    spec.update(id='e6-18-'+a.out.name.lower(), title=title,
                seeds=[a.seed], ordinaryNpcCount=a.owners-1, ticks=a.ticks,
                economy='real-economy-v1-'+a.economy, movementSpeedMultiplier=a.speed,
                decisionJournal=a.journal, cityTrial=a.city)
    if a.interval:
        spec['checkpointInterval'] = a.interval
    else:
        spec.pop('checkpointInterval')
    actors = [str(n+1) for n in range(a.owners)]
    spec.update(generations=dict.fromkeys(actors,a.policy), marketStyles=dict.fromkeys(actors,'standard'))
    return spec


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('out',type=Path)
    p.add_argument('--seed',type=int,default=42)
    p.add_argument('--owners',type=int,choices=[3,*range(4,12)],default=11)
    p.add_argument('--ticks',type=int,default=10000)
    p.add_argument('--interval',type=int,default=0)
    p.add_argument('--load',type=Path)
    p.add_argument('--dll',type=Path,default=Path('src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'))
    p.add_argument('--policy',choices=['V18','V19','V20'],default='V18')
    p.add_argument('--economy',default='21')
    p.add_argument('--speed',type=float,default=1)
    p.add_argument('--host-profile',choices=['true','false'],default='false')
    p.add_argument('--fixed',action='store_true')
    p.add_argument('--journal',choices=['strategic','off'],default='off')
    p.add_argument('--plan',type=Path,help='Только создать план лаборатории')
    p.add_argument('--revision',default=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip())
    a=p.parse_args()
    if a.economy not in ('21','22') and not a.economy.startswith('23'):
        p.error('Нужен профиль исследования 1.21–1.23')
    a.one_profile=True
    a.profile='real-v1-'+a.economy
    a.city=dict(migration=not a.fixed, extraShelf=True, flexibleRotation=True, startingCart=True)
    a.mode, a.legacy, a.stage = 'fast',False,None
    a.extra=['--decision-journal',a.journal]
    if a.plan:
        if a.load:
            p.error('План лаборатории описывает только новый мир')
        bench.save(a.plan,plan(a))
        return
    bench.play(a)


if __name__=='__main__':
    main()

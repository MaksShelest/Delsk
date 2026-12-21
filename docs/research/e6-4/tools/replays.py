"""Сверка контрольного мира предыдущей версии и двух повторов текущего кода."""
import sys
import hashlib
from pathlib import Path
from run import DOC, read, save, PLAN


def stamp(path):
    s=read(path/'summary.json')
    p=read(path/'run-progress.json')
    assert s['status']=='succeeded' and s['tick']==p['tick']
    files=['scenario.json','resolved-settings.json','economy-profile.json','opening.json',
           'commands.jsonl','events.jsonl','ledger.jsonl']
    return dict(ticks=p['tick'],state=s['stateHash'],controller=s['controllerStateHash'],
                sha256={k:hashlib.sha256((path/k).read_bytes()).hexdigest() for k in files},
                speed=p['ticksPerSecond'],cpu=p['cpuSeconds'],active=p['activeSeconds'])


if __name__=='__main__':
    root=Path(sys.argv[1])
    controls={'replay8':root/'D42/run','legacy7':Path(sys.argv[2])}
    result={}
    for key,source in controls.items():
        a,b=stamp(source),stamp(root/key/'run')
        for field in ('ticks','state','controller','sha256'):
            assert a[field]==b[field],(key,field)
        result[key]=dict(reference='TQ' if key=='legacy7' else 'D42',original=a,repeat=b,build=read(root/key/'cost.json'))
    runs=read(DOC/'data/runs.json')
    ticks={k:read(root/k/'run/summary.json')['tick'] for k in ['smoke',*runs,*controls]}
    ticks['labPair']=read(DOC/'data/parallel.json')['ticks']
    assert max(ticks.values())<=PLAN['perRunLimit'] and sum(ticks.values())<=PLAN['limit']
    result['smoke']=dict(sample=stamp(root/'smoke/run'),build=read(root/'smoke/cost.json'))
    save(DOC/'data/replays.json',dict(result,ticks=ticks,total=sum(ticks.values())))

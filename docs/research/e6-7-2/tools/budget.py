"""Проверка фактических границ первичных и дополнительных запусков."""
from pathlib import Path
import sys
from enterprise import DOC,run

root=Path(sys.argv[1]).resolve()
worlds=run.read(DOC/'data/runs.json')['worlds']
main=sum(x['ticks'] for x in worlds.values())
pilot=root/'pilot-H42'
cost=run.read(pilot/'cost.json')
tested=run.read(pilot/'run/summary.json')
assert tested['status']=='succeeded' and tested['tick']==cost['ticks']==6000
data=dict(pilot=dict(cost=cost,state=tested['stateHash'],reason='Revised shelf rotation, lot and margin after pilot'),
          comparisons=main,shortChecks={})
for folder in [root/'resume-H42',root.parent/'archive',*sorted(root.glob('minus-H*'))]:
    n=run.read(folder/'cost.json')['ticks']
    if folder.name=='archive':
        assert run.read(DOC/'data/archives.json')['final']['tick']==n
    else:
        p=run.read(folder/'run/run-progress.json')
        assert p['status']=='completed' and p['tick']-p['startTick']==n
    data['shortChecks'][folder.name]=n
data['total']=main+cost['ticks']+sum(data['shortChecks'].values())
assert data['total']==120000 and len(worlds)==18 and max(x['ticks'] for x in worlds.values())==6000
run.save(DOC/'data/budget.json',data)

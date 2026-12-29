"""Сверка простоя по первой недостающей позиции и видимой причине из IndustrialMeasurements."""
from collections import Counter
import csv
import json
from pathlib import Path
import sys

DATA=Path(__file__).parent/'data'


def observe(world,path):
    stats=json.loads(path.read_bytes())
    windows=stats['industrial']['windows']
    end=stats['tick']
    assert end>=20000 and end%10000==0
    periods=[(t,t+10000,0) for t in range(0,end,10000)]
    periods.append((0,end,0))
    periods.extend((t,end,i) for t in (0,end-10000) for i in range(1,12))
    for start,last,actor in periods:
        use=Counter()
        items=Counter()
        reasons=Counter()
        for w in windows:
            if w['startTick']<start or w['endTick']>last:
                continue
            for key,x in w['actors'].items():
                if actor and int(key)!=actor:
                    continue
                items.update(x['missingItems'])
                reasons.update(x['idleCauses'])
                use.update({k:x[k] for k in ('lineTicks','advancedTicks','outputUnits','workPoints',
                    'starvedTicks','starvedWithStock','starvedNoTruck')})
                use['noInputs']+=x['idleReasons'].get('NoInputs',0)
        assert use['lineTicks']==use['advancedTicks']+sum(reasons.values())
        assert sum(items.values())==use['starvedTicks']
        yield dict(world=world,start=start,end=last,actor=actor,**use,**{
            k:reasons[k]for k in ('InputUnavailable','OwnerOccupied','OwnerHarvesting','InputsElsewhere',
                'MachineFull','CarrierMissing','CarrierBlocked','AwaitingPickup','InputInTransit','NoStaff',
                'NoOutputSpace','UserPaused','ConstructionInProgress')},
            **{k:items[k] for k in ('flour','grain','wood','plank','steel','stone','gravel','milk')},
            main=' '.join(k+'='+str(n)for k,n in items.most_common(5)))


if __name__=='__main__':
    rows=[r for w in map(Path,sys.argv[1:]) for r in observe(w.name,w/'run/economy-diagnostics.json')]
    with (DATA/'shortage.csv').open('w',newline='') as f:
        out=csv.DictWriter(f,list(rows[0]),lineterminator='\n')
        out.writeheader()
        out.writerows(rows)

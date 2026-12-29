"""Местные единицы на запрошенные жителями, с хлебом и без него."""
from collections import Counter
import csv
import json
from pathlib import Path
import sys

DATA=Path(__file__).parent/'data'


def intervals(folder):
    run=folder/'run'
    stats=json.loads((run/'economy-diagnostics.json').read_bytes())
    summary=json.loads((run/'summary.json').read_bytes())
    assert stats['stateHash']==summary['stateHash'] and summary['status']=='succeeded'
    end=stats['tick']
    snapshots={s['tick']:s['city']['data']['consumers']['totals'] for s in stats['community']
               if s['tick']>0 and s['tick']%10000==0}
    assert sorted(snapshots)==list(range(10000,end+1,10000))
    for start,last in [(0,end),*((t,t+10000) for t in range(0,end,10000))]:
        for all_goods in (True,False):
            gross=Counter()
            local=Counter()
            for sign,t in ((-1,start),(1,last)):
                for r in snapshots.get(t,[]):
                    if not all_goods and r['item']=='bread':
                        continue
                    local[r['item']]+=sign*r['localUnits']
                    gross.update({k:sign*r[k] for k in ('demand','localUnits','importUnits','noMoney','noStock','tooDear')})
            assert gross['localUnits']==local.total()
            yield dict(world=folder.name,start=start,end=last,bread=int(all_goods),**gross,
                       pct=round(local.total()*100/gross['demand'],3),items=sum(q>0 for q in local.values()),
                       served=' '.join(f'{item}={n}' for item,n in local.most_common() if n))


if __name__=='__main__':
    rows=[r for p in sys.argv[1:] for r in intervals(Path(p))]
    if (DATA/'coverage.csv').exists():
        old=list(csv.DictReader((DATA/'coverage.csv').open()))
        rows=[r for r in old if r['world'] not in {x['world'] for x in rows}]+rows
    rows.sort(key=lambda r: (r['world'],int(r['start']),-int(r['end']),-int(r['bread'])))
    with (DATA/'coverage.csv').open('w',newline='') as f:
        out=csv.DictWriter(f,list(rows[0]),lineterminator='\n')
        out.writeheader()
        out.writerows(rows)

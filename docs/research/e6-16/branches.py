"""Два диагностических продолжения. Контроль I идёт по общей ленте N42."""
import csv
import json
from pathlib import Path
import sys
from coverage16 import intervals, DATA
from screen import screen


def save(name,rows):
    rows=list(rows)
    with (DATA/(name+'.csv')).open('w',newline='') as f:
        writer=csv.DictWriter(f,list(rows[0]),lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def interval(path):
    start,end=30000,40000
    before,after=screen(path,[start,end])
    stats=json.loads((path/'run/economy-diagnostics.json').read_bytes())
    city=[r for r in intervals(path) if r['start']==start and r['end']==end]
    assert len(city)==2
    milk=sum(int(x.split('=')[1]) for x in city[0]['served'].split() if x.startswith('milk='))
    x=[r for w in stats['industrial']['windows'][start//1000:end//1000] for r in w['actors'].values()]
    def total(k):
        return sum(row[k] for row in x)
    return dict(world=path.name,start=start,end=end,
                **{k:round(after[k]-before[k],2) for k in ('paid','b2b','income','net','imports','output','trips','kits')},
                travel=round(total('ownerTravelTicks')/1100,3),
                load=round(total('advancedTicks')*100/total('lineTicks'),3),
                local=city[0]['pct'],withoutBread=city[1]['pct'],milk=milk)


if __name__=='__main__':
    root=Path(sys.argv[1])
    save('retail-start',screen(root/'I0',[8000,16000,20000]))
    save('extended101',screen(root/'extended',[20000,30000]))
    save('retail',(interval(root/w) for w in ('N42','I')))

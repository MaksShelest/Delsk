"""Повторный расчёт по полным лентам Runner. В Git остаются сводки."""
from collections import defaultdict
from activity16 import facts
from pathlib import Path
import sys

HERE=Path(__file__).resolve().parent
PAST=HERE.parent/'e6-15'
sys.path.insert(0,str(PAST))
import compare_city as prior
from compare_city import controls, by_owner, performance, supply, measured, key, freight, lots, collect
from compare_city import derive, read, save, load
from dispatch import crosscheck
from strategy import review, direct
from shortage import observe
from indicators import supplement, imports

DATA=HERE/'data'
WORLDS=('N42','N100','N101')


def extract(root,w):
    folder=root/w
    path=root/'tables'/w
    derive(folder,profile='real-economy-v1-21',pace=4,policy='entrepreneur-v18-development')
    prior.details(root,w)
    if w=='N42':
        save(path,'ledger',[dict(start=t,kind=c,reason=k,coins=n/100)
                           for (t,c,k),n in sorted(collect(folder).items())])
    rows=defaultdict(list)
    for name,row in (*review(folder),*crosscheck(folder)):
        rows[name].append(row)
    for name,record in facts(folder):
        rows[name].append(record)
    for name,records in rows.items():
        save(path,name,records)
    save(path,'small',direct(folder))
    save(path,'shortage',observe(w,folder/'run/economy-diagnostics.json'))
    summary=read(folder/'run/summary.json')
    print(w,summary['tick'],summary['stateHash'])


def matched_entries(rows):
    # При повторной попытке старый план больше не объясняет ввод корпуса.
    # Диагностика E6.14 ищет первое открытие после решения для каждого плана.
    attempts=list(rows)
    latest={}
    for row in sorted(attempts,key=lambda r:int(r['plan'])):
        if not row['plant']:
            continue
        key=row['world'],row['plant']
        if key in latest:
            old=latest[key]
            assert (old['actor'],old['sector'])==(row['actor'],row['sector'])
            for name in ('commissioned','plant','load','output'):
                old[name]=''
        latest[key]=row
    return attempts


def combine(root):
    def extend(name,records):
        save(DATA,name,[*load(PAST/'data',name),*records])
    def rows(name,worlds=WORLDS):
        for w in worlds:
            p=root/'tables'/w
            if (p/(name+'.csv')).exists():
                yield from load(p,name)
    w='N42'
    counts=[{k:v if k in ('world','state') else int(v) for k,v in row.items() if v!=''}
            for row in rows('freight-observed')]
    assert len(counts)==2*len(WORLDS)
    validated={key(x):x for x in counts}
    for t in (0,60000):
        m=controls.metrics(root,w,t,70000)
        ar=list(by_owner(root,w,t))
        assert len(ar)==11
        for metric in ('paid','operating','b2b','investment'):
            assert abs(controls.total(ar,metric)-m[metric])<.01
        assert validated[w,t,70000]['importMoney']==round(m['business']*100)
        print(t,m)
    extend('windows',[controls.metrics(root,w,0,70000),
           *(controls.metrics(root,w,t,t+10000) for t in range(0,70000,10000))])
    extend('owners',(r for t in (0,60000) for r in by_owner(root,w,t)))
    extend('productivity',performance(root,w,validated))
    extend('transport',map(freight,counts))
    extend('orders',(lots(r,ch) for r in counts for ch in ('import','wholesale')))
    keys=load(PAST/'data','stability')[0].keys()
    extend('stability',({k:m[k] for k in keys} for m in
                        (controls.metrics(root,x,0,20000) for x in WORLDS)))
    for table in ('maintenance','boxes','small'):
        extend(table,rows(table))
    population,speed=supplement(w,root/'tables'/w)
    extend('population',population)
    extend('performance',speed)
    extend('supply',supply(root,w))
    save(DATA,'structure',imports(DATA))
    for table in ('facilities','vehicle-usage','builds','runs','speed','ledger','decisions','discounts',
                  'projects','evaluations','routes','fleet','capital','sites','periods','shortage',
                  'organisation','signals','dispatch','kits','recovery','technology','flows','portfolio','products'):
        save(DATA,table,rows(table))
    save(DATA,'entries',matched_entries(rows('entries')))
    save(DATA,'b2b-by-pair',rows('b2b-by-pair'))


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    for task in sys.argv[2:] or (*WORLDS,'combine'):
        if task=='combine':
            combine(root)
        elif task in WORLDS:
            expected=70000 if task=='N42' else 20000
            assert read(root/task/'run/summary.json')['tick']==expected
            extract(root,task)
        else:
            raise ValueError(task)

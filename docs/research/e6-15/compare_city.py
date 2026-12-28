"""Сводка с прежними определениями. Контрольные строки E6.14 не пересчитываем."""
from collections import defaultdict
from pathlib import Path
import sys

HERE=Path(__file__).resolve().parent
OLD=HERE.parent/'e6-14'
sys.path.insert(0,str(OLD))
from results import controls, by_owner, performance, supply, measured, key, freight, lots
sys.path.insert(0,str(OLD))
from derive import derive, read, save, load
from diagnose import inspect
from ledger import collect
from maintenance import service

DATA=HERE/'data'
WORLDS=('M42','M100','M101')


def extract(root,world):
    folder=root/world
    summary=read(folder/'run/summary.json')
    assert summary['status']=='succeeded' and summary['tick']==(70000 if world=='M42' else 20000)
    derive(folder,profile='real-economy-v1-20',pace=4,policy='entrepreneur-v17-stable')
    details(root,world)


def details(root,world):
    folder=root/world
    rows=defaultdict(list)
    inspect(folder,rows)
    out=root/'tables'/world
    for name,records in rows.items():
        if records:
            save(out,name,records)
    save(out,'freight-observed',measured(folder,world))
    save(out,'maintenance',service(folder))
    if world=='M42':
        save(out,'ledger',[dict(start=t,kind=c,reason=k,coins=n/100)
                           for (t,c,k),n in sorted(collect(folder).items())])


def combine(root):
    def extend(name,records):
        save(DATA,name,[*load(OLD/'data',name),*records])
    def rows(name):
        for w in WORLDS:
            p=root/'tables'/w
            if (p/(name+'.csv')).exists():
                yield from load(p,name)
    w='M42'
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
        f=validated[w,t,70000]
        assert f['importMoney']==round(m['business']*100)
        print(t,m)
    extend('windows',[controls.metrics(root,w,0,70000),
           *(controls.metrics(root,w,t,t+10000) for t in range(0,70000,10000))])
    extend('owners',(r for t in (0,60000) for r in by_owner(root,w,t)))
    extend('assets',controls.actors(root,w))
    extend('productivity',performance(root,w,validated))
    extend('supply',supply(root,w))
    extend('transport',map(freight,counts))
    extend('orders',(lots(r,ch) for r in counts for ch in ('import','wholesale')))
    keys=load(OLD/'data','stability')[0].keys()
    extend('stability',({k:m[k] for k in keys} for m in
                        (controls.metrics(root,x,0,20000) for x in WORLDS)))
    extend('maintenance',rows('maintenance'))
    for table in ('freight-observed','facilities','vehicle-usage','builds','runs','speed','ledger',
                  'decisions','discounts','projects','evaluations','routes','fleet','capital','entries','sites',
                  'products','portfolio','b2b-by-pair','periods'):
        records=list(rows(table))
        if records:
            save(DATA,table,records)


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    for task in sys.argv[2:] or (*WORLDS,'combine'):
        if task=='combine':
            combine(root)
        elif task in WORLDS:
            extract(root,task)
        else:
            raise ValueError(task)

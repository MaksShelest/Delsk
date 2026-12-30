"""Проверка изолированного изменения решений из сохранения Trade на тике 80 тыс."""
import argparse
from collections import Counter
import csv
from pathlib import Path
import json
from itertools import zip_longest
from measure import HERE,collect,dump,bench,CAPEX,GRANTS
from receipts import Receipts, KINDS


def read(file):
    return json.loads(file.read_bytes())


def before(source,trial,kind):
    key='submittedAtTick' if kind=='commands' else 'tick'
    with (source/'run'/(kind+'.jsonl')).open('rb') as a, (trial/'run'/(kind+'.jsonl')).open('rb') as b:
        for i,(l,r) in enumerate(zip_longest(a,b)):
            if l!=r:
                t=min(json.loads(x)[key] for x in (l,r) if x)
                assert t>=80000 if key!='tick' else t>80000
                if kind=='commands':
                    for x in (l,r):
                        if x:
                            command=json.loads(x)['command']
                            print(t,command['actorId'],command['action']['kind'],command['action']['itemId'])
                return {kind+'EqualRows':i,kind+'DifferenceAt':t}
    raise ValueError('Совпали все записи '+kind)


def tail(path,start):
    # Пропускаем только целые строки до начала нужного периода.
    with path.open('rb') as f:
        key=b'"tick":'+str(start).encode()+b','
        for line in f:
            if key in line and json.loads(line)['tick']==start:
                break
        else:
            raise ValueError('Нет отметки начала '+str(path))
        for line in f:
            row=json.loads(line)
            if row['tick']>92000:
                break
            if row['tick']>start:
                yield row


def extract(folder,label):
    run=folder/'run'
    state=read(run/'final-state.json')
    diag=read(run/'economy-diagnostics.json')
    channels=Receipts(state,read(run/'scenario.json'))
    owners={p['accountId']['value'] for p in state['participants']}
    data={80000:Counter(),90000:Counter()}
    streaks={80000:Counter(),90000:Counter()}
    for x in tail(run/'events.jsonl',80000):
        t,k,shop,item,q=(x[key] for key in ('tick','type','entityId','itemId','quantity'))
        c=data[80000 if t<=90000 else 90000]
        channel=channels.event(x)
        if channel in KINDS[:5]:
            c['sold']+=q
            c['paid']+=x['amountMinor']
            if channel=='b2b':
                c['b2b']+=q
        if channel in KINDS[5:]:
            c['imported']+=q
        if k=='DurablePurchase':
            c['durable']+=q
        if k not in ('ShelfChanged','ShelfSale'):
            continue
        if k=='ShelfChanged':
            c['changes']+=1
            streaks[80000 if t<=90000 else 90000][shop,item]+=1
            c['maxWithoutSale']=max(c['maxWithoutSale'],streaks[80000 if t<=90000 else 90000][shop,item])
        else:
            streaks[80000 if t<=90000 else 90000][shop,item]=0
            c['shelfUnits']+=q
            c['shelfMinor']+=x['amountMinor']
        if shop==5 and item=='window':
            field='windowChanges' if k=='ShelfChanged' else 'windowUnits'
            c[field]+=1 if k=='ShelfChanged' else q
            if k=='ShelfSale':
                c['windowMinor']+=x['amountMinor']
            if 88473<=t<=88850:
                c['observed'+field]+=1 if k=='ShelfChanged' else q
    for x in tail(run/'ledger.jsonl',80000):
        rule=x['reason'].split(':')[0]
        if rule in GRANTS:
            continue
        c=data[80000 if x['tick']<=90000 else 90000]
        if x['creditAccount']['value'] in owners:
            c['op']+=x['amountMinor']
        if x['debitAccount']['value'] in owners:
            if rule in CAPEX:
                c['capex']+=x['amountMinor']
            else:
                c['op']-=x['amountMinor']
    for w in diag['industrial']['windows']:
        t=w['startTick']
        if not 80000<=t<92000:
            continue
        c=data[80000 if t<90000 else 90000]
        for actor in w['actors'].values():
            for field in ('lineTicks','advancedTicks','ownerTravelTicks','outputUnits'):
                c[field]+=actor[field]
    for start,c in data.items():
        end=90000 if start==80000 else 92000
        out=dict(case=label,start=start,end=end)
        fields='changes maxWithoutSale shelfUnits shelfMinor windowChanges windowUnits windowMinor observedwindowChanges observedwindowUnits durable sold b2b imported outputUnits advancedTicks lineTicks ownerTravelTicks'.split()
        out.update({k:c[k] for k in fields})
        out.update(paid=c['paid']/100,op=c['op']/100,capex=c['capex']/100,net=(c['op']-c['capex'])/100)
        yield out


def main(control,probe,directory,variant):
    if not __debug__:
        raise ValueError('Запустите без -O')
    a,b=(read(p/'cost.json') for p in (control,probe))
    assert a['exit']==b['exit']==0
    ch='Agents.Algorithmic.dll'
    assert a['dlls'][ch]!=b['dlls'][ch] and a['dlls']|{ch:b['dlls'][ch]}==b['dlls']
    args=b['command']
    assert Path(args[args.index('--load')+1]).resolve()==(control/'recovery.json').resolve()
    p=read(probe/'run/run-progress.json')
    assert (p['startTick'],p['tick'],p['status'])==(80000,92000,'completed')
    assert read(control/'run/scenario.json')==read(probe/'run/scenario.json')
    proof={'source':bench.sha(control/'recovery.json'),'patch':bench.sha(HERE/(variant+'.patch'))}
    for k in ('commands','events','ledger'):
        proof.update(before(control,probe,k))
    baseline=list(extract(control,'trade42'))
    trial=list(extract(probe,variant))
    assert baseline[0]['observedwindowChanges']==71 and baseline[0]['observedwindowUnits']==0
    result=collect(probe)
    for group,reference in [(baseline,None),(trial,result)]:
        def rows(table):
            if reference:
                return reference[table]
            with (HERE/'data'/(table+'.csv')).open(encoding='utf-8') as stream:
                return [r for r in csv.DictReader(stream) if r['world']=='trade42']
        for d in group if reference else group[:1]:
            for table,correspondence in [('windows',dict(op='op',capex='capex',net='net',paid='paid',b2b='units',
                                                      advancedTicks='work',lineTicks='line',outputUnits='output')),
                                         ('receipts',dict(sold='sold',imported='imported',durable='durable'))]:
                r,=[r for r in rows(table) if int(r['start'])==d['start'] and int(r['end'])==d['end']]
                for key,field in correspondence.items():
                    assert float(r[field])==d[key],(key,r[field],d[key])
    for row in baseline+trial:
        print(row)
    directory.mkdir(exist_ok=True,parents=True)
    stem='shelf' if variant=='shelves' else variant
    dump(directory/(stem+'-fork.csv'),baseline+trial)
    dump(directory/(stem+'-proof.csv'),[result['runs'][0]|{'world':variant}|proof])


if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('control',type=Path)
    p.add_argument('probe',type=Path)
    p.add_argument('--out',type=Path,default=HERE/'data')
    p.add_argument('--variant',choices=['shelves','relist'],default='shelves')
    a=p.parse_args()
    main(a.control,a.probe,a.out,a.variant)

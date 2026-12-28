"""Подтверждённые в журнале варианты перевозок и видимость спроса на запчасти."""
from collections import Counter, defaultdict
from pathlib import Path
import csv
import json
import sys

DATA=Path(__file__).parent/'data'


def write(name,rows):
    rows=list(rows)
    with (DATA/(name+'.csv')).open('w',newline='') as f:
        out=csv.DictWriter(f,list(rows[0]),lineterminator='\n')
        out.writeheader()
        out.writerows(rows)


def review(path):
    counts=defaultdict(Counter)
    rates=defaultdict(Counter)
    people=defaultdict(set)
    groups=defaultdict(list)
    with (path/'run/decision-journal.jsonl').open('rb') as f:
        for buf in f:
            if b'"action":"Entry' not in buf:
                continue
            row=json.loads(buf)
            y=row['data']
            actor=row['actor']
            tick=row['firstTick']
            weight=row['repeats']
            v=y.get('details',{})
            if y['action']=='EntryReview' and y['item']=='spare':
                key=(actor,y['reason'])
                x=rates[key]
                demand=v.get('demand',0)
                x['reviews']+=weight
                x['nonzero']+=weight*(demand>0)
                x['selected']+=weight*(y['status']=='selected')
                x['total']+=weight*demand
                if x['maximum']<demand or not x['first']:
                    x['best']=tick
                    x['maximum']=demand
                    x['funds']=v.get('funds',v.get('startedWith',0))
                x['first']=x['first'] or tick
                x['last']=row['lastTick']
            if y['action']!='EntryTransport':
                continue
            plan=v['plan']
            assert plan['reason']==y['reason']
            groups[actor,tick,y['item'],v['site']].append((plan,v['free'],weight))
    for (actor,tick,item,site),choices in groups.items():
        owner_busy=any(p['mode']=='Owner' and p['reason']=='OwnerCapacity' for p,_,_ in choices)
        for p,free,weight in choices:
            key=('spare' if item=='spare' else 'other',p['mode'],p['reason'])
            x=counts[key]
            people[key].add(actor)
            x['reviews']+=weight
            x['busy']+=weight*owner_busy
            x['first']=x['first'] or tick
            x['last']=tick
            if p['reason']=='Feasible':
                assert p['owner']<=free and p['duration']<=1000 and p['net']>0
            if not x['example'] or x['net']<p['net']:
                x['example']=tick
                x['actor']=actor
                x['free']=free
                x['item']=item
                for field in ('capital','working','owner','crew','payroll','running','duration','setup','net'):
                    x[field]=p[field]
    for (actor,reason),x in sorted(rates.items()):
        yield 'signals',dict(world=path.name,actor=actor,reason=reason,first=x['first'],last=x['last'],
            reviews=x['reviews'],selected=x['selected'],positive=x['nonzero'],maxDemand=x['maximum'],
            avgDemand=round(x['total']/x['reviews'],3),example=x['best'],funds=x['funds']/100)
    for k,x in sorted(counts.items()):
        group,mode,reason=k
        yield 'organisation',dict(world=path.name,group=group,mode=mode,reason=reason,reviews=x['reviews'],
            actors=len(people[k]),ownerBusy=x['busy'],first=x['first'],last=x['last'],example=x['example'],
            actor=x['actor'],item=x['item'],capital=x['capital']/100,working=x['working']/100,
            startup=x['setup'],free=x['free'],owner=x['owner'],crew=x['crew'],duration=x['duration'],
            wages=x['payroll']/100,running=x['running']/100,net=x['net']/100)


def direct(path):
    """Небольшие прямые поставки одного товара тому же владельцу за короткий срок."""
    end=json.loads((path/'run/summary.json').read_bytes())['tick']
    counters=defaultdict(Counter)
    seen={}
    with (path/'run/events.jsonl').open('rb') as f:
        for buf in f:
            if b'"type":"LogisticsTripCompleted"' not in buf:
                continue
            y=json.loads(buf)
            t=y['tick']
            item=y['itemId']
            q=y['quantity']
            key=(y['actorId']['value'],item)
            previous=seen.get(key)
            seen[key]=(t,q)
            for start in [0,end-10000]:
                if t<=start:
                    continue
                x=counters[start,item]
                x['n']+=1
                x['small']+=int(q<=2)
                if q<=2 and previous and previous[0]>start and previous[1]<=2:
                    x['repeat']+=int(t-previous[0]<=100)
                    x['fast']+=int(t-previous[0]<=50)
    for (start,item),x in sorted(counters.items()):
        yield dict(world=path.name,start=start,item=item,trips=x['n'],small=x['small'],
                   again50=x['fast'],again100=x['repeat'])


if __name__=='__main__':
    rows=defaultdict(list)
    for path in map(Path,sys.argv[1:]):
        if path.name.startswith('M'):
            for table,record in review(path):
                rows[table].append(record)
        if path.name.endswith('42'):
            rows['small'].extend(direct(path))
    if (DATA/'transport.csv').exists():
        with (DATA/'transport.csv').open() as f:
            for row in csv.DictReader(f):
                selected=[r for r in rows['small'] if r['world']==row['world'] and r['start']==int(row['start'])]
                if selected:
                    n=sum(r['trips'] for r in selected)
                    assert n==int(row['direct'])
                    assert round(100*sum(r['small'] for r in selected)/n,3)==float(row['smallPct'])
    for table,records in rows.items():
        write(table,records)

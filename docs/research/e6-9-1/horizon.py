"""Соседние равные интервалы до и после ввода на 50 000. События цеха и деньги владельца."""
from collections import Counter, defaultdict
from pathlib import Path
import sys
from measure import CAPEX, GRANTS, SALE, DOC, records, read, write


def compare(folder):
    run=folder/'run'
    end=read(run/'final-state.json')
    owners={r['accountId']['value']:r['id']['value'] for r in end['participants']}
    plants={w['id']:p['id']['value'] for p in end['enterprises'] for w in p['workshops']}
    costs=defaultdict(list)
    for r in records(run/'ledger.jsonl'):
        if r['reason'] in GRANTS:continue
        for sign,key in [(-1,'debitAccount'),(1,'creditAccount')]:
            actor=owners.get(r[key]['value'])
            if actor is None:continue
            costs[actor].append((r['tick'],sign*r['amountMinor'],sign<0 and r['reason'] in CAPEX))
    payments=defaultdict(list)
    completed=defaultdict(list)
    batches={}
    projects=[]
    for r in records(run/'events.jsonl'):
        event=r['type']
        actor=(r.get('actorId') or {}).get('value')
        t,x,i=r['tick'],r['itemId'],r['entityId']
        if event=='WorkshopBatchStarted':
            shop=int(r['reasonCode'])
            batches[i]=plants.get(shop,shop)
        elif event=='ProductionCompleted':
            completed[actor].append((t,batches.pop(i),x,r['quantity']))
        elif event in SALE:
            payments[actor].append((t,x,r['quantity'],r['amountMinor']))
        elif event in ('BuildingUpgraded','WorkshopModernizationCompleted') and i in plants.values():
            n=int(r['reasonCode']) if event=='BuildingUpgraded' else r['quantity']
            projects.append((actor,t,i,event,n))
    result=[]
    for actor,t,plant,event,n in projects:
        length=min(6000,t-1,end['tick']-t+1)
        if length<=0:continue
        for phase,start in [('before',t-length),('after',t)]:
            stop=start+length
            made=Counter()
            other=Counter()
            paid=Counter()
            receipts=Counter()
            for at,line,x,q in completed[actor]:
                if start<=at<stop:
                    (made if line==plant else other)[x]+=q
            for at,x,q,m in payments[actor]:
                if start<=at<stop:
                    paid[x]+=q
                    receipts[x]+=m
            flows=[(amount,capital) for at,amount,capital in costs[actor] if start<=at<stop]
            total=dict(world=folder.name,actor=actor,plant=plant,tick=t,project=event,levelOrVersion=n,
                phase=phase,start=start,through=stop-1,length=length,
                operating=sum(v for v,capital in flows if not capital)/100,net=sum(v for v,_ in flows)/100)
            result.append(dict(**total,item='*',units=sum(made.values()),elsewhere=sum(other.values()),
                ownerPaid=sum(paid.values()),ownerRevenue=sum(receipts.values())/100))
            for x in sorted(set(made)|set(other)|set(paid)):
                result.append(dict(**{k:v for k,v in total.items() if k not in ('operating','net')},
                    item=x,units=made[x],elsewhere=other[x],ownerPaid=paid[x],ownerRevenue=receipts[x]/100))
    assert any(r['levelOrVersion']==5 for r in result)
    write(DOC/'data/intervals.csv',result)


if __name__=='__main__':compare(Path(sys.argv[1])/'long/I-101-50000-fast')

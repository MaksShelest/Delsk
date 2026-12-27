"""Первые 10 000 тиков. Выпуск хлеба, оплата жителями и изменения в командах закупки."""
import argparse
from collections import Counter, defaultdict
from pathlib import Path
from portfolio import rows
from proof import save


def first_period(world, folder):
    summary=Counter()
    plant=defaultdict(Counter)
    for x in rows(folder/'events.jsonl'):
        if x['tick']>10000:
            break
        item=x['itemId']
        if item not in ('bread','flour','grain'):
            continue
        actor=(x.get('actorId') or {}).get('value')
        channel=x['type']
        if channel=='ConsumerImport' and item=='bread':
            summary.update(residentImport=x['quantity'],residentImportMinor=x['amountMinor'])
        if not actor:
            continue
        n=x['quantity']
        if channel=='ProductionCompleted' and item in ('bread','flour'):
            plant[actor][item]+=n
        elif channel=='ImportPurchased' and item in ('grain','flour'):
            plant[actor]['imported'+item.title()]+=n
        elif channel=='ResidentPurchase' and item=='bread':
            plant[actor].update(sold=n,residentMinor=x['amountMinor'])
    for actor,stock in sorted(plant.items()):
        summary.update(stock)
        yield dict(world=world,actor=actor,**stock)
    yield dict(world=world,actor='all',**summary)


def differences(a,b,folders):
    commands=[rows(folders[w]/'commands.jsonl') for w in (a,b)]
    first=False
    for i,(l,r) in enumerate(zip(*commands)):
        if l==r:
            continue

        def fields(x):
            op=x['command']['action']
            return dict(tick=x['submittedAtTick'],actor=x['authenticatedActor']['value'],
                        command=x['command']['commandId'],kind=op['kind'],item=op['itemId'],
                        units=op['quantity'],limitMinor=op['maximumPriceMinor'])

        x,y=fields(l),fields(r)
        choice=any(x[k]!=y[k] for k in ('tick','actor','kind','item','units'))
        if not first or choice:
            for w,s in [(a,x),(b,y)]:
                yield dict(pair=a+'-'+b,world=w,position=i+1,first=not first,differentAction=choice,**s)
        first=True
        if choice:
            break


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('out',type=Path)
    p.add_argument('sources',nargs='+')
    args=p.parse_args()
    args.out.mkdir(exist_ok=True,parents=True)
    folders={}
    for path in args.sources:
        key,_,f=path.rpartition('=')
        folders[key or Path(f).name]=Path(f)/'run'
    save(args.out/'bread.csv',(r for w,d in folders.items() for r in first_period(w,d)))
    pairs=[('E101','F101'),('F101','G101'),('G101','I101'),('G100','I100'),('G42','I42')]
    save(args.out/'first-change.csv',(r for a,b in pairs if a in folders and b in folders
                                      for r in differences(a,b,folders)))

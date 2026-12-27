"""Доказательства применения механизмов в полном мире H42. Денежные поля в сотых долях."""
from collections import Counter, defaultdict
from pathlib import Path
import sys
from compact import read, rows, save


def measure(world,dest):
    state=read(world/'run/final-state.json')
    shops={b['id']['value']:b['ownerId']['value'] for b in state['buildings'] if b['kind']=='Shop'}
    levels=dict.fromkeys(shops,1)
    sales=defaultdict(Counter)
    changes=defaultdict(list)
    details=[]
    listings=defaultdict(set)
    capacity=defaultdict(Counter)
    peak=Counter()
    for e in rows(world/'run/events.jsonl'):
        a=(e.get('actorId') or {}).get('value')
        t,kind,s,i=e['tick'],e['type'],e['entityId'],e['itemId']
        if s in shops and kind=='BuildingUpgraded':
            levels[s]=int(e['reasonCode'])
            changes[a].append(t)
            details.append(dict(actor=a,tick=t,kind=kind,shop=s,level=levels[s],priceMinor=e['amountMinor'],
                                command=e['commandId'],items=sorted(listings[s])))
        if s in shops and kind=='ShelfChanged':
            current=listings[s]
            if e['reasonCode']=='Open':
                current.add(i)
            else:
                current.discard(i)
            assert len(current)<=(6 if levels[s]==4 else levels[s]+1)
            if len(current)>peak[a]:
                peak[a]=len(current)
                details.append(dict(actor=a,tick=t,kind='NewMaximum',shop=s,level=levels[s],
                                    command=e['commandId'],items=sorted(current)))
        if kind in ('ResidentPurchase','DurablePurchase','InstitutionPurchase','MunicipalFood','ShelfSale') and a:
            # ShelfSale не складывается с другими каналами. Её ряд служит для проверки покупок у полки.
            key=a,i,kind,len(changes[a])
            box=sales[key]
            box['units']+=e['quantity']
            box['minor']+=e['amountMinor']
            box['last']=t
            box.setdefault('first',t)
            if s in shops and len(listings[s])>2:
                box['threeUnits']+=e['quantity']
                box['threeMinor']+=e['amountMinor']
    save(dest,'shop-events',details)
    save(dest,'receipts',(dict(actor=a,item=i,channel=k,upgrades=n,**v)
        for (a,i,k,n),v in sorted(sales.items())))
    examples=[]
    for r in rows(world/'run/decision-journal.jsonl'):
        d=r['data']
        act=d['action']
        if act=='UpgradeShop' or (act=='ShopReview' and d['reason']=='Feasible'):
            examples.append(r)
        if act=='Capacity':
            k=(r['actor'],d['plant'],d['item'],d['reason'])
            b=capacity[k]
            b['observations']+=r['repeats']
            b.setdefault('first',r['firstTick'])
            b['last']=r['lastTick']
            b['example']=d['details']
    save(dest,'shop-decisions',examples)
    save(dest,'capacity',(dict(actor=a,plant=p,item=i,reason=r,**v) for (a,p,i,r),v in sorted(capacity.items())))
    for a in changes:
        if not changes[a]:
            continue
        print('upgrade',a,changes[a],peak[a],[(k[1],v['units'],v['minor'],v['threeUnits']) for k,v in sales.items()
              if k[0]==a and k[3] and k[2] in ('ResidentPurchase','DurablePurchase')])
    print('holdings',[(x['itemId'],x.get('produced',0),x.get('finalUse',0),x.get('exported',0))
                       for x in state['flows'] if x['itemId'] in ('furniture','pastry')])


if __name__=='__main__':
    measure(Path(sys.argv[1]),Path(sys.argv[2]))

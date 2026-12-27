"""Сравнение одинаковых окон, включая расходы по незавершённым проектам."""
from pathlib import Path
from collections import Counter, defaultdict
import sys
from report import emit, read, rows, save
from study import SALES, GRANTS, CAPEX, IMPORT

PEERS=(6,9,10)
START=40000
ADV={'motor','chip','board','controller','electronics','spare','machine','gear','engine'}


def measure(data,out):
    d=data/'run'
    state=read(d/'final-state.json')
    diag=read(d/'economy-diagnostics.json')
    summary=read(d/'summary.json')
    assert summary['status']=='succeeded' and diag['stateHash']==summary['stateHash']
    assert read(d/'run-progress.json')['startTick']==START
    if data.name=='ordinary':
        assert summary['stateHash']=='27c0a7fb88ee04a6736647e77bef38fae787f97dacdb3a1a0d127978b7d740e4'
    ids={p['accountId']['value']:p['id']['value'] for p in state['participants']}
    series={(stop,who):Counter() for stop in (45000,50000) for who in (0,*PEERS)}
    for entry in rows(d/'ledger.jsonl'):
        t=entry['tick']
        if not START<t<=50000: continue
        kind=entry['reason'].split(':')[0]
        amount=entry['amountMinor']
        source=ids.get(entry['debitAccount']['value'])
        target=ids.get(entry['creditAccount']['value'])
        for (stop,who),box in series.items():
            if t>stop: continue
            if kind in SALES and target and (not who or target==who):
                box[SALES[kind]]+=amount
                box['paid']+=amount
            if kind in IMPORT and (not who or source==who):
                box['imports']+=amount
            for actor,factor in ((source,-1),(target,1)):
                if not actor or who and actor!=who or kind in GRANTS: continue
                if factor<0 and kind in CAPEX: box['investment']+=amount
                else: box['operating']+=amount*factor
    buildings={x['id']['value']:x for x in state['buildings']}
    changes=[]
    sales=defaultdict(Counter)
    routes={}
    pauses=[]
    owner={}
    usage=defaultdict(Counter)
    for x in rows(d/'events.jsonl'):
        a=(x.get('actorId') or {}).get('value')
        t,kind,i,item=x['tick'],x['type'],x['entityId'],x.get('itemId')
        if kind=='RouteConfigured':
            routes[i]=x['quantity']
            owner[routes[i]]=a
        if data.name=='ordinary' and i in routes and kind in ('RouteConfigured','HaulClosed','RouteCancelled','RouteReview'):
            v=routes[i]
            usage[v][kind]+=1
            if kind in ('HaulClosed','RouteCancelled'):
                pauses.append(dict(actor=a,vehicle=v,tick=t,kind=kind,route=i,volume=x['quantity'],paid=x['amountMinor']))
        if not START<t<=50000 or a not in PEERS: continue
        if kind in ('ParcelPurchased','BuildingConstructed','BuildingUpgraded','WorkshopOutfitted','LogisticsPurchased','SupplyPolicySet','VehiclePurchased','VehicleAssigned'):
            changes.append(dict(world=data.name,actor=a,tick=t,kind=kind,id=i,sector=buildings.get(i,{}).get('typeId'),
                                amount=x['amountMinor']/100,reason=x.get('reasonCode')))
        if item and kind in ('ProductionCompleted','ShelfSale','CapitalSaleSettled','ImportPurchased'):
            sales[a,item][kind]+=x['quantity']
            if kind in ('ShelfSale','CapitalSaleSettled'): sales[a,item]['amountMinor']+=x['amountMinor']
    if data.name=='ordinary':
        save(out,'closures',pauses)
        save(out,'routes',(dict(vehicle=v,actor=owner[v],**c) for v,c in sorted(usage.items())))
    for inv in state['inventories']:
        a=inv['ownerId']['value']
        if a in PEERS:
            for lot in inv['stock']+(inv.get('overflow') or []):
                sales[a,lot['itemId']]['remainingAtEnd']+=lot['quantity']
    save(out,'projects',changes)
    save(out,'sales',(dict(world=data.name,actor=a,item=i,end=state['tick'],**v)
        for (a,i),v in sorted(sales.items()) if i in ADV or i in ('milk','bread','cheese','pastry','lubricant','plastic')))
    results=[]
    for (stop,a),box in series.items():
        stats=[v for w in diag['industrial']['windows'] if START<w['endTick']<=stop
               for actor,v in w['actors'].items() if not a or int(actor)==a]
        def total(k): return sum(x[k] for x in stats)
        box['after']=box['operating']-box['investment']
        results.append(dict(world=data.name,actor=a,start=START,end=stop,
            **{k:box[k]/100 for k in ('paid','resident','municipal','b2b','export','tech',
                                      'imports','operating','investment','after')},
            load=round(total('advancedTicks')*100/max(1,total('lineTicks')),3),
            starved=total('starvedTicks'),travel=total('ownerTravelTicks'),free=total('ownerIdleTicks'),
            hash=summary['stateHash']))
    save(out,'forks',results)
    save(out,'output',(dict(world=data.name,actor=v['actor'],plant=v['enterprise'],sector=buildings[v['enterprise']]['typeId'],
        start=w['startTick'],units=v['output'],batches=v['batches'],work=v['advanced'],ticks=v['lineTicks'],
        stops=v['stops'],labor=v['laborMinor'],energy=v['energyMinor'])
        for w in diag['industrial']['windows'] if START<w['endTick']<=50000
        for v in w['production'].values() if v['actor'] in PEERS))
    emit(out)


if __name__=='__main__':
    measure(*map(Path,sys.argv[1:]))

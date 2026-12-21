"""Совпадения по поставщикам в пределах окна. Причинный эффект не идентифицирован."""
from collections import Counter, defaultdict
from pathlib import Path
import json
import sys
from measure_series import DATA, table, run


def exposure(folder):
    root=folder/'run'
    windows=run.read(root/'economy-diagnostics.json')['industrial']['windows']
    contracts=run.read(root/'final-state.json')['deliveryContracts']
    by_order=defaultdict(Counter)
    activity=defaultdict(list)
    with (root/'events.jsonl').open() as stream:
        for e in map(json.loads,stream):
            if e['type']=='DeliveryPacked':
                by_order[e['entityId']]['parcels']+=1
            if (e['type']=='CommandRejected' and e['reasonCode']=='NoPath' or
                e['type'] in ('MovementStarted','CapitalSaleRequested','CapitalSaleSettled','HarvestCompleted')):
                activity[e['actorId']['value']].append((e['tick'],e['type']))
    totals=Counter()
    for c in contracts:
        seller=c['supplier']['value']
        start=c['createdTick']
        end=c['closedTick'] or 6000
        at=next(w for w in windows if w['startTick']<start<=w['endTick'])['actors'][str(seller)]
        counts=Counter(k for t,k in activity[seller] if start<=t<=end)
        packets=by_order[c['id']]['parcels']
        delivered=c['deliveredQuantity']
        conflict=delivered>0 and at['missingItems'].get(c['itemId'],0)>0
        totals.update(orders=1, withPayment=int(c['paidMinor']>0),sameMissing=int(conflict),
                      exposedUnits=delivered if conflict else 0, withMovement=int(counts['MovementStarted']>0),
                      withSale=int(counts['CapitalSaleSettled']>0), withNoPath=int(counts['CommandRejected']>0),
                      failedWithNoPath=int(c['status']=='Expired' and counts['CommandRejected']>0),
                      multiplePacks=int(packets>1), packed=packets,
                      openTicks=end-start, expired=int(c['status']=='Expired'))
    return dict(run=folder.name,**totals)


if __name__=='__main__':
    root=Path(sys.argv[1])
    keys=[x+str(seed) for x in 'BCEF' for seed in run.PLAN['seeds']]+['G73129']
    table(DATA/'exposure.csv',[exposure(root/k) for k in keys])

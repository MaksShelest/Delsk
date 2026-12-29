"""E6.17. python audit.py PATH/TO/N42 OUTPUT. Reads E6.16 CSV and original Runner streams."""
import collections
import csv
import gzip
import json
from pathlib import Path
import sys

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parents[2]/'scripts'))
from research_pickup import PickupAudit


class Run:
    def __init__(self,path):
        self.path=path/'run'

    def rows(self,name,contains=()):
        path=self.path/name
        with (path.open('rb') if path.exists() else gzip.open(str(path)+'.gz','rb')) as stream:
            for line in stream:
                if not contains or any(s in line for s in contains):
                    yield json.loads(line)


def data(name):
    with (HERE.parent/'e6-16/data'/(name+'.csv')).open(encoding='utf-8-sig') as file:
        return [r for r in csv.DictReader(file) if r.get('world')=='N42']


def audit(path,out):
    out.mkdir(parents=True,exist_ok=True)
    def table(name,rows):
        rows=list(rows)
        if not rows:
            return
        with (out/(name+'.csv')).open('w',encoding='utf-8',newline='') as file:
            csvfile=csv.DictWriter(file,list(dict.fromkeys(k for r in rows for k in r)),lineterminator='\n')
            csvfile.writeheader()
            csvfile.writerows(rows)

    world=Run(path)
    book=PickupAudit()
    filters=[b'Wholesale',b'GoodsCollected',b'ShopPurchase',b'KitSale',b'StockTransferred',
             b'DeliveryReceived',b'PurchaseCollected']
    late=collections.defaultdict(collections.Counter)
    previous={}
    for row in world.rows('events.jsonl',filters+[b'ImportPurchased',b'LogisticsTripCompleted',b'ProductionCompleted']):
        actor=(row.get('actorId') or {}).get('value')
        book.event(row,actor)
        tick=row['tick']
        if tick<=50000:
            continue
        start=50000 if tick<=60000 else 60000
        item=row.get('itemId')
        kind=row['type']
        q=row.get('quantity',0)
        if not item:
            continue
        x=late[start,item]
        if kind in ('ShopPurchase','WholesaleSale'):
            x.update(payments=1,units=q,b2bMinor=row['amountMinor'])
        elif kind=='ImportPurchased':
            x.update(imported=q,importMinor=row['amountMinor'])
        elif kind=='ProductionCompleted':
            x.update(produced=q)
        elif kind=='LogisticsTripCompleted':
            prior=previous.get((start,item,actor))
            more=prior and q<=2 and prior[1]<=2
            x.update(trips=1,small=int(q<=2),again100=int(bool(more and tick-prior[0]<=100)))
            previous[start,item,actor]=(tick,q)
    keys=('payments','units','b2bMinor','produced','imported','importMinor','trips','small','again100')
    table('late-market',[dict(start=t,item=k,**{field:v[field] for field in keys})
          for (t,k),v in sorted(late.items()) if v])
    shop=collections.defaultdict(collections.Counter)
    for row in world.rows('decision-journal.jsonl',[b'"action":"ShopReview"',b'Wholesale']):
        d=row['data']
        if d['action']=='ShopReview':
            shop[row['actor']][d['reason']]+=row.get('repeats',1)
        else:
            book.decision(row)
    table('shop-reviews',[dict(actor=k,**v) for k,v in sorted(shop.items())])
    book.report(world,table)
    # The old journal lacks the published bid. Do not invent a counteroffer.
    for w in book.orders.values():
        assert w['paidUnits']<=w['limit'] and w['paidUnits']*w['priceMinor']==w['paidMinor']
        assert 0<=w['waitingUnits']<=w['paidUnits']
    b2b=[book.flows[k] for k in ('shop','bilateral-pickup','open-wholesale')]
    assert sum(r['events'] for r in b2b)==4547 and sum(r['paidMinor'] for r in b2b)==5954029

    tech=data('technology')
    lines=[]
    for site in data('sites'):
        if site['sector'] not in ('electronics','machinery'):
            continue
        direct='prochip' if site['sector']=='electronics' else 'drive'
        observed=[r for r in tech if r['actor']==site['actor'] and r['item']==direct]
        groups={kind:sum(int(r['units']) for r in observed if r['channel']==kind) for kind in ('output','joint','single')}
        lines.append({k:site[k] for k in ('plant','actor','start','sector','load','noInputs','userPaused','assortment',
                     'paidByOwner')}|dict(item=direct,**groups))
    table('entrants',lines)
    trips=collections.Counter()
    for row in data('vehicle-usage'):
        trips.update(json.loads(row['reasons']))
    table('transport-reasons',[dict(reason=k,ticks=v) for k,v in trips.most_common()])
    table('late-supply',[r for r in data('supply') if int(r['start'])>=50000 and
                         r['item'] in ('steel','milk','coke','flour','plank','stone','gravel','spare','wood','grain')])
    table('late-trips',[r for r in data('small') if int(r['start'])>=50000])
    table('late-coverage',[r for r in data('coverage') if int(r['start'])>=50000])
    short=[r for r in data('shortage') if r['actor']=='0' and int(r['end'])-int(r['start'])==10000]
    table('shortage',[dict(start=k,**{field:sum(int(r[field]) for r in short if r['start']==k)
        for field in ('lineTicks','advancedTicks','noInputs','InputUnavailable','OwnerOccupied','OwnerHarvesting',
                      'InputsElsewhere','MachineFull','CarrierMissing','CarrierBlocked','AwaitingPickup',
                      'InputInTransit','NoStaff','NoOutputSpace','UserPaused','ConstructionInProgress')})
                      for k in sorted({r['start'] for r in short},key=int)])


if __name__=='__main__':
    audit(Path(sys.argv[1]),Path(sys.argv[2]))

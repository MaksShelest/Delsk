"""Баланс молочного направления. D10 и S11 — архивированные запуски из E6.7.11."""
from collections import Counter
import sys
from pathlib import Path
import json
from evidence import DATA,read,write

def diagnose(code,seed,folder):
    p=folder/'run'
    d=read(p/'economy-diagnostics.json')
    x=d['experiment']
    c=x['commerce']
    item=next(r for r in x['goods'] if r['itemId']=='cheese')
    assert item['error']==0
    makers={r['actor'] for r in x['production'] if r['item']=='cheese'}
    demand=next(r for r in d['community'][-1]['city']['data']['consumers']['totals'] if r['item']=='cheese')
    supply=[r for r in d['availability'] if r['item']=='milk' and r['actor'] in makers]
    windows=[r for w in d['industrial']['windows'] for a,r in w['actors'].items() if int(a) in makers]
    def total(k):return sum(r.get(k,0) for r in windows)
    causes=Counter()
    for r in windows:causes.update(r['idleCauses'])
    contracts={r['id']:r for r in read(p/'summary.json')['deliveryContracts']}
    events=Counter()
    prices=[]
    with (p/'events.jsonl').open('rb') as f:
        for raw in f:
            if not any(k in raw for k in (b'"milk"',b'"cheese"',b'Maintenance',b'NoPath')): continue
            e=json.loads(raw)
            a=(e['actorId'] or {}).get('value')
            k=e['type']
            if k=='DeliveryReceived':
                a=(contracts[e['entityId']].get('buyer') or {}).get('value')
            if a not in makers:continue
            if e['itemId']=='milk':events[k]+=e['quantity']
            if k=='ResidentPurchase' and e['itemId']=='cheese':
                prices.extend([e['amountMinor']/e['quantity']]*e['quantity'])
            if k=='MaintenanceDue':events['overdue']+=1
            if e['reasonCode']=='NoPath' and k=='CommandRejected':events['noPath']+=1
    assert len(prices)==demand['localUnits']
    return dict(arm=code,seed=seed,actors=sorted(makers),**item,
        local=len(prices),importResidents=demand['importUnits'],listedMin=min(prices,default=None),
        listedMax=max(prices,default=None),priceMean=round(sum(prices)/len(prices),2) if prices else None,
        tooDear=demand['localTooDear'],none=demand['noLocalStock'],noMoney=demand['noMoney'],
        milkManual=events['HarvestCompleted'],milkSoldByMakers=events['ResidentPurchase'],
        milkSellerDelivery=events['DeliveryReceived'],milkShopPurchase=events['ShopPurchase'],
        samples=len(supply),milkMissing=sum(r['input']<r['context']['required'] for r in supply),
        elsewhere=total('starvedWithStock'),starved=total('starvedTicks'),noTruck=total('starvedNoTruck'),
        active=total('advancedTicks'),observed=total('lineTicks'),travel=total('ownerTravelTicks'),
        harvesting=total('ownerHarvestTicks'),trips=total('trips'),idle=dict(causes),
        overdue=events['overdue'],noPath=events['noPath'],hash=d['stateHash'])

def recreate(root):
    # Первый профиль меняется только для вызова старого сценария C.
    import shutil
    from worlds import prepare
    sys.path.insert(0,str(DATA.parent.parent/'e6-7-9'))
    from matrix import measure
    root.mkdir(parents=True)
    prepare(root)
    for arm,name in [('D','real-v1-15-trade'),('S','real-v1-15-supply')]:
        profiles=root/arm/'profiles'
        profiles.mkdir(parents=True)
        shutil.copyfile(root/'profiles'/(name+'.json'),profiles/'real-v1-15.json')
        shutil.copyfile(root/'profiles/balance.b1.json',profiles/'balance.b1.json')
        for seed in (42,100,101):
            measure(root/arm,f'C-{seed}-6000-fast')

def main(previous,standard,final,dest=DATA):
    rows=[]
    for seed in (42,100,101):
        for arm in ('D','S'):
            folder=previous/arm/f'C-{seed}-6000-fast'
            row=diagnose(arm+('10' if arm=='D' else '11'),seed,folder)
            if arm=='S':
                assert row['hash']==read(standard/f'A-{seed}-6000-fast/run/summary.json')['stateHash']
            rows.append(row)
        for arm,source in [('B',standard),('E',final),('P',final)]:
            folder=source/f'{arm}-{seed}-6000-fast'
            if (folder/'run/summary.json').is_file():rows.append(diagnose(arm,seed,folder))
    dest.mkdir(exist_ok=True,parents=True)
    write(dest/'dairy.csv',rows)
    for k in dict.fromkeys(r['arm'] for r in rows):
        print(k,{a:sum(r[a] for r in rows if r['arm']==k) for a in
            ('produced','local','exported','stock','recipeInput','tooDear','milkManual','milkSoldByMakers',
             'milkSellerDelivery','milkShopPurchase','starved','overdue','noPath')})

if __name__=='__main__':
    if sys.argv[1]=='--recreate':recreate(Path(sys.argv[2]).resolve())
    else:main(*map(Path,sys.argv[1:]))

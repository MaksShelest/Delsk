"""Сверка приобретений с физической техникой и входами незапущенных цехов."""
import argparse
from collections import Counter, defaultdict
from pathlib import Path
from portfolio import read, rows
from proof import save


def measure(key,source):
    folder=source/'run'
    cfg=read(folder/'scenario.json')
    result=read(folder/'final-state.json')
    depots={s['id']['value']:s for s in result['inventories']}
    original={x['id']:x['itemId'] for x in cfg['equipmentTypes']}
    manufactured={x['id']['value']:x for x in result['equipment']}
    vehicles=defaultdict(set)
    bought={}
    placed=defaultdict(list)
    products=defaultdict(Counter)
    for e in rows(folder/'events.jsonl'):
        a=(e.get('actorId') or {}).get('value')
        t,m=e['tick'],e['entityId']
        if e['type']=='VehiclePurchased':
            vehicles[a].add(m)
        if e['type']=='EquipmentPurchased':
            assert m not in bought
            bought[m]=(t,a,e['reasonCode'])
        if e['type']=='EquipmentPlaced':
            placed[m].append((t,e['reasonCode']))
        if e['type']=='EquipmentCycleCompleted':
            products[m][e['itemId']]+=e['quantity']
    assert set(bought)==set(manufactured)
    for m,(t,a,spec) in bought.items():
        assert m in vehicles[a] and manufactured[m]['ownerId']['value']==a
        assert manufactured[m]['typeId']==spec
    data=defaultdict(list)

    def stock(x,item):
        return sum(lot['quantity']-lot['reserved'] for lot in x['stock'] if lot['itemId']==item)

    for x in result['participants']:
        a=x['id']['value']
        mines={m[0]:m[1] for m in manufactured.items() if m[1]['ownerId']['value']==a}
        types=Counter(m['typeId'] for m in mines.values())
        data['equipment-counts'].append(dict(world=key,actor=a,tick=result['tick'],
              bought=len(mines),vehicles=len(vehicles[a]),otherVehicles=len(vehicles[a])-len(mines),
              deployed=sum(m.get('deployed',False) for m in mines.values()),
              maxPerType=max(types.values(),default=0),types=' '.join(k+'='+str(n) for k,n in sorted(types.items()))))
        for ident,m in mines.items():
            item=m.get('resourceItem') or original[m['typeId']]
            store=depots[m['storageId']['value']]
            data['machines'].append(dict(world=key,actor=a,machine=ident,kind=m['typeId'],item=item,
                bought=bought[ident][0],placed=' '.join(f'{t}@{pos}' for t,pos in placed[ident]),
                level=m['level'],mode=m['mode'],reason=m['reasonCode'],cycles=m['completedCycles'],
                output=sum(products[ident].values()),store=m['storageId']['value'],freeUnits=stock(store,item),
                usedVolume=store['occupiedVolume'],capacity=store['capacity']))
        for p in result['enterprises']:
            if p['ownerId']['value']!=a or sum(c['completedBatches'] for c in p['workshops']):
                continue
            store=depots[p['inputId']['value']]
            data['no-batches'].append(dict(world=key,actor=a,plant=p['id']['value'],recipe=p['recipeId'],
                staff=p['staff'],reason=p['reasonCode'],enabled=p['enabled'],input=p['inputId']['value'],
                volume=store['occupiedVolume'],delegated=bool(p.get('delegation')),supply=len(p.get('supplyPlans',[]))))
    return data


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('out',type=Path)
    p.add_argument('worlds',nargs='+')
    args=p.parse_args()
    args.out.mkdir(exist_ok=True,parents=True)
    total=defaultdict(list)
    for spec in args.worlds:
        name,_,folder=spec.rpartition('=')
        for k,r in measure(name or Path(folder).name,Path(folder)).items():
            total[k].extend(r)
    for k,r in sorted(total.items()):
        save(args.out/(k+'.csv'),r)
        print(k,len(r))

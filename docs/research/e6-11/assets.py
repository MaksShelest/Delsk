"""Сверка приобретений с физической техникой и входами незапущенных цехов."""
import argparse
from collections import Counter, defaultdict
from pathlib import Path
from portfolio import read, rows
from proof import save


def recovery_orders(world,folder):
    """От выбранного контроллером способа вывоза до первой физической выгрузки."""
    orders={}
    for c in rows(folder/'commands.jsonl'):
        action=c['command']['action']
        plan=action.get('route')
        if action['kind']!='SetItinerary' or not plan:
            continue
        actor=c['authenticatedActor']['value']
        tick=c['submittedAtTick']
        orders[actor,tick]=dict(command=c['command']['commandId'],truck=action['vehicleId'],
            sources=' '.join(str(s['inventory']) for p in plan['stops'] for s in p['actions'] if s['load']),
            receiver=plan['stops'][-1]['actions'][0]['inventory'],name=plan['name'])
    selections=[]
    for row in rows(folder/'decision-journal.jsonl'):
        a=row['data']
        if a['status']!='selected' or a['reason'] not in ('ReleaseSource','CombinedSaving'):
            continue
        actor=row['actor']
        tick=row['firstTick']
        selections.append(dict(world=world,actor=actor,decision=row['id'],tick=tick,through=row['lastTick'],
            plant=a['plant'],item=a['item'],reason=a['reason'],**orders.get((actor,tick),{})))
    return selections


def unstarted(key,source):
    """Фиксируем доступные факты о простое без реконструкции намерений."""
    diag=read(source/'run/economy-diagnostics.json')
    windows=diag['industrial']['windows']
    history=defaultdict(list)
    for window in windows:
        for record in window['production'].values():
            history[record['enterprise']].append(record)
    for plant,items in history.items():
        if any(p['batches'] for p in items):
            continue
        def total(k):
            return sum(p[k] for p in items)
        for item in sorted({i for r in items for i in r['inputs']}):
            keys=('received','delivered','consumed','extracted','missingTicks','machineTicks','fullTicks',
                  'depletedTicks','routeTicks','tripTicks','unloadEvents')
            yield dict(world=key,actor=items[0]['actor'],plant=plant,item=item,
                ticks=total('lineTicks'),work=total('advanced'),people=total('peopleTicks'),
                noInputs=sum(p['stops'].get('NoInputs',0) for p in items),
                paused=sum(p['stops'].get('UserPaused',0) for p in items),
                **{k:sum(r['inputs'].get(item,{}).get(k,0) for r in items) for k in keys})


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
    choices=recovery_orders(key,folder) if key.startswith(('G','F')) else []
    by_command={x['command']:x for x in choices if 'command' in x}
    setup={(x['actor'],x['tick']+1,x['truck'],x['name']):x for x in choices if 'truck' in x}
    routes={}
    for e in rows(folder/'events.jsonl'):
        a=(e.get('actorId') or {}).get('value')
        t,m=e['tick'],e['entityId']
        if choices and e['type'] in ('CommandAccepted','CommandRejected') and e['commandId'] in by_command:
            by_command[e['commandId']]['validation']=e['type']
        if e['type']=='RouteConfigured':
            routes.pop((a,m),None)
            found=setup.get((a,t,e['quantity'],e['reasonCode']))
            if found:
                found.update(route=m,configured=t,loaded=0,delivered=0,cycles=0,wageMinor=0)
                routes[a,m]=found
        if routes and (a,m) in routes:
            entry=routes[a,m]
            if e['type']=='RouteCompleted':
                entry['cycles']+=1
            if e['type']=='RouteWages':
                entry['wageMinor']+=e['amountMinor']
            if e['itemId']==entry['item']:
                if e['type']=='RouteLoaded' and e['reasonCode'] in entry['sources'].split():
                    entry['loaded']+=e['quantity']
                if e['type']=='RouteUnloaded' and e['reasonCode']==str(entry['receiver']):
                    entry['delivered']+=e['quantity']
                    entry.setdefault('arrival',t)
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

    if choices:
        data['release-source']=choices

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
    if data.get('no-batches'):
        data['unstarted']=list(unstarted(key,source))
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

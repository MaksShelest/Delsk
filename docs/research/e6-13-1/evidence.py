"""Диагностика по неизменённым архивам E6.12–13 и новому миру."""
from collections import Counter, defaultdict
from pathlib import Path
from itertools import zip_longest
import json
import sys
import zipfile


def study(file, world, reference=None):
    raw=Path(file)
    archive=zipfile.ZipFile(raw) if raw.is_file() else None
    prefix=world if archive and world+'/run/summary.json' in archive.namelist() else raw.stem
    def source(name):
        return archive.open(prefix+'/run/'+name) if archive else (raw/'run'/name).open('rb')
    def read(name):
        with source(name+'.json') as f: return json.load(f)
    def rows(name, keys=None):
        with source(name+'.jsonl') as f:
            for line in f:
                if not keys or any(k in line for k in keys):
                    yield json.loads(line)

    d=read('economy-diagnostics')
    state=read('final-state')
    summary=read('summary')
    assert summary['status']=='succeeded' and summary['stateHash']==d['stateHash']
    assert state['tick']==d['tick']==70000
    assert sum(a['balanceMinor'] for a in state['accounts'])==state['initialMoneyMinor']+state['externalMoneyInMinor']-state['externalMoneyOutMinor']
    output={'world':world,'state':d['stateHash']}
    sites={b['id']['value']:b for b in state['buildings'] if b['kind']=='Production'}
    inventories={i['id']['value']:i for i in state['inventories']}
    stores={}
    for i,b in sites.items():
        stock=inventories[b['outputId']['value']]
        stores[i]=dict(actor=b['ownerId']['value'],sector=b['typeId'],volume=stock['occupiedVolume'],
                       capacity=stock['capacity'],reserved=stock['reservedCapacity'],
                       stock={s['itemId']:s['quantity'] for s in stock['stock']},space=0,late=0,recipes=Counter())
    inputs=defaultdict(Counter)
    for w in d['industrial']['windows']:
        for plant in w['production'].values():
            p=stores[plant['enterprise']]
            n=plant['stops'].get('NoOutputSpace',0)
            p['space']+=n
            if n:
                p.setdefault('firstWindow',plant['start'])
                p['recipes'].update(plant['cycles'])
                if plant['start']>=60000: p['late']+=n
            for item,record in plant['inputs'].items():
                if item=='flour':
                    for k in ('consumed','received','delivered','missingTicks'):
                        inputs[plant['actor']][k]+=record[k]
    output.update(plants=stores,flour=inputs)
    totals=[]
    for start in [0,60000]:
        haul=Counter()
        for v in d['transport']:
            if v['start']<start: continue
            for k in ('distance','empty','work','potential','emptyCapacityDistance','legs','departureVolume',
                      'departureCapacity','below10','below20','below50','cycles','payroll','urgentTrips','delivered'):
                haul[k]+=v[k]
            haul['emptyLegs']+=sum(v['reasons'].get(k,0) for k in ('Empty','FetchingEmpty','ReturningEmpty'))
        totals.append(dict(start=start,**haul))
    output['trucks']=totals
    output['shops']=[(b['ownerId']['value'],i['occupiedVolume'],i['capacity'],
                      {s['itemId']:s['quantity'] for s in i['stock']}) for b in state['buildings']
                     if b['kind']=='Shop' for i in [inventories[b['inputId']['value']]]]
    output['lines']=[(l['enterpriseId']['value'],l.get('vehicleId',0),l['reasonCode'],l['completedTrips'],
                      l['enabled'],l['inboundEnabled']) for l in state['logistics']]
    cars=defaultdict(Counter)
    machine=Counter()
    for v in d['transport']:
        stats=cars[v['actor']]
        for k in ('cycles','payroll','delivered','legs','departureVolume','empty','distance','awaitingSpace','driverShortage'):
            stats[k]+=v[k]
    output['cars']=cars
    out=defaultdict(Counter)
    for e in rows('events',[b'"LogisticsTripCompleted"',b'"ProductionCompleted"',b'"ImportPurchased"',b'"CapitalSaleSettled"',b'"MaintenanceUsed"']):
        a=(e.get('actorId') or {}).get('value')
        item=e.get('itemId')
        if e['type']=='MaintenanceUsed':
            machine[item]+=e['quantity']
            continue
        if a and item=='flour': inputs[a][e['type']]+=e['quantity']
        if e['type']=='LogisticsTripCompleted':
            box=out[item]
            box['trips']+=1
            box['units']+=e['quantity']
            box['small']+=int(e['quantity']<=2)
            box['spent']+=e['amountMinor']
    output['dispatch']=out
    output['maintenance']=machine
    output['owner']={k:v for k,v in d['ownerHaul'].items() if isinstance(v,int)}
    cost=Counter()
    for e in rows('ledger',[b'LogisticsWages',b'RoadPrincipal',b'VehiclePurchase',b'Wear',b'Repair',b'Service']):
        cost[e['reason'].split(':')[0]]+=e['amountMinor']
    output['ledger']=cost
    idle=Counter()
    reasons=defaultdict(Counter)
    choice=Counter()
    for row in rows('decision-journal',[b'"action":"Idle"',b'"action":"Sourcing"',b'"action":"PickupCost"',b'"status":"selected"']):
        info=row['data']
        a=row['actor']
        reason=info['reason']
        if info['action']=='Idle':
            idle[reason]+=row['repeats']
        if info['action']=='Sourcing' and info.get('item')=='flour':
            offer=info['details']
            reason=('both/' if offer.get('local') and offer.get('import') else 'single/')+reason
            choice[reason]+=row['repeats']
        if info.get('item')=='flour' and (info['action'] in ('Sourcing','PickupCost') or info['status']=='selected'):
            reasons[a][info['action']+'/'+reason]+=row['repeats']
    output.update(idle=idle,flourReviews=reasons,flourChoice=choice)
    if reference:
        other=Path(reference)
        with zipfile.ZipFile(other) as base, base.open(other.stem+'/run/commands.jsonl') as control,source('commands.jsonl') as records:
            for index,(line,otherline) in enumerate(zip_longest(records,control)):
                if line==otherline: continue
                if not line or not otherline:
                    output['divergence']=[index,'end']
                    break
                x,y=[json.loads(r)['command']['action'] for r in (line,otherline)]
                output['diff']={k:[x.get(k),y.get(k)] for k in x.keys()|y.keys() if x.get(k)!=y.get(k)}
                def fields(line):
                    row=json.loads(line)
                    a=row['command']['action']
                    return [row['submittedAtTick'],row['authenticatedActor']['value'],a['kind'],a['itemId'],a['quantity'],a['target']]
                output['divergence']=[index,fields(line),fields(otherline)]
                break
    if archive: archive.close()
    return output


if __name__=='__main__':
    data=study(*sys.argv[1:])
    for name,val in data.items():
        print('OBS',name,json.dumps(val,separators=(',',':'),ensure_ascii=False))

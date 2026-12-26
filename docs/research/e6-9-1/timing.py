"""Время рейса, закупка, продажа, техника и ограничения рынка по журналам Runner."""
import json,sys
from pathlib import Path
from statistics import median
from collections import Counter,defaultdict
from measure import read,write,records,DOC,rows


def detail(folder,times,orders,restrictions):
    p=folder/'run'
    config=read(p/'scenario.json')
    world=folder.name
    initial={b['ownerId']:b['typeId'] for b in config['buildings'] if b['typeId']!='shop'}
    sectors={r['actorId']:initial.get(r['actorId'],r['industryId']) for r in config['startingSpecializationRoster']}
    bag={i['id']['value']:i['inventoryId']['value'] for i in read(p/'final-state.json')['participants']}
    actorCaps={r['id']:r['inventoryCapacity'] for r in config['participants']}
    owners={r['command']['commandId']:r['command']['action']['destination']['value'] for r in records(p/'commands.jsonl')
            if r['command']['action']['kind']=='Transfer'}
    starts={}
    requests={}
    batches={}
    volumes=defaultdict(list)
    def take(a,kind,x,lo,hi,q):
        if a in sectors and hi>=lo:
            volumes[sectors[a],kind,x].append((hi-lo,q))
    for e in records(p/'events.jsonl'):
        k=e['type']
        i=e['entityId']
        a=(e.get('actorId') or {}).get('value',0)
        x=e['itemId']
        t=e['tick']
        q=e['quantity']
        if k in ('HarvestStarted','MovementStarted','TransferStarted','WorkshopBatchStarted'):
            starts[i]=t
            if k=='WorkshopBatchStarted':batches[i]=x
        if k=='HarvestCompleted' and i in starts:
            take(a,'manual',x,starts.pop(i),t,q)
        if k=='MovementArrived' and i in starts:
            take(a,'leg','',starts.pop(i),t,1)
        if k=='TransferCompleted' and i in starts and e['commandId'] in owners:
            take(a,'load' if owners[e['commandId']]==bag[a] else 'unload',x,starts.pop(i),t,q)
        if k=='ProductionCompleted' and i in starts and i in batches:
            take(a,'batch',batches.pop(i),starts.pop(i),t,q)
        if k=='CapitalSaleRequested':requests[a,x]=t
        if k=='CapitalSaleSettled' and (a,x) in requests:
            take(a,'terminal',x,requests.pop((a,x)),t,q)
        if k=='LogisticsCargoLoaded':starts[i]=t
        if k=='LogisticsTripCompleted' and i in starts:
            take(a,'loadedToReturn',x,starts.pop(i),t,q)
    for (sector,kind,x),values in volumes.items():
        times.append(dict(world=world,opening=sector,operation=kind,itemOrRecipe=x,
            capacity=next(actorCaps[a] for a in sectors if sectors[a]==sector),
            samples=len(values),medianTicks=median(t for t,q in values),
            medianUnits=median(q for t,q in values),totalUnits=sum(q for t,q in values),totalTicks=sum(t for t,q in values)))
    for order in read(p/'capital-demand.json')['orders']:
        d=order['definition']
        if d['itemId'] not in ('drive','prochip','motor','chip','controller','board','electronics','window','furniture'):continue
        orders.append(dict(world=world,item=d['itemId'],order=d['id'],start=order['createdTick'],
            end=order['expiresAtTick'],units=d['quantity'],rate=d['unitPriceMinor']/100,
            ceiling=d['quantity']*d['unitPriceMinor']/100,released=order.get('releasedQuantity',0)))
    d=read(p/'economy-diagnostics.json')
    for r in d['experiment']['misses']:restrictions.append(dict(world=world,**r))


if __name__=='__main__':
    root=Path(sys.argv[1])
    for name in sys.argv[2:]:
        data=[[],[],[]]
        for folder in sorted((root/name).glob('?-*-*-*')):
            if read(folder/'cost.json').get('exit')==0:
                print(folder.name,flush=True)
                detail(folder,*data)
        out=root/'evidence'/name
        out.mkdir(exist_ok=True,parents=True)
        for key,table in zip(('times','tenders','misses'),data):write(out/(key+'.csv'),table)

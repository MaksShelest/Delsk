"""E6.18. Решения первого окна и чувствительность к размещению 23 предприятий N42."""
import argparse
from collections import Counter, defaultdict, deque
import json
from heapq import heappop, heappush
from math import ceil
from pathlib import Path
from economics import Balance, HERE, history, table


def cell(p):
    return p['x'], p['z']


def parcel(scenario, at):
    layout = scenario['layout']
    return next(i+1 for i,lot in enumerate(layout['industrialLots']) if at in map(cell,lot['cells']))


def anchors(scenario):
    for i,lot in enumerate(scenario['layout']['industrialLots']):
        x,z = cell(lot['entry'])
        usable = [(u,v) for u,v in map(cell,lot['cells']) if abs(u-x)+abs(v-z)==1]
        assert len(usable)==1
        yield i+1,usable[0]


def decisions(folder, model):
    # Берём оценки C# из журнала, не восстанавливаем из будущих продаж.
    choices, selected, conflicts = [],{},Counter()
    for line in (folder/'decision-journal.jsonl').open(encoding='utf-8-sig'):
        if 'Location' not in line and 'ParcelOccupied' not in line:
            continue
        row=json.loads(line)
        actor, d = row['actor'], row['data']
        if d['reason']=='ParcelOccupied':
            conflicts[actor]+=row['repeats']
        if d['action']!='Location':
            continue
        data=d['details']
        if 'choices' in data:
            for rank,p in enumerate(data['choices'],1):
                at=cell(p['anchor'])
                options = dict(tick=row['firstTick'],actor=actor,reason=d['reason'],recipe=data['recipe'],
                               available=data['available'],shortlist=data['detailed'],weight=data['automationPercent'],
                               vehicle=data.get('model'),rank=rank,plot=p['plot'],lot=parcel(model.scenario,at),
                               x=at[0],z=at[1],cost=p['landMinor']/100,manual=p['manualTicks'],mixed=p['mixedTicks'],
                               freight=p['freightTicks'],fee=p['expenseMinor']/100,score=p['scoreMinor']/100,
                               sources=' '.join(f"{r['item']}={r['kind']}({r['position']['x']},{r['position']['z']})"
                                                for r in p['sources']),
                               sourceTrips=sum(r['trips'] for r in p['sources']),saleTrips=p['deliveries'],
                               saleX=p['sale']['x'],saleZ=p['sale']['z'],adopted=rank==1,atTick=row['firstTick'] if rank==1 else None,final=False)
                choices.append(options)
                if rank==1:
                    selected[actor,d['item']]=options
        else:
            p=next(x for x in reversed(choices) if x['actor']==actor and x['plot']==data['selected'])
            assert p['rank']==data['option']+1
            p['adopted']=True
            p['atTick']=row['firstTick']
            selected[actor,d['item']]=p
    sites={int(s['plant']):s for s in model.sites if int(s['start'])<=10000}
    for p in selected.values():
        p['final']=True
        matches=[s for s in sites.values() if (int(s['x']),int(s['z']))==(p['x'],p['z'])]
        assert len(matches)==1 and int(matches[0]['actor'])==p['actor']
    assert len(selected)==len(sites)==12
    for p in choices:
        yield p | dict(occupiedByActorTotal=conflicts[p['actor']])


class Routes:
    """Направленный поиск GridMap для пешего переноса без помех и остановок."""
    def __init__(self,scenario):
        self.map=scenario
        assert not any(t.get('walls') for t in scenario['buildingTypes'])
        self.blocked=set(map(cell,scenario['blockedCells']))
        self.road=set(map(cell,scenario['layout']['initialCityDirtCells']))
        self.cache={}
        self.scale=596700
        m=scenario['economy']['movement']
        assert m['version']==2
        self.edge={road:ceil(m['speedDivisor']*self.scale /
                    (m['speedMultiplier']*m['nominalSpeeds']['runningRoad' if road else 'runningOffroad']))
                   for road in (True,False)}

    def frontier(self,source):
        # World.cs. Порядок обхода при равных длинах существенен.
        q=deque([source])
        seen={source:(0,0,0)}
        while q:
            a=q.popleft()
            cells,road,units=seen[a]
            x,z=a
            for b in ((x+1,z),(x,z+1),(x-1,z),(x,z-1)):
                if (b in seen or b in self.blocked or not 0<=b[0]<self.map['mapWidth']
                        or not 0<=b[1]<self.map['mapHeight']):
                    continue
                surfaced=a in self.road and b in self.road
                seen[b]=(cells+1,road+int(surfaced),units+self.edge[surfaced])
                q.append(b)
        return seen

    def quickest(self,a,b):
        # Только контрфактическая длительность. Core продолжает выбирать
        # путь с минимумом клеток. Не применять к машинам или поворотам.
        q=[(0,a)]
        best={a:0}
        while q:
            elapsed,at=heappop(q)
            if at==b:
                return ceil(elapsed/self.scale)
            if elapsed!=best[at]:
                continue
            x,z=at
            for other in ((x+1,z),(x,z+1),(x-1,z),(x,z-1)):
                if (other in self.blocked or not 0<=other[0]<self.map['mapWidth']
                        or not 0<=other[1]<self.map['mapHeight']):
                    continue
                new=elapsed+self.edge[at in self.road and other in self.road]
                if new<best.get(other,10**18):
                    best[other]=new
                    heappush(q,(new,other))
        raise ValueError('Нет пути')

    def leg(self,a,b):
        if a not in self.cache:
            self.cache[a]=self.frontier(a)
        cells,road,units=self.cache[a][b]
        return cells,road,ceil(units/self.scale)

    def trip(self,a,b):
        return self.leg(a,b)[2]+self.leg(b,a)[2]


def locations(model,recorded):
    s=model.scenario
    stalls={x['ownerId']:cell(x['position']) for x in s['buildings'] if x['typeId']=='shop'}
    port=next(cell(x['entry']) for x in s['layout']['civicObjects'] if x['kind']=='terminal')
    plots=dict(anchors(s))
    assert len(plots)==46 and len(stalls)==11
    roads=Routes(s)
    cart=model.rules['enterpriseSupply']['cartCapacity']
    entries={p['plant']:p for p in history('entries') if p['plant']}
    owner=defaultdict(list)
    for site in sorted(model.sites,key=lambda x:int(x['start'])):
        actor=int(site['actor'])
        current=int(site['x']),int(site['z'])
        stall=stalls[actor]
        lot=parcel(s,current)
        assert current==plots[lot]
        first=owner[actor][0] if owner[actor] else None
        entry=entries.get(site['plant'])
        choice=next((x for x in recorded if (x['x'],x['z'])==current and x['final']),None)
        key=entry['recipe'] if entry else choice['recipe']
        recipe=model.recipes[key]
        item=recipe['outputItem']
        # Нормировка на 100 исходных циклов с полными тележками. Плечи закупки и
        # сбыта считаем раздельно, без выгоды от попутной загрузки и без разгрузки.
        def trips(k,n):
            return ceil(100*n/(cart//model.volume[k]))
        output=trips(item,recipe['outputQuantity'])
        inputs=sum(trips(x['itemId'],x['quantity']) for x in recipe['inputs'])
        base=recipe['inputs'][0]['itemId']
        nodes=[cell(n['position']) for n in s['resourceNodes'] if n['itemId']==base and n['rules']['public']]
        def compare(at):
            imported=inputs*roads.trip(at,port)
            native=min((roads.trip(at,n) for n in nodes),default=roads.trip(at,port))
            primary=trips(base,recipe['inputs'][0]['quantity'])
            return dict(retail=imported+output*roads.trip(at,stall), export=(inputs+output)*roads.trip(at,port),
                        local=imported+output*roads.trip(at,stall)+primary*(native-roads.trip(at,port)))
        scenarios={i:compare(at) for i,at in plots.items()}
        cases={}
        for name,val in scenarios[lot].items():
            best=min(scenarios,key=lambda i:(scenarios[i][name],i))
            cases[name]=val
            cases[name+'Lot']=best
            cases[name+'Saving']=val-scenarios[best][name]
        cells,rs,t=roads.leg(current,stall)
        pcells,pr,pt=roads.leg(current,port)
        yield dict(actor=actor,plant=site['plant'],start=site['start'],recipe=key,lot=lot,x=current[0],z=current[1],
                   available=len(plots),shopCells=cells,shopRoad=rs,shopTicks=t,shopReturn=roads.trip(current,stall),
                   portCells=pcells,portRoad=pr,portTicks=pt,portReturn=roads.trip(current,port),
                   quickShopReturn=2*roads.quickest(current,stall),quickPortReturn=2*roads.quickest(current,port),
                   firstPlantTrip=roads.trip(current,first) if first else None,raw=base,publicNodes=len(nodes),
                   nearestRawTrip=min((roads.trip(current,n) for n in nodes),default=None),
                   inTrips=inputs,outTrips=output,**cases)
        owner[actor].append(current)
        del plots[lot]


def appraisal(folder,model,sites):
    # Фиксируем одну действительно принятую смету до первой оплаты.
    with (folder/'decision-journal.jsonl').open(encoding='utf-8-sig') as source:
        event=next(json.loads(line) for line in source if '"id":37034,"actor":4,' in line)
    detail=event['data']['details']
    tech=detail['candidate']
    assert event['firstTick']==8567 and tech['product']=='prochip' and tech['quantity']==1
    s=model.scenario
    stalls={x['ownerId']:cell(x['position']) for x in s['buildings'] if x['typeId']=='shop'}
    port=next(cell(x['entry']) for x in s['layout']['civicObjects'] if x['kind']=='terminal')
    occupied={x['lot'] for x in sites if int(x['start'])<8567}
    home=next(x for x in sites if x['actor']==4)
    selected=next(x for x in sites if x['plant']=='12118')['lot']
    roads=Routes(s)
    r=model.recipes['make_prochip']
    rate=model.rules['handling']['personalVolumePerTick']
    goods={i['itemId']:i['quantity'] for i in r['inputs']} | {'prochip':1}
    sources={k:stalls.get(detail['suppliers'].get(k,0),port) for k in goods}
    assert all(v*model.volume[k]<=model.rules['enterpriseSupply']['cartCapacity'] for k,v in goods.items())
    handling=sum(2*(1+ceil(model.volume[k]*v/rate)) for k,v in goods.items())
    baseline=handling+len(goods)*2*home['portTicks']
    assert baseline==detail['travel']
    for i,at in anchors(s):
        if i in occupied and i!=home['lot']:
            continue
        category='forecast' if i==home['lot'] else 'built' if i==selected else 'alternative'
        estimate=baseline if category=='forecast' else handling+sum(roads.trip(at,to) for to in sources.values())
        # Смета самообслуживания. Замещённый доход пропорционален времени,
        # прочие цены, смета монтажа, конкуренция и инструменты неизменны.
        displaced=detail['displaced']*estimate//baseline
        net=(detail['standalone']-detail['tax']-tech['cost']-displaced)*45//100//detail['rival']
        ready=tech['ready']+estimate-baseline
        payback=ready+ceil(tech['capital']*model.market['period']/net) if net>0 else None
        if category=='forecast':
            assert tech['profit']==net and tech['payback']==payback
        yield dict(actor=4,tick=8567,case=category,lot=i,x=at[0],z=at[1],handling=handling,travel=estimate,
                   displaced=displaced/100,net=net/100,ready=ready,payback=payback)


if __name__=='__main__':
    arg=argparse.ArgumentParser(description=__doc__)
    arg.add_argument('scenario',type=Path,help='run/scenario.json контроля V18, 11 участников, seed 42, журнал решений')
    arg.add_argument('--out',type=Path,default=HERE/'model')
    args=arg.parse_args()
    args.out.mkdir(exist_ok=True,parents=True)
    model=Balance(args.scenario)
    recorded=list(decisions(args.scenario.parent,model))
    table(args.out,'location-reviews',recorded)
    sites=list(locations(model,recorded))
    table(args.out,'locations',sites)
    table(args.out,'appraisal',appraisal(args.scenario.parent,model,sites))

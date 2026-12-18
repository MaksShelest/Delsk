"""Дефицит одновременно с запасом и загрузкой рейса. Вход — M2 и отдельный повтор E6Flow."""
import csv
from collections import Counter, defaultdict
import json
from pathlib import Path
import statistics
import sys

home, target = Path(sys.argv[1])/'M2', Path(sys.argv[2])
target.mkdir(exist_ok=True,parents=True)
def read(file):
    return json.loads(file.read_text())
def rows(file):
    with file.open(encoding='utf-8') as f:
        for line in f: yield json.loads(line)
def table(file):
    with file.open(encoding='utf-8') as f: yield from csv.DictReader(f)
def export(name,data):
    with (target/name).open('w',newline='',encoding='utf-8') as f:
        w=csv.DictWriter(f,list(data[0]),lineterminator='\n')
        w.writeheader()
        w.writerows(data)

def productivity(n,r):
    full=r['requiredStaff']
    if n<r['minimumStaff']: return 0
    if n>=full: return 100
    if 5*n<=full: return max(1,50*n//full)
    if 5*n<=2*full: return 100*n//full-10
    if 5*n<=4*full: return 125*n//full-20
    return 100*n//full

run=home/'run'
verification=read(home/'repeat.json')
summary=read(run/'summary.json')
for k in ('stateHash','controllerStateHash'):
    assert verification[k]==summary[k]
config=read(run/'scenario.json')
recipes={r['id']:r for r in config['recipes']}
items={i['id']:i['unitVolume'] for i in config['items']}
adjust=Counter()
stages=defaultdict(list)
trips=[]
pending={}
positions={}
first=defaultdict(dict)
for e in rows(run/'events.jsonl'):
    t,k,entity,q=e['tick'],e['type'],e['entityId'],e['quantity']
    actor=(e.get('actorId') or {}).get('value',0)
    if k=='EmploymentChanged' and e['phase']==5: adjust[t,entity]+=q
    if not actor: continue
    a=first[actor]
    if k=='ProductionCompleted': stages[actor].append((t,q))
    if k in ('EquipmentPurchased','RecurringRoute','VehicleAssigned','HandcartPurchased'):
        a.setdefault(k,t)
    if k=='VehiclePurchased' and not e['itemId'].startswith('extractor'): a.setdefault('truck',t)
    if k=='RouteConfigured':
        pending[entity]=dict(actor=actor,route=entity,available=0,depart=0,loaded=0,firstDrop=0,lastDrop=0,volume=0)
    if entity not in pending: continue
    p=pending[entity]
    if k=='UrgentDispatch': p['available']=q
    elif k=='RouteDeparture' and p['depart']==0: p['depart']=t
    elif k=='RouteDeparture' and q>0: p['loaded']=t
    elif k=='RouteUnloaded':
        # Планы M2 снабжают только входы. Перегрузка одного цикла иногда даёт несколько событий.
        p['volume']+=q*items[e['itemId']]
        if not p['firstDrop']: p['firstDrop']=t
        p['lastDrop']=t
        a.setdefault('firstDrop',t)
    elif k=='RouteCompleted':
        assert p['volume']>0 and p['depart']<=p['loaded']<=p['firstDrop']<=t
        if q==3: a.setdefault('steady',t)
        trips.append(dict(**p,cycle=q,end=t))
        pending[entity]=dict(actor=actor,route=entity,available=0,depart=0,loaded=0,firstDrop=0,lastDrop=0,volume=0)

fields='''ticks enabled working potentialAtStaff lowCrew noRoom starved simultaneous stock positiveOrder
    priced positiveWithStock movable fullBin movableBatch ready pricedRouted pricedRoutedDriver moving withCargo
    ownerFree noRoute noRouteFree routedFree routedNoCargo routedBelowBatch routedSmallFree'''.split()
breakdown=defaultdict(Counter)
byWindow=defaultdict(Counter)
busy=defaultdict(dict)
before={}
distinct=defaultdict(Counter)
for x in table(home/'lines.csv'):
    t,actor,line=int(x['tick']),int(x['actor']),int(x['line'])
    r=recipes[x['recipe']]
    active=x['enabled']=='True'
    crew=int(x['staff'])-adjust[t,line]
    output=int(x['outputRoom'])>=0
    wasBusy=x['busy']=='True'
    busy[actor][t]=(wasBusy,x['carrying']=='True')
    n=int(x['need'])
    price=int(x['orderPrice'])>0
    priced=price and int(x['netBatch'])>0
    missing=int(x['stock'])<n and int(x['batch'])==0
    starved=x['reason'] in ('NoInputs','NoStaff') and missing
    stock=int(x['atMachine'])>0
    movable=int(x['stationary'])>0
    enough=int(x['stationary'])>=n-int(x['stock'])
    driver=int(x['driver'])>0
    route=bool(x['route'])
    moving=x['moved']=='True'
    low=crew<r['minimumStaff']
    sample=Counter(ticks=1,enabled=int(active),working=int(x['reason']=='Working'),
                   potentialAtStaff=productivity(crew,r) if active else 0,
                   lowCrew=int(active and low),noRoom=int(active and not output and int(x['batch'])==0))
    if starved:
        sample.update(starved=1, simultaneous=int(low), stock=int(stock),positiveOrder=int(price),priced=int(priced),
                      positiveWithStock=int(priced and stock))
        if active and priced and movable:
            sample.update(movable=1,fullBin=int(x['full']=='True'),movableBatch=int(enough),ready=int(enough and output and not low),
                          pricedRouted=int(route),pricedRoutedDriver=int(route and driver),
                          moving=int(route and moving),withCargo=int(int(x['cargo'])>0),ownerFree=int(not wasBusy),
                          noRoute=int(not route),noRouteFree=int(not route and not wasBusy),routedFree=int(route and not wasBusy),
                          routedNoCargo=int(route and int(x['cargo'])==0))
            effective=route and x['state'] not in ('NoDriver','NoMoney')
            if effective and int(x['cargo'])==0 and int(x['stock'])+int(x['atMachine'])<n:
                sample.update(routedBelowBatch=1,routedSmallFree=int(not wasBusy))
        key=(actor,x['recipe'],x['ingredient'],x['state'] or 'NoRoute',int(driver),int(moving),int(wasBusy))
        distinct[key].update(starved=1,withFreeUnits=int(stock),withFullBin=int(x['full']=='True'),
                            pricedMovable=int(active and priced and movable))
    breakdown[actor,line,x['recipe'],x['ingredient']].update(sample)
    byWindow[actor,'after' if 'RecurringRoute' in first[actor] and t>=first[actor]['RecurringRoute'] else 'before'].update(sample)
    if x['route'] and int(x['route']) in pending:
        before[int(x['route']),t]=(x['batch']!='0',int(x['stock']),int(x['need']),int(x['stationary']))
total=sum(breakdown.values(),Counter())
windows=read(run/'economy-diagnostics.json')['industrial']['windows']
def observed(k): return sum(a[k] for w in windows for a in w['actors'].values())
assert total['ticks']==observed('lineTicks') and total['starved']==observed('starvedTicks')
assert total['stock']==observed('starvedWithStock')
export('coincidence.csv',[dict(actor=a,line=b,recipe=r,item=i,**{k:c[k] for k in fields})
                           for (a,b,r,i),c in sorted(breakdown.items())])
export('route-phases.csv',[dict(actor=a,phase=p,**{k:c[k] for k in fields}) for (a,p),c in sorted(byWindow.items())])
export('joint-states.csv',[dict(actor=a,recipe=r,item=i,routeState=s,driver=d,cellChanged=m,busy=b,**c)
                           for (a,r,i,s,d,m,b),c in sorted(distinct.items())])
effects=[]
for actor,marks in sorted(first.items()):
    for stage,t in marks.items():
        span=min(500,t-min(busy[actor])+1,7000-t)
        if span<=0: continue
        for phase,start in [('before',t-span),('after',t)]:
            times=[busy[actor][j] for j in range(start+1,start+span+1)]
            effects.append(dict(actor=actor,stage=stage,tick=t,phase=phase,start=start,end=start+span,
                                busy=sum(x[0] for x in times),loaded=sum(x[1] for x in times),
                                output=sum(q for j,q in stages[actor] if start<j<=start+span)))
export('owner.csv',effects)
plans={r['id']:r for r in rows(home/'plans.jsonl')}
states=defaultdict(Counter)
track={}
for r in table(home/'routes.csv'):
    track[int(r['route']),int(r['tick'])]=(int(r['x']),int(r['z']))
    states[int(r['route'])][r['state']]+=1
records=[]
for route,plan in plans.items():
    finished=[r for r in trips if r['route']==route]
    if not finished: continue
    urgent=[r for r in finished if r['available']]
    for p in finished:
        wip,onHand,need,source=before[route,p['depart']-1]
        def distance(first,last):
            return sum(abs(a-b) for t in range(first,last+1) for a,b in zip(track[route,t],track[route,t-1]))
        p.update(toSource=distance(p['depart'],p['loaded']-1),toPlant=distance(p['loaded'],p['end']),wip=int(wip),onHand=onHand,need=need,source=source)
    def duration(leg): return sum(l[leg] for l in plan['legs']) if all(l[leg]!=None for l in plan['legs']) else None
    periods=[y['end']-x['end'] for x,y in zip(finished,finished[1:])]
    records.append(dict(actor=finished[0]['actor'],route=route,fromTick=plan['tick'],personal=duration('personal'),
                   truck=duration('truck'),capacity=plan['capacity'],rate=plan['rate'],**plan['plan']['dispatch'],
                   completed=len(finished),urgentCycles=len(urgent),urgentWithWip=sum(r['wip'] for r in urgent),
                   groupWait=states[route]['GroupingCargo'],stockWait=states[route]['AwaitingStock'],
                   traffic=states[route]['TrafficWaiting'],driverWait=states[route]['NoDriver'],
                   meanPeriod=round(statistics.mean(periods),3),medianPeriod=statistics.median(periods),
                   medianActive=statistics.median(r['end']-r['depart']+1 for r in finished),
                   medianEmptyLeg=statistics.median(r['loaded']-r['depart'] for r in finished),
                   medianLoadedLeg=statistics.median(r['firstDrop']-r['loaded'] for r in finished),
                   medianToSource=statistics.median(r['toSource'] for r in finished),
                   medianToPlant=statistics.median(r['toPlant'] for r in finished),
                   medianVolume=statistics.median(r['volume'] for r in finished)))
export('cycles.csv',trips)
export('turns.csv',records)
verification.update(work=observed('workPoints'),staffPotential=total['potentialAtStaff'],
                    totals={k:total[k] for k in fields},plans=list(plans.values()),routeStates=states,
                    incomplete=list(pending.values()))
(target/'repeat.json').write_text(json.dumps(verification,indent=2,ensure_ascii=False)+'\n')

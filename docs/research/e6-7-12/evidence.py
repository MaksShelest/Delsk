"""Сверка денежных и физических операций. Чтение только завершённых выходов Runner."""
import csv
from collections import Counter, defaultdict
import hashlib
import json
from pathlib import Path
import sys

DOC=Path(__file__).resolve().parent
DATA=DOC/'data'
SECTORS='dairy materials metallurgy machinery woodworking chemical food electronics food dairy'.split()
ONCE={'ParcelPurchase','Construction','VehiclePurchase','ResourcePurchase','EquipmentPurchase',
      'HandcartPurchase','WorkshopOutfit','BuildingUpgrade','ExpansionLand','WorkshopModernization'}
CHANNELS=('residents','municipality','b2b','ordinary','technology')

def read(path):
    return json.loads(path.read_bytes())

def records(path):
    with path.open(encoding='utf-8') as f:
        for line in f:
            yield json.loads(line)

def sha(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f,'sha256').hexdigest()

def write(path,rows):
    if not rows:return
    fields=dict.fromkeys(k for r in rows for k in r)
    with path.open('w',encoding='utf-8',newline='') as f:
        out=csv.DictWriter(f,fieldnames=fields,lineterminator='\n')
        out.writeheader()
        for row in rows:
            out.writerow({k:json.dumps(v,ensure_ascii=False,sort_keys=True,separators=(',',':'))
                          if isinstance(v,(list,dict)) else v for k,v in row.items()})

def pct(x,y):
    return round(100*x/y,4) if y else None

def measure(folder,base,tables,*,participants=10):
    path=folder/'run'
    key=folder.name
    arm,seed,length,mode,*_=key.split('-')
    cost=read(folder/'cost.json')
    s=read(path/'summary.json')
    d=read(path/'economy-diagnostics.json')
    run=read(path/'manifest.json')
    cfg_path=path/'resolved-settings.json'
    assert s['status']=='succeeded' and cost['exit']==0 and run['participantCount']==participants and run['seed']==int(seed)
    assert run['cleanComparisonEligible']
    if 'source' in cost:
        origin=folder.parent.parent/'additional'/cost['source']
        previous=read(origin/'run/manifest.json')
        cfg_path=origin/'run/resolved-settings.json'
        assert cost['origin']==sha(origin/'recovery.json')
        assert previous['configHash']==run['configHash'] and previous['seed']==run['seed']
        assert previous['economyProvenance']['profileFileSha256']==cost['profile']
        assert cost['dlls']==read(origin/'cost.json')['dlls']
    else:
        assert run['economyProvenance']['profileFileSha256']==cost['profile']
    cfg=read(cfg_path)
    assert d['stateHash']==s['stateHash'] and s['tick']==int(length)==d['observedTicks'] and s['researchMode']==mode
    def add(table,**row):
        tables[table].append(dict(world=key,**row))
    x=d['experiment']
    c=x['commerce']
    city=d['community'][-1]['city']
    data=city['data']
    facts=data.get('facts') or {}
    tick=s['tick']
    assert all(not a['city']['error'] and a['city']['available']>=0 for a in d['community'])
    assert all(not g['error'] for g in x['goods'])
    assert sum(p['units'] for p in x['production'])==sum(g['produced'] for g in x['goods'])
    assert city['residents']==city['privateJobs']+city['unemployed']+sum(data['jobs'])
    for k in ('goods','production','misses'):
        for r in x[k]: add(k,**r)
    for k in ('kits','facilities','gaps'):
        for r in c[k] or []: add(k,**r)
    for k,rows in [('regular',data['consumers']['totals']),('durable',facts.get('purchases',[]))]:
        for r in rows:
            assert r['demand']==sum(r.get(f,0) for f in ('localUnits','importUnits','pending','noMoney','noStock','tooDear'))
            add('consumption',basket=k,**r)
    regular=Counter()
    for r in data['consumers']['totals']:
        regular.update({k:v for k,v in r.items() if isinstance(v,int)})
    for a in d['community']:
        if a['tick']%1000 and a!=d['community'][-1]:continue
        row=a['city']
        add('city',tick=a['tick'],**{k:v for k,v in row.items() if k!='data'},jobs=row['data']['jobs'],
            savings=row['data']['living']['savings'],wallet=sum(row['data']['wallet']),shortfall=row['data']['shortfall'])
    flows=Counter()
    budget=Counter()
    for r in d['payments']:
        reason=r['reason'].split(':')[0]
        flows[reason]+=r['minor']
        budget[reason]+=r['minor']*((r['to']=='Treasury')-(r['from']=='Treasury'))
    initial=city['treasury']-sum(budget.values())
    recurring=sum(v for k,v in budget.items() if k not in ONCE and not k.startswith('Provincial'))
    for k in sorted(flows):
        add('flows',reason=k,minor=flows[k],treasury=budget[k],regular=k not in ONCE and not k.startswith('Provincial'))
    regularPaid=flows['ConsumerImport']+flows['ResidentPurchase']
    assert regularPaid==city['paid']
    assert flows['DurableImport']+flows['DurablePurchase']==facts.get('durablePaid',0)
    assert sum(x['reimbursed'] for x in c['facilities'] or [])==flows['InstitutionGrant']
    totals=c['turnover']
    fixed=Counter()
    items=set()
    for r in c['byItem']:
        v=r['sales']['units']*base.get(r['item'],0)
        if r['channel'] in CHANNELS:
            assert v>0,r
            items.add(r['item'])
        fixed[r['channel']]+=v
        add('items',channel=r['channel'],item=r['item'],first=r['first'],**r['sales'],fixedMinor=v)
    for group,parts in [('internal',CHANNELS[:3]),('exports',CHANNELS[3:]),('npc',CHANNELS)]:
        fixed[group]=sum(fixed[k] for k in parts)
        for k in ('minor','units'):
            assert totals[group][k]==sum(totals[p][k] for p in parts)
    for k,v in totals.items():
        add('turnover',channel=k,**v,fixedMinor=fixed[k])
    roster=dict(enumerate(SECTORS,1)) if arm=='P' or read(path/'scenario.json').get('newGame',{}).get('preparedSupply') else {r['actorId']:r['industryId'] for r in cfg['startingSpecializationRoster']}
    automation=defaultdict(Counter)
    for window in d['industrial']['windows']:
        for a,w in window['actors'].items():
            record={k:w.get(k,0) for k in ('lineTicks','advancedTicks','workingTicks','payrollMinor','energyMinor',
                'ownerIdleTicks','ownerTravelTicks','ownerHarvestTicks','equipmentTicks','equipmentWorkTicks',
                'machineUnits','manualUnits','trips','logisticsMinor','investmentMinor','incomeMinor',
                'spendingMinor','cashMinor','importsMinor','externalSalesMinor','internalSalesMinor','starvedTicks')}
            automation[int(a)].update(record)
            add('windows',actor=a,sector=roster[int(a)],end=window['endTick'],**record,
                missing=w['missingItems'],idle=w['idleCauses'])
    for k,v in read(path/'run-progress.json')['phases'].items():
        add('phases',phase=k,**v)
    group=defaultdict(Counter)
    plants=set()
    for r in d['units']:
        if r['kind']=='workshop':
            plants.add(r['enterprise'])
            group[r['actor']].update(r['ticksByReason'])
        add('lines',actor=r['actor'],sector=roster[r['actor']],unit=r['id'],kind=r['kind'],first=r['firstTick'],
            last=r['lastTick'],advanced=r['advancedTicks'],reasons=r['ticksByReason'])
    idle=sum(group.values(),Counter())
    for r in x['owners']:
        a=r['actor']
        assert r['cash']==r['initialCash']+r['cashGrants']+r['afterInvestment']
        assert r['afterInvestment']==r['beforeInvestment']-r['investment']
        recordsForOwner=group[a]
        active=automation[a]
        add('labor',sector=roster[a],actor=a,**{k:v for k,v in active.items() if k!='cashMinor'},
            operating=r['beforeInvestment'],initial=r['initialCash'],end=r['cash'])
        add('owners',sector=roster[a],**r,load=pct(recordsForOwner['Working'],sum(recordsForOwner.values())),
            working=recordsForOwner['Working'],noInputs=recordsForOwner['NoInputs'],observed=sum(recordsForOwner.values()),
            operatingPerMinute=round(r['beforeInvestment']*.6/tick,4),cashPerMinute=round(r['afterInvestment']*.6/tick,4))
    contracts={r['id']:r for r in s['deliveryContracts']}
    counts=Counter()
    overdue=set()
    income={}
    bills={}
    pairs=Counter()
    txs=Counter()
    harvest=set()
    commands={r['command']['commandId']:r['command']['action'] for r in records(path/'commands.jsonl')}
    routes=Counter()
    legs=defaultdict(set)
    confirmations=[]
    def bill(e,seller,buyer):
        assert seller!=buyer
        pair=(seller,buyer)
        pairs[pair]+=e['amountMinor']
        txs[pair]+=1
        confirmations.append((e,seller,buyer))
    for e in records(path/'events.jsonl'):
        code=e['type']
        counts[code]+=1
        id=e['entityId']
        act=(e['actorId'] or {}).get('value')
        item=e['itemId']
        if code=='CommandRejected':
            counts['reject.'+e['reasonCode']]+=1
        if code=='DemandChanged' and e['quantity']>0:counts['published']+=1
        if code=='RouteDeparture':
            counts['departLoaded' if e['quantity']>0 else 'departEmpty']+=1
        if code=='RouteConfigured':counts['configuration.'+e['reasonCode'].split(' ')[0]]+=1
        if code=='MaintenanceUsed' and id in plants and id not in overdue:
            counts['timelyParts']+=e['quantity']
            counts['timelyIssues']+=1
        if code=='MaintenanceDue': overdue.add(id)
        if code=='MaintenanceSettled': overdue.discard(id)
        if code=='HarvestCompleted':harvest.add((act,item))
        if code=='ShopRevenue':income[id]=act
        if code=='ShopPurchase':bills[id]=e
        if code=='WholesaleSale':bill(e,act,int(e['reasonCode']))
        if code=='DeliveryReceived' and contracts[id].get('buyer'):
            order=contracts[id]
            bill(e,order['supplier']['value'],order['buyer']['value'])
        if code in ('RouteLoaded','RouteUnloaded'):
            if code=='RouteLoaded':
                legs[id].add((item,e['reasonCode']))
                if e['reasonCode']=='Purchased':counts['truckBuys']+=1
        if code=='RouteCompleted':
            counts['multiLoad']+=int(len(legs[id])>1)
            counts['replenishment']+=int(routes[id]>0 and len(legs[id])>0)
            routes[id]+=1
            legs[id].clear()
        if code=='CommandAccepted' and (cmd:=commands.get(e['commandId'])):
            if cmd['kind']=='SetItinerary' and cmd.get('route'):
                p=cmd['route']
                if p['repeat'] and any(a.get('purchase') for st in p['stops'] for a in st['actions']):
                    counts['repeatBuying']+=1
    for id,e in bills.items():
        bill(e,income[id],e['actorId']['value'])
    assert sum(pairs.values())==totals['b2b']['minor'],(key,pairs,totals['b2b'])
    for e,seller,buyer in confirmations:
        q=e['quantity']
        item=e['itemId']
        add('deals',tick=e['tick'],buyer=buyer,seller=seller,channel=e['type'],item=item,units=q,
            minor=e['amountMinor'],fixed=q*base[item],alsoHarvested=(buyer,item) in harvest)
    for pair,n in sorted(pairs.items()):
        add('pairs',seller=pair[0],buyer=pair[1],deals=txs[pair],minor=n)
    for a,n in sorted(counts.items()):
        add('events',event=a,count=n)
    h=d['ownerHaul']
    for k in ('trips','combined','backhauls','emptyReturns','legs','loadedLegs','distance','empty','moves','mixed','noPath'):
        add('haul',metric=k,value=h[k])
    for k in ('distance','empty','cycles','loaded','delivered','autoTicks','manualTicks'):
        add('haul',metric='truck.'+k,value=sum(v.get(k,0) for v in d['transport']))
    for row in d['shops']:
        for g in row['shelves']:
            add('shops',seller=g['seller'],item=g['shelf']['item'],price=g['shelf']['price'],open=g['shelf']['open'],
                units=g['units'],sold=g['sold'],revenue=g['revenue'])
    perf=read(path/'run-progress.json')
    old=perf['startTick']
    seconds=0
    for sample in records(path/'performance.jsonl'):
        n=sample['tick']
        if n<old+1000 and n!=tick or n<=old:continue
        elapsed=sample['elapsedSeconds']
        if elapsed<=seconds:continue
        add('speed',tick=n,tps=round((n-old)/(elapsed-seconds),2),cpu=sample['cpuSeconds'],
            allocated=sample['allocatedBytes'],saving=sample['checkpointSeconds'])
        old,seconds=n,elapsed
    kits=[k for k in c['kits'] if k['closed'] is not None]
    row=dict(arm=arm,seed=int(seed),ticks=tick,map=run['scenarioId'],mode=mode,residentsEnd=city['residents'],
        **{k:v['coins'] for k,v in totals.items()},fixed=round(fixed['npc']/100,2),sku=len(items),
        domesticShare=pct(totals['internal']['minor'],totals['npc']['minor']),b2bShare=pct(totals['b2b']['minor'],totals['npc']['minor']),
        coverage=pct(regular['localUnits']+regular['importUnits'],regular['demand']),local=pct(regular['localUnits'],regular['demand']),
        noMoney=regular['noMoney'],noStock=regular['noStock'],pending=regular['pending'],net=x['net']/100,
        savings=data['living']['savings']/100,wallet=sum(data['wallet'])/100,regular=regularPaid/100,durables=facts.get('durablePaid',0)/100,
        treasury=city['treasury']/100,initial=initial/100,delta=sum(budget.values())/100,recurring=recurring/100,
        minAvailable=min(r['city']['available'] for r in d['community'])/100,grant=flows['InstitutionGrant']/100,
        private=city['privateJobs'],unemployed=city['unemployed'],paidTicks=x['paidTicks'],employment=x['fte'],
        load=pct(idle['Working'],sum(idle.values())),noInputs=pct(idle['NoInputs'],sum(idle.values())),
        noSpace=pct(idle['NoOutputSpace'],sum(idle.values())),noStaff=pct(idle['NoStaff']+idle['BelowMinimumCrew'],sum(idle.values())),
        externalIn=city['externalIn']/100,externalOut=city['externalOut']/100,moneyError=city['error'],goodsError=0,
        **{k:sum(r[k] for r in x['owners'])/100 for k in ('investment','cashGrants','beforeInvestment','afterInvestment','comparableCapital')},
        sellers=len(set(i for i,j in pairs)),buyers=len(set(j for i,j in pairs)),pairs=len(pairs),repeat=sum(txs.values())-len(pairs),
        top=pct(max(pairs.values(),default=0),sum(pairs.values())),contractsEnded=len(kits),kits=sum(k['status']=='KitCompleted' for k in kits),
        joint=sum(k['status']=='KitCompleted' and len(k['participants'])>1 for k in kits),
        pickup=counts['GoodsCollected']+counts['WholesaleSale'],combined=h['combined'],backhauls=h['backhauls'],
        repeatCycles=counts['replenishment'],published=counts['published'],departEmpty=counts['departEmpty'],
        departLoaded=counts['departLoaded'],returns=counts['RouteTurnedBack'],limited=counts['RouteReview'],
        noPath=counts['reject.NoPath'],second=sum(len({u['enterprise'] for u in d['units'] if u['actor']==a and u['kind']=='workshop'})>1 for a in roster),
        transfers=counts['EquipmentCycleCompleted'],**{k:counts[k] for k in
            'WholesaleOffered WholesaleAccepted WholesaleSale ShopPurchase GoodsCollected multiLoad repeatBuying truckBuys ShelfReplenished GoodsPacked timelyIssues MaintenanceDue InstitutionPurchase KitAccepted KitDeposited MunicipalShiftCompleted'.split()},
        seconds=cost['seconds'],cpu=cost['cpu'],rssMiB=round(cost['rssKiB']/1024,1),startTick=perf['startTick'],tps=round((tick-perf['startTick'])/cost['seconds'],2),
        checkpoints=perf['checkpointSeconds'],simulation=perf['simulationSeconds'])
    for k,v in d['vehicles'].items():
        add('vehicles',id=k,completed=v['automaticTrips'],handling=v['handlingTicks'],idle=v['idle']['byReason'])
    add('worlds',**row)
    print(key,row['npc'],row['b2b'],row['coverage'],row['WholesaleSale'],flush=True)
    return dict(case=key,commit=run['commit'],origin=cost.get('origin'),source=cost.get('source'),dotnet=run['runtimeVersion'],map=run['scenarioId'],
        profile=run['economyProfileId'],profileSha256=cost['profile'],configHash=run['configHash'],dlls=cost['dlls'],
        stateHash=s['stateHash'],controllerStateHash=s['controllerStateHash'],game=read(folder/'game.json'),
        controllers=read(folder/'controllers.json'),files={f:sha(path/f) for f in
        ('manifest.json','economy-diagnostics.json','events.jsonl','ledger.jsonl','commands.jsonl','summary.json')})

def collect(root,dest=DATA,cases=None):
    base={i['id']:i['basePriceMinor'] for i in read(root/'profiles/real-v1-15-supply.json')['world']['items']}
    tables=defaultdict(list)
    folders=sorted(root.glob('*-*-*-*')) if not cases else [root/c for c in cases]
    runs=[measure(f,base,tables) for f in folders if (f/'run/summary.json').exists() and read(f/'cost.json').get('exit')==0]
    dest.mkdir(exist_ok=True,parents=True)
    for name,rows in tables.items():
        write(dest/(name+'.csv'),rows)
    (dest/'protocol.json').write_text(json.dumps(runs,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')

if __name__=='__main__':
    collect(*map(Path,sys.argv[1:]))

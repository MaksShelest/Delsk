"""Сверка завершённых миров E6.8.1. Кэш первичных измерений находится вне Git."""
from collections import Counter, defaultdict
from pathlib import Path
import argparse, hashlib, json, sys
from worlds import DOC, options

PREVIOUS=DOC.parent/'e6-7-12'
sys.path.insert(0,str(PREVIOUS))
from evidence import measure, read, records, sha, write, pct, SECTORS, ONCE
from trajectory import trace

DATA=DOC/'data'
CONTROL={r['case']:r for r in read(PREVIOUS/'data/protocol.json')}
RULES=hashlib.sha256(b''.join(p.read_bytes() for p in (Path(__file__),DOC/'worlds.py',PREVIOUS/'evidence.py',PREVIOUS/'trajectory.py'))).hexdigest()

def close(x,y):
    assert abs(x-y)<0.001,(x,y)

def event_tables(folder,base,tables,diag,summary,*,public_buyers=(),participants=10):
    path=folder/'run'
    at=diag['tick']
    commands={r['command']['commandId']:r['command']['action'] for r in records(path/'commands.jsonl')}
    def add(table,**row):
        tables[table].append(dict(world=folder.name,**row))
    orders={}
    last={}
    stats=Counter()
    for actor in diag['market']['traders']:
        plan=actor.get('production') or {}
        stats.update(plan.get('decisions',{}))
        for x in plan.get('lots',[]):
            last[x['contract']]=x
        for key,n in plan.get('decisions',{}).items():
            add('decisions',actor=actor['actor'],decision=key,count=n)
    initial=read(path/'scenario.json')
    plants={b['id']:(b['typeId'],b['level'],b['ownerId']) for b in initial['buildings'] if b['typeId'] in SECTORS}
    lines={r['id']:r['enterprise'] for r in diag['units'] if r['kind']=='workshop'}
    commits={}
    finished=defaultdict(Counter)
    offered=defaultdict(list)
    demand=defaultdict(list)
    production=defaultdict(list)
    trips=Counter()
    vehicles={}
    loads=defaultdict(set)
    installed={}
    manifests=defaultdict(list)
    rejected=defaultdict(list)
    payroll=Counter()
    services=Counter()
    levels_at={}
    # Только фактически допущенные команды. Для опта подпись не означает наличие партии.
    for e in records(path/'events.jsonl'):
        code=e['type']
        tick=e['tick']
        i=e['entityId']
        act=(e['actorId'] or {}).get('value')
        item=e['itemId']
        amt=e['amountMinor']
        qty=e['quantity']
        why=e['reasonCode']
        cmd=commands.get(e['commandId'])
        if code=='BuildingConstructed' and why in SECTORS:
            plants[i]=(why,1,act)
            add('development',tick=tick,actor=act,event=code,kind=why,id=i,level=1)
        if code=='BuildingUpgraded' and i in plants:
            plants[i]=(plants[i][0],int(why),act)
            add('development',tick=tick,actor=act,event=code,kind=plants[i][0],id=i,level=int(why))
        if code in ('WorkshopOutfitCompleted','VehiclePurchased','WorkshopModernizationCompleted','VehicleAssigned','ShopConstructed'):
            add('development',tick=tick,actor=act,event=code,kind=item,id=i,level=qty)
        if code=='WorkshopBatchStarted':
            unit=int(why)
            plant=lines[unit]
            sector,level,owner=plants[plant]
            assert owner==act
            commits[i]=(tick,unit,item,sector,level,act)
            levels_at[unit]=i
        if code in ('WagesPaid','EnergyPaid') and i in levels_at:
            key=levels_at[i]
            if code=='WagesPaid':
                payroll[key,'people']+=qty
                payroll[key,'active']+=1
                payroll[key,'wage']+=amt
            else:
                payroll[key,'energy']+=amt
        if code=='ProductionCompleted':
            first,unit,recipe,sector,level,a=commits.pop(i)
            assert a==act
            levels_at.pop(unit)
            production[act,item].append((tick,qty))
            target=finished[a,sector,level,recipe,item]
            target.update(batches=1,units=qty,elapsed=tick-first+1)
            for k in ('people','active','wage','energy'):
                target[k]+=payroll.pop((i,k),0)
            target['longest']=max(target['longest'],tick-first+1)
        if code=='MaintenanceUsed':
            services['all']+=qty
            services['allMinor']+=qty*base[item]
            if i in plants:
                services[item]+=qty
                services['plant']+=qty
                services['plantMinor']+=qty*base[item]
        if code=='DemandChanged' and qty>0:
            demand[act,item].append((tick,qty,amt))
        if code=='WholesaleOffered':
            q=cmd['wholesale']
            offered[q['buyer'],item].append(tick)
            orders[i]=dict(contract=i,seller=act,buyer=q['buyer'],item=item,offered=tick,limit=qty,
                minimum=q['minimum'],end=tick+q['duration'],price=amt,accepted=0,assigned=0,loaded=0,
                purchases=0,units=0,paid=0,firstPaid=0,lastPaid=0,repeat=0,transport=0)
        if code=='WholesaleAccepted':orders[i]['accepted']=tick
        if code in ('WholesaleExpired','WholesaleEnded') or public_buyers and code=='WholesaleCancelled':orders[i]['closed']=tick
        if code=='WholesaleSale':
            w=orders[i]
            if public_buyers and w['buyer']==0:
                assert int(why) in public_buyers and int(why)!=act and not w['accepted']
                assert not w.get('closed') and qty>=min(w['minimum'],w['limit']-w['units'])
                assert w['units']+qty<=w['limit']
            else:
                assert int(why)==w['buyer'] and w['accepted']
            assert act==w['seller'] and w['offered']<=tick<w['end'] and amt==w['price']*qty
            if not w['purchases']:w['firstPaid']=tick
            w['purchases']+=1
            w['units']+=qty
            w['paid']+=amt
            w['lastPaid']=tick
            w['repeat']=w['purchases']-1
            w['transport']+=int(not e['commandId'])
        if code=='CommandAccepted' and cmd:
            if cmd['kind']=='SetItinerary' and cmd.get('route'):
                plan=cmd['route']
                for s in plan['stops']:
                    for a in s['actions']:
                        contract=(a.get('purchase') or {}).get('contract',0)
                        if contract:orders[contract]['assigned']=tick
                trips['scheduled']+=1
                trips['multiPurchase']+=sum(bool(a.get('purchase')) for s in plan['stops'] for a in s['actions'])>1
                trips['scheduleSale']+=plan['name'].startswith('Сбыт ')
            if cmd['kind']=='CollectWholesale':
                orders[cmd['contractId']]['loaded']=tick
        if code=='CommandRejected' and cmd and cmd['kind'] in ('CollectWholesale','SetItinerary','AcceptWholesale'):
            rejects={cmd.get('contractId',0)}
            for step in (cmd.get('route') or {}).get('stops',[]):
                for a in step['actions']: rejects.add((a.get('purchase') or {}).get('contract',0))
            for contract in sorted(rejects-{0,None} or {0}):
                if contract:rejected[contract].append(why)
                add('rejections',actor=act,tick=tick,action=cmd['kind'],contract=contract,reason=why)
        if code=='RouteConfigured':
            loads[i].clear()
            installed[i]=why
            manifests[i].clear()
        if code in ('RouteLoaded','RouteUnloaded'):
            manifests[i].append([tick,code,item,qty,why])
        if code=='RouteLoaded':
            loads[i].add(item)
        if code=='RouteCompleted':
            drops={r[2] for r in manifests[i] if r[1]=='RouteUnloaded'}
            if len(loads[i]&drops)>=2:
                trips['differentGoods']+=1
                add('mixed',actor=act,route=i,closed=tick,cycle=qty,name=installed.get(i),legs=list(manifests[i]))
            manifests[i].clear()
            trips['distribution']+=installed.get(i,'').startswith('Сбыт ')
            loads[i].clear()
        if code=='TickCommitted' and tick%1000==0:
            for a in range(1,participants+1):
                active=[(s,n) for s,n,b in plants.values() if b==a]
                add('expansion',tick=tick,actor=a,plants=len(active),level=max([n for _,n in active],default=0),
                    sectors=sorted(x[0] for x in active))
    for k,target in finished.items():
        a,s,n,r,item=k
        add('actual',actor=a,sector=s,level=n,recipe=r,item=item,**target)
    for i,w in orders.items():
        sample=last.get(i,{})
        w.setdefault('closed',0)
        if w['paid']: outcome='Paid'
        elif not w['closed'] and w['end']>at: outcome='OpenAtEnd'
        elif rejected[i]: outcome='Rejected'
        elif sample.get('outcome') in ('Unneeded','Unprofitable','Transport','Money','Stock'): outcome=sample['outcome']
        elif w['accepted']:outcome='UnresolvedAfterAcceptance'
        else:outcome='NoEvidence'
        start=w['accepted'] or w['offered']
        made=sum(n for t,n in production[w['seller'],w['item']] if start<=t<(w['closed'] or w['end']))
        add('wholesale',**w,madeDuring=made,rejected=rejected[i],outcome=outcome,review=sample.get('outcome'),reviewAt=sample.get('tick'),
            need=sample.get('need'),breakEven=sample.get('breakEven'),capacity=sample.get('capacity'),
            reference=sample.get('reference') if sample.get('reference')!=2**63-1 else None,eta=sample.get('ticks'))
    for (a,item),waves in demand.items():
        seen=offered[a,item]
        buys=[w for w in orders.values() if w['buyer']==a and w['item']==item]
        add('requests',actor=a,item=item,publications=len(waves),first=waves[0][0],last=waves[-1][0],
            maxQty=max(q for _,q,_ in waves),maxCeiling=max(f for _,_,f in waves),offers=len(seen),
            signed=sum(w['accepted']>0 for w in buys),payments=sum(w['purchases'] for w in buys),
            units=sum(w['units'] for w in buys),paidMinor=sum(w['paid'] for w in buys))
    assert sum(w['purchases'] for w in orders.values())==summary['WholesaleSale']
    assert sum(w['paid'] for w in orders.values())==sum(x['minor'] for x in diag['payments'] if x['reason']=='WholesalePayment')
    assert sum(row['units'] for row in finished.values())==sum(x['units'] for x in diag['experiment']['production'])
    for r in finished.values():
        assert r['active']<=r['elapsed']
    row=summary
    reasons=Counter()
    for a in diag['units']:
        if a['kind']=='workshop':reasons.update(a['ticksByReason'])
    idle=sum(reasons.values())
    row.update(paused=pct(reasons['UserPaused'],idle),otherIdle=pct(idle-sum(reasons[k] for k in
        ('Working','UserPaused','NoInputs','NoOutputSpace','NoStaff','BelowMinimumCrew')),idle))
    row.update(plants=len(plants),plantsPerOwner=len(plants)/participants,advancedPlants=sum(n>1 for _,n,_ in plants.values()),
        deliveredContracts=sum(w['paid']>0 for w in orders.values()),truckContracts=sum(w['transport'] for w in orders.values()),
        wholesaleMinor=sum(w['paid'] for w in orders.values()),repeatSales=sum(w['repeat'] for w in orders.values()),
        output=sum(r['units'] for r in finished.values()),batches=sum(r['batches'] for r in finished.values()),
        maintenanceQty=services['plant'],maintenance=services['plantMinor']/100,serviceAll=services['allMinor']/100,
        stallAtSupply=stats['Stock'],lotChecks=stats['Considered'],pricedTours=stats['ComparedTour'])
    for k in ('differentGoods','multiPurchase','scheduled','scheduleSale','distribution'): row[k]=trips[k]
    add('service',**services)
    staff=Counter()
    materials=defaultdict(Counter)
    for block in diag['industrial']['windows']:
        for p in block['production'].values():
            for item,inputs in p['inputs'].items():
                line=materials[p['actor'],item]
                line.update({k:inputs[k] for k in ('consumed','received','missingTicks','extracted','machineTicks','trips',
                    'delivered','deliveredVolume','itineraryTrips','emptyTrips','waiting')})
        for k in ('openVacancyTicks','fundedVacancyTicks','populationTicks','unemployedTicks'): staff[k]+=block.get(k,0)
        for a,w in block['actors'].items():
            for k in ('fullStaffTicks','productionStaffTicks','productionWorkingTicks','retainedTicks','productionPayrollMinor',
                      'energyMinor','starvedWithStock','starvedNoTruck','starvedTicks','productSalesUnits','productSalesMinor'):
                staff[k]+=w[k]
    row.update(wages=staff['productionPayrollMinor']/100,energy=staff['energyMinor']/100,
        activeStaff=round(staff['productionWorkingTicks']/at,3),actualStaff=round(staff['productionStaffTicks']/at,3),
        unfilled=round(staff['fundedVacancyTicks']/at,3),idleStock=staff['starvedWithStock'],noTruck=staff['starvedNoTruck'],
        incomeTax=diag['experiment']['withheld']/100,tax=diag['community'][-1]['city']['tax']/100)
    add('staff',**staff)
    for (a,item),r in materials.items():add('inputs',actor=a,item=item,**r)
    t=diag['transport']
    distance=sum(r['distance'] for r in t)
    empty=sum(r['empty'] for r in t)
    row.update(distance=distance,empty=empty,emptyPct=pct(empty,distance) or 0,autoTicks=sum(r['autoTicks'] for r in t),
        workTrips=sum(r['cycles'] for r in t),vehicles=len(diag['vehicles']))
    for key in ('policy','observations','decision-barrier','v2-strategy','v2-operations'):
        row[key]=round(read(path/'run-progress.json')['phases'].get(key,{}).get('milliseconds',0)/1000,3)
    for r in diag['experiment']['privateJobs']:add('roles',**r)
    turns,owner_windows=trace(folder)
    cashflow=defaultdict(Counter)
    for charge in diag['payments']:
        reason=charge['reason'].split(':')[0]
        delta=charge['minor']*((charge['to']=='Treasury')-(charge['from']=='Treasury'))
        bucket=cashflow[max(0,charge['end']-1)//6000]
        bucket['treasuryDelta']+=delta
        if reason not in ONCE and not reason.startswith('Provincial'):bucket['recurring']+=delta
        bucket[reason]+=charge['minor']
    close(sum(v['recurring'] for v in cashflow.values())/100,row['recurring'])
    close(sum(v['treasuryDelta'] for v in cashflow.values())/100,row['delta'])
    before=Counter()
    stage=defaultdict(Counter)
    for k in ('development','deals','wholesale'):
        for r in tables[k]:
            if k=='wholesale':
                for key in ('offered','accepted','firstPaid'):
                    if r[key]:stage[(r[key]-1)//6000][key]+=1
            elif k=='deals':
                stage[(r['tick']-1)//6000]['deals']+=1
            else:
                stage[(r['tick']-1)//6000][r['event']]+=1
    for snap in turns:
        now=next(x for x in diag['community'] if x['tick']==snap['tick'])
        counts=Counter()
        for r in now['city']['data']['consumers']['totals']:
            for key in ('localUnits','importUnits','demand'):counts[key]+=r[key]
        for k in ('npc','internal','b2b','exports','operating','after'):counts[k]=snap[k]
        current={k:round(v-before[k],3) for k,v in counts.items()}
        before=counts
        between=[w for w in diag['industrial']['windows'] if snap['tick']-snap['span']<w['endTick']<=snap['tick']]
        rows=[r for w in between for r in w['actors'].values()]
        index=(snap['tick']-1)//6000
        changes=stage[index]
        balance=cashflow[index]
        residents=balance['ResidentPurchase']+balance['DurablePurchase']
        close((residents+balance['InstitutionPurchase'])/100+current['b2b'],current['internal'])
        close((balance['CapitalSettlement']+balance['KitPayment'])/100,current['exports'])
        close(sum(cashflow[i]['treasuryDelta'] for i in range(index+1))/100+row['initial'],snap['treasury'])
        for a in range(1,participants+1):
            owned=[w['actors'][str(a)] for w in between]
            elsewhere=Counter()
            for r in owned:elsewhere.update(r['elsewhere'])
            add('operations',end=snap['tick'],actor=a,elsewhere=dict(elsewhere),
                **{k:sum(r[k] for r in owned) for k in ('lineTicks','advancedTicks','starvedTicks','starvedWithStock',
                    'starvedNoTruck','ownerTravelTicks','ownerDrivingTicks','ownerHarvestTicks','ownerIdleTicks','ownerHandlingTicks',
                    'machineUnits','manualUnits','trips','outputUnits','internalSalesMinor','externalSalesMinor','logisticsMinor')})
        add('periods',end=snap['tick'],span=snap['span'],**current,treasury=snap['treasury'],
            residents=residents/100,municipality=balance['InstitutionPurchase']/100,ordinary=balance['CapitalSettlement']/100,
            technology=balance['KitPayment']/100,recurring=balance['recurring']/100,delta=balance['treasuryDelta']/100,
            **{k:changes[k] for k in ('deals','offered','accepted','firstPaid','BuildingConstructed','BuildingUpgraded','VehiclePurchased','VehicleAssigned')},
            **{k:sum(r[k] for r in rows) for k in ('importsMinor','payrollMinor','logisticsMinor','investmentMinor')},
            local=pct(current['localUnits'],current['demand']),coverage=pct(current['localUnits']+current['importUnits'],current['demand']),
            load=pct(sum(r['advancedTicks'] for r in rows),sum(r['lineTicks'] for r in rows)),units=sum(r['outputUnits'] for r in rows),
            missing=sum(r['starvedTicks'] for r in rows))
    for r in owner_windows:tables['owner_periods'].append(r)

def collect(folder,cache,alias=None):
    signature=RULES+sha(folder/'cost.json')+sha(folder/'run/summary.json')
    dest=cache/((alias or folder.name)+'.json')
    if dest.exists() and (entry:=read(dest))['signature']==signature:
        return entry['protocol'],entry['tables']
    tables=defaultdict(list)
    scenario=read(folder/'run/scenario.json')
    base={r['id']:r['basePriceMinor'] for r in scenario['items']}
    protocol=measure(folder,base,tables)
    row=tables['worlds'][0]
    if alias:
        protocol['controlSource']=folder.name
        protocol['case']=alias
        row['arm']='A'
    arm=row['arm']
    trial=scenario['economy']['workshops'].get('trial')
    assert trial==options(arm).get('productionTrial')
    assert scenario['economy']['movement'].get('movementPercent',100)==round(100*options(arm)['movementSpeedMultiplier'])
    assert len(scenario['participants'])==10 and all(a['cashMinor']==30000 for a in scenario['participants'])
    assert set(protocol['controllers']['generations'].values())=={{'I':'V10Plan','A':'V9E'}.get(arm,'V10')}
    assert scenario['population']==200 and scenario['id']=='long_tract_v3'
    assert bool(scenario['newGame'].get('preparedSupply'))==(arm in 'HI')
    if arm in 'HI':
        for name in ('windows','lines','labor','owners'):
            for r in tables[name]: r['sector']=SECTORS[int(r['actor'])-1]
    if arm=='A':
        baseline=CONTROL['E-'+folder.name.split('-',1)[1]]
        for k in ('stateHash','controllerStateHash','configHash'):assert protocol[k]==baseline[k],k
    event_tables(folder,base,tables,read(folder/'run/economy-diagnostics.json'),row)
    cost=read(folder/'cost.json')
    protocol['command']=cost['command']
    protocol['files']['scenario.json']=sha(folder/'run/scenario.json')
    protocol['recovery']=sha(folder/'recovery.json') if (folder/'recovery.json').exists() else None
    for result in tables.values():
        for r in result:r['world']=protocol['case']
    dest.write_text(json.dumps(dict(signature=signature,protocol=protocol,tables=tables)))
    return protocol,tables

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    parser.add_argument('--control',type=Path)
    parser.add_argument('--data',type=Path,default=DATA)
    args=parser.parse_args()
    cache=args.root.parent/('e681-cache-'+args.root.name)
    cache.mkdir(exist_ok=True)
    inputs=[(f,None) for f in args.root.glob('?-*-*-fast')]
    if args.control:
        inputs.extend((f,'A-'+f.name[2:]) for f in args.control.glob('E-*-6000-fast'))
    out=defaultdict(list)
    cases=[]
    for f,alias in sorted(inputs):
        if not (f/'run/summary.json').exists() or read(f/'cost.json').get('exit')!=0:continue
        case,tables=collect(f,cache,alias)
        cases.append(case)
        for k,rows in tables.items():
            out[k].extend(rows)
    assert len(set(r['case'] for r in cases))==len(cases)
    args.data.mkdir(parents=True,exist_ok=True)
    for name in ('worlds','actual','periods','turnover','production','items','staff','service','owners','wholesale','decisions',
                 'rejections','expansion','development','labor','haul','vehicles','deals','pairs','lines','flows','events','owner_periods','consumption','requests','inputs','goods','city','speed','misses','kits','mixed','roles','operations'):
        path=args.data/(name+'.csv')
        if out[name]:write(path,out[name])
        elif path.exists():path.write_text('')
    (args.data/'protocol.json').write_text(json.dumps(cases,ensure_ascii=False,indent=2)+'\n')

if __name__=='__main__':main()

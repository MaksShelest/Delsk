"""E6.2. Сравнение закрытых прогонов Normal. Никаких историй внутри политики."""
import argparse
import csv
import hashlib
import json
from collections import Counter, defaultdict
from pathlib import Path
from statistics import median

from research_decision_archive import Archive, NAME
from research_operating import SALES, operating_rows


def records(path):
    with path.open(encoding='utf-8') as stream:
        for line in stream:
            yield json.loads(line)


def read(path):
    return json.loads(path.read_bytes())


def save(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')


def percent(n, d):
    return round(100*n/d, 3) if d else None


def write_csv(path, rows):
    with path.open('w', encoding='utf-8', newline='') as stream:
        writer=csv.DictWriter(stream, fieldnames=rows[0], lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def summarize(key, folder, tables, *, extra_v2=()):
    root=folder/key/'run'
    get=lambda name: read(root/(name+'.json'))
    manifest, world, settings=get('manifest'), get('final-state'), get('resolved-settings')
    progress, diag, summary=get('run-progress'), get('economy-diagnostics'), get('summary')
    ticks=world['tick']
    assert diag['tick']==ticks==summary['tick']==progress['tick'] and progress['status']=='completed'
    assert diag['stateHash']==summary['stateHash'] and diag['observedTicks']==ticks
    people={p['id']:p for p in get('scenario')['participants']}
    industries={x['actorId']:x['industryId'] for x in settings['startingSpecializationRoster']}
    policies={c['actor']['value']:c for c in get('controllers')}
    assert policies.keys()==people.keys()
    family=('entrepreneur-v2', *extra_v2)
    assert all(c['kind'] in (*family,'utility-modular-v3') for c in policies.values())
    versions={i:('V2' if p['kind'] in family else 'V1') for i,p in policies.items()}
    for c in settings['controllers']:
        cfg=c['state']['settings']
        assert cfg['decisionIntervalTicks']==5 and cfg['cashReserveMinor']==6000 and cfg['difficulty']=='Medium'
    samples=list(records(root/'economy-samples.jsonl'))
    windows=diag['industrial']['windows']
    relevant=defaultdict(list)
    timeline=Counter()
    for e in records(root/'events.jsonl'):
        a=(e.get('actorId') or {}).get('value')
        if a not in people:
            continue
        kind=e['type']
        if kind in SALES or kind in ('ProductionCompleted','BoxesUsed','MaintenanceUsed'):
            timeline[max(0,(e['tick']-1)//100)*100,a,kind,e['itemId']]+=e['quantity']
        if kind in SALES and e['amountMinor']<=0:
            continue
        if kind in SALES or kind in ('ProductionCompleted','ImportPurchased','BuildingConstructed','BuildingUpgraded',
                'EquipmentPlaced','VehiclePurchased','VehicleAssigned','HandcartPurchased','WorkshopOutfitted',
                'ResourcePurchased','CommandRejected','MovementBlocked','RouteCompleted','BoxesUsed',
                'VehicleNotAllocated','RouteConfigured','MovementArrived'):
            relevant[a].append(e)
    rejected_ids={e['commandId'] for events in relevant.values() for e in events if e['type']=='CommandRejected'}
    commands={r['command']['commandId']:r['command']['action'] for r in records(root/'commands.jsonl')
              if r['command']['commandId'] in rejected_ids}
    assert rejected_ids==commands.keys()
    accounting=list(operating_rows(windows,diag['payments'],timeline,settings))
    assert accounting and all(x['processingEstimate'] is not None for x in accounting)
    prices={x['id']:x['basePriceMinor'] for x in get('scenario')['items']}
    production={r['outputItem'] for r in get('scenario')['recipes']}
    reasons=defaultdict(Counter)
    with (root/'agents.csv').open() as stream:
        for row in csv.DictReader(stream):
            if row['goal']=='Idle':
                reasons[int(row['actor_id'])][row['reason']]+=1
    stats=[]
    with Archive(root/NAME) as archive:
        for a,p in sorted(people.items()):
            prefix=dict(run=key,actor=a,version=versions[a])
            rows=[w['actors'][str(a)] for w in windows]
            plants=[v for w in windows for v in w['production'].values() if v['actor']==a]
            total=lambda k:sum(r[k] for r in rows)
            events=relevant[a]
            selected=lambda kind:[e for e in events if e['type']==kind]
            sales=[e for e in events if e['type'] in SALES and e['itemId'] in production]
            made=selected('ProductionCompleted')
            assert sum(e['quantity'] for e in made)==total('outputUnits')
            assert sum(e['quantity'] for e in sales)==total('productSalesUnits')
            assert sum(e['amountMinor'] for e in sales)==total('productSalesMinor')
            stock=sum(s['quantity']*prices[s['itemId']] for inv in world['inventories'] if inv['ownerId']['value']==a
                      for s in inv['stock'] if s['itemId'] in production)
            start=(selected('BuildingConstructed') or [{}])[0].get('tick')
            capital=next(x['capital'] for x in diag['participants'] if x['actor']==a)
            idle=Counter()
            for r in rows:
                idle.update(r['idleReasons'])
            # Общий для поколений прокси кризиса. Прослеживаем отдельно паузы каждого цеха по units.
            gaps=[start or 0]+[e['tick'] for e in made]+[ticks]
            crises=0
            recovered=0
            for index,(left,right) in enumerate(zip(gaps,gaps[1:])):
                if right-left<300:
                    continue
                crises+=1
                resumed=index<len(gaps)-2
                recovered+=int(resumed)
                tables['recovery-cases'].append(dict(**prefix,start=left,end=right,gap=right-left,resumed=int(resumed)))
            model=json.loads(policies[a]['stateJson'])
            memory=model.get('memory',{})
            if versions[a]=='V2':
                # Последнее наблюдение предшествует заключительному Step.
                assert memory['receiptTick']==ticks-1
                expected=defaultdict(Counter)
                for e in events:
                    if e['type'] in SALES and e['tick']<=memory['receiptTick'] and e['quantity']>0:
                        expected[e['itemId'],e['tick']//250].update(units=e['quantity'],minor=e['amountMinor'])
                actual={(s['item'],s['period']):dict(units=s['units'],minor=s['minor']) for s in memory['sales']}
                assert actual==expected, (key,a,expected.keys()-actual.keys())
            goals=Counter()
            excluded=Counter()
            options=Counter()
            reported=0
            for idx in archive.find(a,0):
                turn=json.loads(archive.line(idx,observation=False))
                dec=turn['decision']
                if dec.get('actions') and not turn.get('voting') and not dec.get('planStep'):
                    goals[dec['goal']]+=1
                if detail:=dec.get('business'):
                    reported+=len(json.dumps(detail,ensure_ascii=False,separators=(',',':')).encode())
                    excluded.update(detail.get('excluded',[]))
                    options[detail['review']]+=1
            failures=Counter(e['reasonCode'] for e in selected('CommandRejected'))
            actions=Counter((e['reasonCode'],json.dumps(commands[e['commandId']],sort_keys=True))
                            for e in selected('CommandRejected'))
            paths=Counter(e['reasonCode'] for e in selected('MovementBlocked'))
            tables['decision-summary'].append(dict(**prefix,kind=policies[a]['kind'],schema=policies[a]['version'],
                policyBytes=len(policies[a]['stateJson'].encode()),strategyReviews=memory.get('reviews'),
                decisions=memory.get('decisions',model.get('decisions')),options=memory.get('options'),
                acceptedPlans=memory.get('completed'),cancelled=memory.get('cancelled'),rejected=sum(failures.values()),
                repeatedReason=sum(c-1 for c in failures.values()),repeatedAction=sum(c-1 for c in actions.values()),
                blockedTrips=sum(paths.values()),
                failures=json.dumps(failures,sort_keys=True),blocks=json.dumps(paths,sort_keys=True),
                goals=json.dumps(goals,sort_keys=True),reviews=json.dumps(options,sort_keys=True),
                exclusions=json.dumps(excluded,sort_keys=True),diagnosticBytes=reported))
            for w,r in zip(windows,rows):
                tables['line-windows'].append(dict(**prefix,start=w['startTick'],end=w['endTick'],lineTicks=r['lineTicks'],
                    advanced=r['advancedTicks'],workPoints=r['workPoints'],outputs=r['outputUnits'],
                    paidUnits=r['productSalesUnits'],sales=r['productSalesMinor'],available=r['availableMinor'],
                    idleReasons=json.dumps(r['idleReasons'],sort_keys=True)))
            for left in range(0,ticks,2500):
                right=min(ticks,left+2500)
                snap=next(s for s in reversed(samples) if s['tick']<=right)
                who=next(v for v in snap['participants'] if v['actor']==a)
                in_period=lambda stream,field:sum(e[field] for e in stream if left<e['tick']<=right)
                tables['time-windows'].append(dict(**prefix,start=left,end=right,output=in_period(made,'quantity'),
                    paidUnits=in_period(sales,'quantity'),sales=in_period(sales,'amountMinor'),
                    imports=in_period(selected('ImportPurchased'),'amountMinor'),snapshot=snap['tick'],
                    capital=who['capitalMinor'],cash=who['cashMinor']))
            for e in events:
                if e['type'] not in ('VehiclePurchased','ResourcePurchased','EquipmentPlaced','BuildingUpgraded',
                        'WorkshopOutfitted','HandcartPurchased','RouteConfigured','VehicleNotAllocated'):
                    continue
                t=e['tick']
                length=min(500,t,ticks-t)
                def delta(data,field,end):
                    return sum(x[field] for x in data if end-length<x['tick']<=end)
                estimate=next((x for x in memory.get('investments',[]) if x['model'] and x['model']==e['itemId']
                    and x['started']==t and e['type']=='VehiclePurchased'),{})
                tables['investment-results'].append(dict(**prefix,tick=t,kind=e['type'],item=e['itemId'],directMinor=e['amountMinor'],
                    period=length,beforeOutput=delta(made,'quantity',t),afterOutput=delta(made,'quantity',t+length),
                    beforeSales=delta(sales,'amountMinor',t),afterSales=delta(sales,'amountMinor',t+length),
                    request=estimate.get('requested'),costWithSite=estimate.get('cost'),forecast=estimate.get('forecast'),
                    horizon=estimate.get('horizon'),review=estimate.get('status')))
            units=[x for x in diag['units'] if x['kind']=='workshop' and x['actor']==a]
            trucks=[t for t in diag['transport'] if t['actor']==a]
            point=p['position']
            result=dict(**prefix,industry=industries[a],x=point['x'],z=point['z'],firstPlant=start,
                firstPaid=sales[0]['tick'] if sales else None,firstMachine=(selected('EquipmentPlaced') or [{}])[0].get('tick'),
                vehicles=' '.join(e['itemId'] for e in selected('VehiclePurchased')),
                sites=len(selected('ResourcePurchased')),level=max((x['level'] for x in world['enterprises'] if x['ownerId']['value']==a),default=0),
                lines=len(units),capital=capital['totalMinor'],cash=rows[-1]['availableMinor'],inventory=capital['stockMinor'],
                stockProductsBase=stock,income=total('incomeMinor'),expenses=total('spendingMinor'),investment=total('investmentMinor'),
                output=total('outputUnits'),paidUnits=total('productSalesUnits'),sales=total('productSalesMinor'),paidEvents=len(sales),
                internal=total('internalSalesMinor'),external=total('externalSalesMinor'),imports=total('importsMinor'),
                processingEstimate=sum(r['processingEstimate'] for r in accounting if r['actor']==a),
                lineTicks=total('lineTicks'),advanced=total('advancedTicks'),points=total('workPoints'),
                activity=percent(total('advancedTicks'),total('lineTicks')),capacity=percent(total('workPoints'),100*total('lineTicks')),
                idle=json.dumps(idle,sort_keys=True),longestLineHalt=max((u['idle']['longest'] for u in units),default=0),
                lastBatch=made[-1]['tick'] if made else None,reason=plants[-1]['currentReason'] if plants else None,
                machineUnits=total('machineUnits'),manualUnits=total('manualUnits'),transportCycles=sum(t['cycles'] for t in trucks),
                delivered=sum(t['delivered'] for t in trucks),ownerBusy=ticks-total('ownerIdleTicks'),
                harvestTicks=total('ownerHarvestTicks'),noGoal=reasons[a]['NoFeasibleGoal'] if versions[a]=='V1' else None,
                reviewWait=sum(n for k,n in reasons[a].items() if k not in ('ActiveJobOrSaleHold','AwaitingValidation','ReviewScheduled')) if versions[a]=='V2' else None,
                crises=crises,recovered=recovered,recoveryPct=percent(recovered,crises))
            stats.append(result)
            tables['participants'].append(result)
    phases={x['phase']:x for x in get('host-profile')['phases']}
    def cost(name):
        p=phases.get(name)
        return round(1000*p['milliseconds']/p['calls'],3) if p and p['calls'] else None
    added=lambda k:sum(r[k] for r in stats)
    money=world['initialMoneyMinor']+world['externalMoneyInMinor']-world['externalMoneyOutMinor']
    assert money==sum(x['balanceMinor'] for x in world['accounts'])
    ledger=samples[-1]['community']
    assert ledger['error']==0 and samples[-1]['tick']==ticks
    tables['experiments'].append(dict(run=key,ticks=ticks,seed=manifest['seed'],players=len(people),
        **{k:added(k) for k in ('capital','cash','income','expenses','output','sales','paidEvents','paidUnits','inventory','stockProductsBase',
            'investment','processingEstimate','internal','external','imports','manualUnits','machineUnits','transportCycles','delivered',
            'ownerBusy','crises','recovered','lineTicks','advanced','points')},
        cityCapital=samples[-1]['cityCapitalMinor'],activeAtEnd=samples[-1]['activeProductions'],
        money=money,treasury=ledger['treasury'],treasuryChange=ledger['treasury']-samples[0]['community']['treasury'],
        outputPer1000=round(added('output')*1000/ticks,2),activity=percent(added('advanced'),added('lineTicks')),
        capacity=percent(added('points'),100*added('lineTicks')),recoveryPct=percent(added('recovered'),added('crises')),
        employment=percent(sum(v['employedTicks'] for v in diag['phases'].values()),sum(w['populationTicks'] for w in windows)),
        plants=sum(r['level']>0 for r in stats),developing=sum(bool(r['level']>1 or r['vehicles']) for r in stats),
        simulationSeconds=round(progress['simulationSeconds'],3),elapsedSeconds=round(progress['elapsedSeconds'],3),
        policyMs=phases['policy']['milliseconds'],policyUs=cost('policy'),strategicUs=cost('v2-strategy'),operationalUs=cost('v2-operations'),
        peakBytes=progress['peakWorkingSetBytes'],archiveBytes=(root/NAME).stat().st_size,
        rejected=sum(r['rejected'] for r in tables['decision-summary'] if r['run']==key),
        blocked=sum(r['blockedTrips'] for r in tables['decision-summary'] if r['run']==key)))
    return dict(id=key,commit=manifest['commit'],seed=manifest['seed'],scenario=manifest['scenarioId'],
        economy=manifest['economyProfileId'],ticks=ticks,controllers=versions,runtime=manifest['runtimeVersion'],
        configHash=manifest['configHash'],stateHash=summary['stateHash'],controllerStateHash=summary['controllerStateHash'],
        diagnosticsSha256=hashlib.sha256((root/'economy-diagnostics.json').read_bytes()).hexdigest())


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder',type=Path)
    parser.add_argument('output',type=Path)
    args=parser.parse_args()
    args.output.mkdir(exist_ok=True,parents=True)
    tables=defaultdict(list)
    manifest=[summarize('M'+str(i),args.folder,tables) for i in range(1,6)]
    for run in manifest:
        assert all(v==('V1' if run['id'] in ('M1','M3') or run['id']=='M5' and i%2 else 'V2')
                   for i,v in run['controllers'].items())
    for name,rows in tables.items():
        write_csv(args.output/(name+'.csv'),rows)
    save(args.output/'manifest.json',manifest)
    pairs=[]
    for i in (0,2):
        assert manifest[i]['configHash']==manifest[i+1]['configHash']
        a,b=tables['experiments'][i:i+2]
        assert a['ticks']==b['ticks'] and a['seed']==b['seed']
        changes={}
        for k in a:
            if isinstance(a[k],(float,int)) and isinstance(b[k],(float,int)):
                delta=round(b[k]-a[k],4)
                changes[k]=dict(delta=delta,relativePct=percent(delta,abs(a[k])))
        pairs.append(dict(control=a['run'],experiment=b['run'],changes=changes))
    groups={}
    for run in tables['experiments']:
        for version in ('V1','V2'):
            rows=[r for r in tables['participants'] if r['run']==run['run'] and r['version']==version]
            if rows:
                groups[run['run']+version]={field:dict(median=median(values),low=min(values),high=max(values),total=sum(values))
                    for field in ('capital','cash','output','sales','activity','capacity','processingEstimate','longestLineHalt')
                    if (values:=[r[field] for r in rows if r[field] is not None])}
    save(args.output/'comparison.json',dict(pairs=pairs,groups=groups))


if __name__=='__main__':
    main()

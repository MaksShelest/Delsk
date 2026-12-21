"""Сверка Normal. Повтор TQ публикуется отдельно, в оценку города входит единожды."""
from collections import defaultdict, Counter
import csv
from pathlib import Path
import json
import sys
from series import PLAN, DOC, read, save, used, sha
import report
from report import records, digest, compact, Archive, NAME
from research_operating import SALES

KINDS={**report.KINDS,'entrepreneur-v2-recovery-6311':'V2R6311',
       'entrepreneur-v2-economic-6311':'V2E6311','entrepreneur-v2-rule-6311':'V2F6311'}


def write(path,rows):
    if not rows: return
    with path.open('w',newline='') as stream:
        writer=csv.DictWriter(stream,fieldnames=list(dict.fromkeys(k for row in rows for k in row)),lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def timings(run,k,tables):
    profile=read(run/'host-profile.json')
    distributions={x['phase']:x for x in profile.get('distributions',[])}
    for phase in profile['phases']:
        name=phase['phase']
        if name.startswith('v2-') or name in ('observations','decision-barrier','economy-observation','policy','core-step'):
            n=phase['calls']
            tables['phases'].append(dict(run=k,**phase,meanUs=round(1000*phase['milliseconds']/n,3),
                bytesPerCall=round(phase['allocatedBytes']/n,1),
                **{f:distributions.get(name,{}).get(f) for f in ('count','p50Us','p95Us','p99Us','maxUs')}))
    return profile.get('minAvailable',{})


def turn_outcomes(run,k,tables,events):
    with Archive(run/NAME) as archive:
        for index in archive.find():
            turn=json.loads(archive.line(index,False))
            d=turn['decision']
            detail=d.get('business') or {}
            review=detail.get('review','')
            if review.startswith('Investment '):
                tables['timing'].append(dict(run=k,actor=turn['actor']['value'],goal=d['goal'],**json.loads(review[11:])))
            if not review.startswith('E631 '): continue
            c=json.loads(review[5:])
            t=c['tick']
            i=c['actor']
            assert turn['tick']==t and turn['actor']['value']==i
            p=c[{'P2':'second','P3':'wait'}.get(c['selected'],'first')]
            horizon=c['horizon']
            own=[e for e in events[i] if t<e['tick']<=t+horizon]
            product=[e for e in own if e['itemId']==c['item']]
            def first(kind):
                return next((e['tick']-t for e in product if e['type']==kind),None)
            request=first('CapitalSaleRequested')
            sales=[e for e in product if e['type'] in SALES and e['amountMinor']>0]
            arrived=[e['tick']-t for e in own if e['type']=='MovementArrived' and request and e['tick']-t<request]
            tables['conflicts'].append(dict(run=k,tick=t,actor=i,item=c['item'],choice=c['selected'],reason=c['reason'],
                supply=c['supply'],deadline=c['deadline'],horizon=horizon,censored=int(t+horizon>6000),
                predictedArrival=p['firstArrival'],arrival=arrived[-1] if arrived else None,request=request,
                predictedFirst=p.get('firstPaidAt'),predictedLast=p['paidAt'],allocation=first('CapitalSaleSettled'),
                firstPaid=sales[0]['tick']-t if sales else None,lastPaid=sales[-1]['tick']-t if sales else None,
                gross=p['gross'],paid=sum(e['amountMinor'] for e in sales),batch=first('ProductionCompleted'),
                units=p['units'],sold=sum(e['quantity'] for e in sales),contested=p['contested'],
                firstFlow=c['first']['flow'],secondFlow=c['second']['flow'],
                rejection=sum(e['type']=='CommandRejected' for e in own)))


def analyze(root,k,tables):
    folder=root/k
    run=folder/'run'
    info=report.summarize(k,root,tables,extra_v2=tuple(kind for kind, version in KINDS.items() if version != "V1"))
    report.enrich(run,k,tables)
    meta=read(run/'manifest.json')
    assert not meta['developerBuild'] and not meta['researchModified']
    cfg=read(run/'resolved-settings.json')
    actors=cfg.pop('controllers')
    settings=[c['state']['settings'] for c in actors]
    initial=next(records(run/'economy-samples.jsonl'))
    for field in ('laborAssessedAt','fundedJobs'):
        assert initial.pop(field,None) is None
    cost=read(folder/'cost.json')
    seed,count,group,length=cost['spec']
    assert [info['seed'],len(settings),info['ticks']]==[seed,count,length]
    assert info['commit']==cost['revision'] and not cost['exit']
    assert info['scenario']=='long_tract_v3' and info['economy']=='real-economy-v1-8'
    controllers={c['actor']['value']:c for c in read(run/'controllers.json')}
    versions={a:KINDS[c['kind']] for a,c in controllers.items()}
    for c in actors:
        assert versions[c['state']['settings']['actorId']]==group==KINDS[c['kind']]
    info.update(controllers=versions,scenarioSha256=digest(read(run/'scenario.json')),settingsSha256=digest([cfg,settings]),
                t0Sha256=digest(initial),dlls=cost['dlls'],wallSeconds=cost['seconds'],peakKiB=cost['peakKiB'],
                inputs={p.name:sha(p) for p in (folder/'profiles/real-v1-8.json',folder/'game.json',
                    folder/'controllers.json') if p.exists()},
                files={name:sha(run/name) for name in ('commands.jsonl','events.jsonl','controllers.json')})
    minima=timings(run,k,tables)
    diag=read(run/'economy-diagnostics.json')
    cash=defaultdict(list)
    with (run/'agents.csv').open() as stream:
        for row in csv.DictReader(stream):
            cash[int(row['actor_id'])].append(int(row['cash_minor']))
    events=defaultdict(list)
    for e in records(run/'events.jsonl'):
        a=(e['actorId'] or {}).get('value')
        if a and (e['type'] in SALES or e['type'] in ('ProductionCompleted','MovementArrived','CapitalSaleRequested',
                'CommandRejected','ImportPurchased','VehicleCatalogRequested','VehiclePurchaseRequested','VehiclePurchased',
                'VehicleNotAllocated','EquipmentPlaced','VehicleAssigned','RouteConfigured','RecipeChanged')):
            events[a].append(e)
    people=[p for p in tables['participants'] if p['run']==k]
    settlements=read(run/'final-state.json')['settlements']
    made={r['outputItem'] for r in read(run/'scenario.json')['recipes']}
    for p in people:
        a=p['actor']
        p['version']=versions[a]
        assert len(cash[a])==length
        history=[w['actors'][str(a)] for w in diag['industrial']['windows']]
        received=[r for r in settlements if r['seller']['value']==a]
        p.update(minBalance=min(cash[a]),minAvailable100=min(r['availableMinor'] for r in history),
            minAvailable=minima.get(str(a)),lostOrders=sum(r['requested']>r['accepted'] for r in received),
            unfilled=sum(r['requested']-r['accepted'] for r in received))
        memory=json.loads(controllers[a]['stateJson']).get('memory',{})
        l=next(x for x in tables['logistics'] if x['run']==k and x['actor']==a)
        trucks=[x for x in diag['transport'] if x['actor']==a]
        l.update(**{n:sum(r[n] for r in trucks) for n in ('legs','loadingTicks','unloadingTicks')})
        goods=defaultdict(Counter)
        for e in events[a]:
            n=e['type']
            if n=='ProductionCompleted':
                goods[e['itemId']]['produced']+=e['quantity']
            elif n in SALES and e['itemId'] in made and e['amountMinor']>0:
                goods[e['itemId']].update(sold=e['quantity'],paid=e['amountMinor'])
            elif n=='ImportPurchased':
                goods[e['itemId']].update(imports=e['quantity'],spent=e['amountMinor'])
            elif n.startswith(('Vehicle','Equipment','Route','Recipe')):
                tables['lifecycle'].append(dict(run=k,actor=a,tick=e['tick'],kind=n,item=e['itemId'],
                    asset=e['entityId'],cost=e['amountMinor'],detail=e['reasonCode']))
        for item,counts in sorted(goods.items()):
            tables['goods'].append(dict(run=k,actor=a,industry=p['industry'],item=item,
                **{n:counts[n] for n in ('produced','sold','paid','imports','spent')}))
        assert sum(x['paid'] for x in goods.values())==p['sales']
        if ledger:=memory.get('economy'):
            stats=ledger['stats']
            if k=='T4':
                # Здесь подключён исключительно Stats. Обычные продажи уже проверены в summarize.
                assert ledger['receipts']==ledger['payments']==0
            else:
                assert ledger['receipts']==sum(s['minor'] for s in memory['sales'])
            tables['control'].append(dict(run=k,actor=a,policy=versions[a],
                **{n:ledger[n] if k!='T4' else None for n in ('payments','receipts','sharedPayments')},
                **{n:stats[n] for n in ('calls','conflicts','switched','continued','completed','cancelled','late',
                    'failedSupply','forecasts','errors','absoluteError','dropped')},
                **{n:ledger.get('recovery',{}).get(n) for n in ('evaluations','started','postponed','abandoned')},
                pending=len(stats['pending']),active=int(stats['active'] is not None),
                fallbacks=compact(stats['fallbacks']),failures=compact(stats['failures'])))
        for project in memory.get('investments',[]):
            entry=project.get('entry') or {}
            tables['assets'].append(dict(run=k,actor=a,**{n:project[n] for n in
                ('goal','item','model','started','requested','deployed','useful','paidAfterUse','status','actualCost','cost','forecast','horizon')},
                **(project.get('evidence') or {}),**{'plan'+n:v for n,v in entry.items()}))
    exp=tables['experiments'][-1]
    for n in ('minAvailable100','minAvailable','minBalance'):
        exp[n]=min((p[n] for p in people if p[n] is not None),default=None)
    other=sorted(people,key=lambda p:(-p['capital'],p['actor']))[2:]
    exp.update(restSales=sum(p['sales'] for p in other),restFlow=sum(p['operatingCash'] for p in other),
        unfilled=sum(p['unfilled'] for p in people),lostOrders=sum(p['lostOrders'] for p in people),
        ticksPerSecond=round(length/exp['simulationSeconds'],2))
    changes=[x for x in tables['control'] if x['run']==k]
    exp['switches']=sum(x['switched'] for x in changes) if changes else None
    if k[-1]=='F':
        exp['switches']=sum(r.startswith('A2,') and r.endswith(',True') for r in (folder/'log').read_text().splitlines())
    if group in ('V2P631','V2R6311','V2E6311','V2F6311'):
        turn_outcomes(run,k,tables,events)
    print(k,*(exp[n] for n in ('capital','sales','operatingCash','switches','machineUnits','transportCycles')),flush=True)
    return info


def main(root,old,ancient,out):
    refs=read(DOC.parent/'e6-3-1/data/manifest.json')
    for file,value in refs['inputs'].items(): assert sha(Path(file))==value
    data=defaultdict(list)
    runs={}
    archive=[s+m for s in 'TUHN' for m in 'ABCFP']
    keys=archive+PLAN['isolation']+PLAN['contrast']+PLAN['repeat']+PLAN['confirm']
    for k in keys:
        parent=ancient if k in refs['reuse'] else old if k in archive else root
        info=analyze(parent,k,data)
        runs[k]=info
        if k in archive:
            for field in ('configHash','stateHash','controllerStateHash','diagnosticsSha256','scenarioSha256',
                          'settingsSha256','t0Sha256','files','runtime','dlls'):
                assert info[field]==refs['runs'][k][field],(k,field)
        if k[-1]=='F': assert info['dlls']==refs['runs']['TF']['dlls']
    for s in PLAN['sets']:
        for field in ('configHash','scenarioSha256','settingsSha256','t0Sha256','runtime'):
            assert len({runs[x][field] for x in keys if x[0]==s})==1,(s,field)
    for left,right in [('TB','T1'),('T3','T5'),('TX','TQ')]:
        for field in ('stateHash','diagnosticsSha256'): assert runs[left][field]==runs[right][field]
        for file in ('commands.jsonl','events.jsonl'): assert runs[left]['files'][file]==runs[right]['files'][file]
    report.KINDS.update(KINDS)
    report.PLAN=read(DOC.parent/'e6-3-1/data/design.json')
    report.collect(data)
    for name in ('experiments','participants','industries','windows','logistics','decision-summary','recovery-cases',
                 'assets','control','conflicts','city','speed','phases','timing','goods','lifecycle'):
        write(out/(name+'.csv'),data[name])
    assert used(root)<=PLAN['limit']
    save(out/'manifest.json',dict(used=used(root),inputs=refs['inputs'],pairs=sum(read(p)['cost'] for p in root.glob('pairs/*/cost.json')),
                                  archive=archive,runs=runs))


if __name__=='__main__':
    main(*map(Path,sys.argv[1:]))

"""E6.3. Сравнение завершённых запусков, без моделирования и обращения к ZIP владельца."""
import argparse
from collections import Counter, defaultdict
import hashlib
import json
from pathlib import Path
from statistics import median

from e62_results import read, records, save, summarize, write_csv, percent
from e63_run import MATRIX
from e63_finish import results as branch_results
from research_migration import migration_rows
from research_windows import snapshot_detail

PAIRS = (('R1','R2','R3'),('R4','R5','R6'),('R7','R8'),('R9','R10'))
PROBES = ('P1','P2','P3','P4')
MEASURES = ('capital','sales','output','cash','operatingCash','expenses','inventory','investment',
            'imports','external','internal','manualUnits','machineUnits','delivered','batches','extraWorking',
            'noInputs','noBoxes','noSpace','elsewhere','lineTicks','advanced','points','crises','recovered')
BUDGET = {'ProvincialOperatingReserve','ProvincialParcelGrant','ProvincialConstructionGrant'}


def compact(row):
    return json.dumps(row,sort_keys=True,ensure_ascii=False,separators=(',',':'))


def digest(row):
    return hashlib.sha256(compact(row).encode()).hexdigest()


def roster(root, run, info):
    world = read(root/'scenario.json')
    settings = read(root/'resolved-settings.json')
    policies = [p['state']['settings'] for p in settings.pop('controllers')]
    initial=next(records(root/'economy-samples.jsonl'))
    assert initial['tick']==0
    # В прежней схеме нет двух nullable-полей до первой оценки.
    for field in ('laborAssessedAt','fundedJobs'):
        assert initial.pop(field,None) is None
    info.update(scenarioSha256=digest(world),settingsSha256=digest([settings,policies]),
                t0Sha256=digest(initial))
    cost = read(root.parent/'cost.json')
    seed,count,policy,ticks = MATRIX[run] if run in MATRIX else cost['spec']
    assert [info['seed'],len(policies),info['ticks']]==[seed,count,ticks]
    assert info['commit']==cost['revision'] and not cost['exit']
    assert info['scenario']=='long_tract_v3' and info['economy']=='real-economy-v1-8'
    for i,version in info['controllers'].items():
        assert version==(policy if policy.startswith('V') else 'V2' if (i%2==1)==(policy=='odd2') else 'V1')
    info.update(dlls=cost['dlls'],wallSeconds=cost['seconds'],peakKiB=cost['peakKiB'])


def historical_demand(root, tables, ticks):
    # В R2 нет смены отраслей, найм каждой производственной группы ограничен рецептом.
    # До явного выбора муки используем верхнюю границу по всей отрасли food.
    world=read(root/'final-state.json')
    staff={r['id']:r['requiredStaff'] for r in read(root/'scenario.json')['recipes']}
    caps={g['id']['value']:g['capacity'] for g in world['employmentGroups']}
    recipe={w['groupId']['value']:w['recipeId'] for p in world['enterprises'] for w in p['workshops']}
    for g,r in recipe.items():
        caps[g]=min(caps[g],staff[r])
    ready=defaultdict(set)
    for e in records(root/'events.jsonl'):
        if e['type']=='RecipeChanged':
            assert e['reasonCode']=='mill_flour' and recipe[e['entityId']]=='mill_flour'
            caps[e['entityId']]=9
        if e['type']=='EmploymentAssessed' and e['reasonCode']=='Ready':
            ready[e['tick']].add(e['entityId'])
    for t in range(180,ticks+1,180):
        total=sum(caps[g] for g in ready[t])
        sustained=sum(caps[g] for g in ready[t]&ready[t-10])
        tables['R2-labor-bound'].append(dict(tick=t,readyMax=total,sustainedMax=sustained))


def performance(root, run, diag, tables, result):
    phases={x['phase']:x for x in read(root/'host-profile.json')['phases']}
    result.update(hashMs=phases['state-hash']['milliseconds'],cpuSeconds=round(read(root/'run-progress.json')['cpuSeconds'],3),
                  economyMs=phases['economy-observation']['milliseconds'],
                  saveDiagnosticsMs=phases['save-diagnostics']['milliseconds'],
                  stateBytes=sum(r['policyBytes'] for r in tables['decision-summary'] if r['run']==run),
                  migrationBytes=sum(len(compact(w['migration']).encode()) for w in diag['industrial']['windows']
                                     if w.get('migration')))
    previous=(0,0)
    for row in records(root/'performance.jsonl'):
        tick=row['tick']
        if tick-previous[0]<1000 and tick!=result['ticks'] or tick<=previous[0]:
            continue
        elapsed=row['simulationSeconds']-previous[1]
        tables['speed'].append(dict(run=run,start=previous[0],end=tick,seconds=round(elapsed,3),
                                    ticksPerSecond=round((tick-previous[0])/elapsed,2)))
        previous=tick,row['simulationSeconds']


def transport(run, actor, diag, memory, windows):
    trucks=[t for t in diag['transport'] if t['actor']==actor]
    cycles=[c for c in diag['routeCycles'] if c['actor']==actor]
    trips=[c for c in cycles if c['status']=='completed' and not c['partial'] and c['delivered']]
    def total(key):
        return sum(t[key] for t in trucks)
    supplies=memory.get('supplies',[])
    measured=sum(h['trips'] for h in supplies if 'absoluteError' in h)
    reasons=Counter()
    for t in trucks:
        reasons.update(t['reasons'])
    return dict(run=run,actor=actor,**{k:total(k) for k in ('cycles','urgentTrips','delivered','loaded','payroll',
        'queue','awaitingStock','awaitingSpace','driverShortage','budgetShortage','replans','distance','empty')},
        utilizationPct=percent(total('work'),total('potential')),
        loadPct=percent(total('departureVolume'),total('departureCapacity')),
        urgentPct=percent(total('urgentTrips'),total('cycles')),productive=len(trips),
        interrupted=sum(c['status']=='interrupted' for c in cycles),
        medianTripTicks=median([c['end']-c['start'] for c in trips]) if trips else None,
        measuredOwnerTrips=measured or None,
        meanOwnerTicks=round(sum(h['totalTicks'] for h in supplies)/measured,2) if measured else None,
        ownerMAE=round(sum(h['absoluteError'] for h in supplies)/measured,2) if measured else None,
        work=total('work'),potential=total('potential'),departureVolume=total('departureVolume'),
        departureCapacity=total('departureCapacity'),soldTrips=sum(c['sold']>0 for c in cycles),
        receivedUnits=sum(c['delivered'] for c in trips),ownerTicks=sum(h.get('totalTicks',0) for h in supplies) or None,
        ownerError=sum(h['absoluteError'] for h in supplies) if measured else None,
        reasons=compact(reasons),**{k:sum(r[k] for r in windows) for k in ('equipmentTicks','equipmentWorkTicks',
        'ownerHarvestTicks','ownerTravelTicks','ownerLoadedTicks','ownerDrivingTicks','logisticsMinor')})


def aggregate(rows):
    return {k:sum(r[k] for r in rows) for k in MEASURES}


def enrich(root, run, tables):
    people=[p for p in tables['participants'] if p['run']==run]
    result=tables['experiments'][-1]
    diag=read(root/'economy-diagnostics.json')
    windows=diag['industrial']['windows']
    models={p['actor']['value']:json.loads(p['stateJson']) for p in read(root/'controllers.json')}
    outputs=Counter()
    for e in records(root/'events.jsonl'):
        if e['type']=='ProductionCompleted':
            outputs[e['actorId']['value'],e['itemId']]+=e['quantity']
    for p in people:
        a=p['actor']
        rows=[w['actors'][str(a)] for w in windows]
        causes=Counter()
        for w,r in zip(windows,rows):
            causes.update(r['idleCauses'])
            tables['windows'].append(dict(run=run,actor=a,start=w['startTick'],end=w['endTick'],
                **{k:r[k] for k in ('lineTicks','advancedTicks','workPoints','batches','outputUnits',
                    'productSalesMinor','availableMinor','incomeMinor','spendingMinor','investmentMinor','machineUnits',
                    'manualUnits','starvedTicks','starvedWithStock')},idle=compact(r['idleCauses'])))
        grants=sum(e['minor'] for e in diag['payments'] if e['to']==f'actor-{a}' and e['reason'] in BUDGET)
        extra=[u for u in diag['units'] if u['actor']==a and u['kind']=='workshop' and u['id']!=u['enterprise']]
        p.update(operatingCash=p['income']-p['expenses']+p['investment']-grants,grants=grants,
                 batches=sum(w['batches'] for w in rows),products=compact({i:n for (x,i),n in outputs.items() if x==a}),
                 extraWorking=sum(u['advancedTicks']>0 for u in extra),extraTicks=sum(u['advancedTicks'] for u in extra),
                 noInputs=json.loads(p['idle']).get('NoInputs',0),noBoxes=causes['NoBoxes'],
                 noSpace=causes['NoOutputSpace'],elsewhere=causes['InputsElsewhere'],causes=compact(causes))
        memory=models[a].get('memory',{})
        tables['logistics'].append(transport(run,a,diag,memory,rows))
        if run in ('R3','R6','R8','R9','R10') and p['version']=='V2':
            for project in memory['investments']:
                tables['projects'].append(dict(run=run,actor=a,**project))
        availability=defaultdict(dict)
        for r in diag['availability']:
            if r['actor']==a:
                availability[r['enterprise'],r['item']][r['tick']]=r
        for (plant,item),values in sorted(availability.items()):
            tables['components'].append(dict(run=run,actor=a,plant=plant,item=item,samples=len(values),
                **{k:sum(r[k]>0 for r in values.values()) for k in ('input','machines','inTransit','waiting','orderable',
                    'importUnits','ownFree')},full=sum(r['outputFreeVolume']==0 for r in values.values())))
    for industry in sorted({p['industry'] for p in people}):
        rows=[p for p in people if p['industry']==industry]
        tables['industries'].append(dict(run=run,industry=industry,count=len(rows),**aggregate(rows)))
    for version in sorted({p['version'] for p in people}):
        rows=[p for p in people if p['version']==version]
        tables['cohorts'].append(dict(run=run,version=version,count=len(rows),**aggregate(rows)))
    samples=list(records(root/'economy-samples.jsonl'))
    end=samples[-1]
    money=snapshot_detail(diag,samples[0]['community']['treasury'])['treasury']
    assert money['residual']==0
    capitals=sorted(p['capital'] for p in people)
    result.update(aggregate(people))
    result.update(median=median(capitals),topTwoPct=percent(sum(capitals[-2:]),sum(capitals)),rest=sum(capitals[:-2]),
                  publicStaff=sum(end['community']['data']['jobs']),**{k:end.get(k) for k in ('population','employed',
                  'unemployed','potentialCapacity','fundedJobs','fundedVacancies')},arrivals=end['population']-samples[0]['population'],
                  tax=money['tax'],regularIn=money['tax']+money['regularExTax'],regularOut=money['salary']+money['social'],
                  regularPct=percent(money['tax']+money['regularExTax'],money['salary']+money['social']))
    for row in migration_rows(windows):
        decisions=row.pop('decisions')
        tables['migration'].append(dict(run=run,**row))
        assert all(c['checked'] for c in decisions)
    for start in range(0,end['tick'],1000):
        s=min((s for s in samples if s['tick']>=min(start+1000,end['tick'])),key=lambda s:s['tick'])
        tables['city'].append(dict(run=run,**{k:s.get(k) for k in ('tick','cityCapitalMinor','treasuryBalanceMinor',
            'population','employed','unemployed','potentialCapacity','fundedJobs','fundedVacancies','produced','harvested')}))
    if run=='R2':
        historical_demand(root,tables,end['tick'])
    performance(root,run,diag,tables,result)


def main(root,out):
    info={}
    data=defaultdict(list)
    for key in (*MATRIX,*PROBES):
        folder=root/key/'run'
        results=data if key in MATRIX else defaultdict(list)
        info[key]=summarize(key,root,results)
        roster(folder,key,info[key])
        if key in MATRIX:
            enrich(folder,key,data)
        else:
            data['probes'].append(results['experiments'][0])
        print(key,info[key]['ticks'],flush=True)
    for group in PAIRS:
        for field in ('configHash','scenarioSha256','settingsSha256','t0Sha256','runtime'):
            assert len({info[k][field] for k in group})==1,(group,field)
    for keys in (('R1','R2','R4','R5','R7'),('R3','R6','R8','R9','R10')):
        assert all(info[k]['dlls']==info[keys[0]]['dlls'] for k in keys)
    for k in ('R3','R6','R8','R9','R10'):
        assert sum(r['arrivals'] for r in data['migration'] if r['run']==k)==next(
            r['arrivals'] for r in data['experiments'] if r['run']==k)
    out.mkdir(exist_ok=True,parents=True)
    m3=next(m for m in read(Path('docs/research/e6-2/manifest.json')) if m['id']=='M3')
    assert all(info['R4'][k]==m3[k] for k in ('stateHash','controllerStateHash','configHash','diagnosticsSha256'))
    finals=list(branch_results(root))
    save(out/'branches.json',finals)
    save(out/'manifest.json',dict(groups=PAIRS,matrix=MATRIX,probes=PROBES,runs=info,
        finalBranches='branches.json',finalRevision=finals[0]['revision'],
        fullTicks=sum(info[k]['ticks'] for k in MATRIX),probeTicks=sum(info[k]['ticks'] for k in PROBES),
        forkTicks=sum(f['end']-f['start'] for f in finals),
        ticks=sum(v['ticks'] for v in info.values())+sum(f['end']-f['start'] for f in finals)))
    for name in sorted(data.keys()-{'line-windows','time-windows'}):
        if data[name]:
            write_csv(out/(name+'.csv'),data[name])


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    parser.add_argument('out',type=Path)
    args=parser.parse_args()
    main(args.root,args.out)

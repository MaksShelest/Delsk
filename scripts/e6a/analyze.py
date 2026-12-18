"""Независимая сверка M1–M6. Из корня репозитория, после успешного экспорта Runner."""
from collections import Counter, defaultdict
import csv
import hashlib
import json
from pathlib import Path
import statistics
import sys
from worlds import CASES, RUNNER

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from research_operating import SALES, operating_rows

BASE = '071953af76c1c8d540c96cfa1a0f0615818d1134'
ROOT = Path(sys.argv[1])
OUT = Path(sys.argv[2])
OUT.mkdir(exist_ok=True,parents=True)

def sha(path):
    with open(path,'rb') as stream:
        return hashlib.file_digest(stream,'sha256').hexdigest()

def read(path):
    return json.loads(path.read_text(encoding="utf-8"))

def lines(path):
    with path.open(encoding='utf-8') as stream:
        for line in stream:
            yield json.loads(line)

def write(name,rows):
    with (OUT/name).open('w',encoding='utf-8',newline='') as stream:
        table = csv.DictWriter(stream, list(rows[0]), lineterminator='\n')
        table.writeheader()
        table.writerows(rows)

def pct(a,b):
    return round(a*100/b,4) if b else None

counts = """lineTicks advancedTicks workPoints starvedTicks starvedWithStock manualUnits machineUnits
    outputUnits productSalesUnits productSalesMinor investmentMinor incomeMinor spendingMinor payrollMinor
    energyMinor logisticsMinor importsMinor ownerTravelTicks ownerLoadedTicks ownerHarvestTicks ownerHandlingTicks
    ownerSaleTicks ownerDrivingTicks productionStaffTicks productionWorkingTicks fullStaffTicks""".split()
extra = 'enabledTicks openOrderTicks openOrderAdvancedTicks'.split()
def totals(rows):
    t = {key:sum(a[key] for a in rows) for key in counts}
    for key in extra:
        t[key] = sum(v[key] for a in rows for v in a['lines'].values())
    for key in ['NoStaff','NoInputs','NoMoney','UserPaused','NoOutputSpace','NoBoxes']:
        t[key] = sum(a['idleReasons'].get(key,0) for a in rows)
    t.update(activePct=pct(t['advancedTicks'],t['lineTicks']), enabledPct=pct(t['advancedTicks'],t['enabledTicks']),
             nominalPct=pct(t['workPoints'],100*t['lineTicks']), starvedPct=pct(t['starvedTicks'],t['lineTicks']),
             harvest=t['machineUnits']+t['manualUnits'])
    return t

def verify(state,summary,diag):
    money = sum(a['balanceMinor'] for a in state['accounts'])
    assert money == state['initialMoneyMinor']+state['externalMoneyInMinor']-state['externalMoneyOutMinor']
    assert all(a['availableMinor']>=0 and a['reservedMinor']>=0 for a in state['accounts'])
    physical = Counter()
    for inv in state['inventories']:
        assert 0<=inv['occupiedVolume']<=inv['capacity']-inv['reservedCapacity']
        for s in inv['stock']:
            assert 0<=s['reserved']<=s['quantity']
            physical[s['itemId']] += s['quantity']
        for s in inv.get('overflow') or ():
            physical[s['itemId']] += s['quantity']
    for f in state['flows']:
        supply = sum(f.get(k,0) for k in ('initial','harvested','produced','imported','constructionRecovered','provincialSupplied'))
        use = sum(f.get(k,0) for k in ('recipeInput','constructionInput','lost','exported','finalUse'))
        assert supply-use==physical.pop(f['itemId'],0)
    assert not +physical
    private = sum(g['headcount'] for g in state['employmentGroups'])
    public = sum(diag['community'][-1]['city']['data']['jobs'])
    assert state['population']==private+public+state['unemployed']
    assert summary['stateHash']==diag['stateHash'] and summary['tick']==diag['observedTicks']==diag['tick']

def scan(name):
    area, rev, seed, npc, end = CASES[name]
    folder = ROOT/name/'run'
    def get(file): return read(folder/(file+'.json'))
    manifest, summary, setup = get('manifest'), get('summary'), get('resolved-settings')
    state, scenario, diag = get('final-state'), get('scenario'), get('economy-diagnostics')
    assert summary['status']==diag['status']=='succeeded' and get('export-complete')['complete']
    assert manifest['cleanComparisonEligible'] and not manifest['researchModified']
    assert summary['tick']==end and manifest['seed']==seed and manifest['npcCount']==npc
    assert manifest['difficulty']=='Medium' and manifest['economyProfileId']==f'real-economy-v1-{rev}'
    assert manifest['mapId']==area.replace('-','_')
    assert len(setup['controllers'])==npc+1
    for control in setup['controllers']:
        settings=control['state']['settings']
        assert settings['cashReserveMinor']==6000 and settings['decisionIntervalTicks']==5
    verify(state,summary,diag)
    inputs={e['inputId']['value'] for e in state['enterprises']}
    units={i['id']:i['unitVolume'] for i in scenario['items']}
    windows=diag['industrial']['windows']
    first=defaultdict(dict)
    def mark(actor,key,tick): first[actor].setdefault(key,tick)
    stats=defaultdict(Counter)
    recurring=set()
    deliveries=Counter()
    ledger=Counter()
    chronology=defaultdict(list)
    events=Counter()
    reasons=Counter()
    failures=defaultdict(list)
    activity=[]
    commands={r['command']['commandId']:r['command'] for r in lines(folder/'commands.jsonl')}
    pending={}
    for e in lines(folder/'events.jsonl'):
        tick, kind, item, qty, entity = (e[k] for k in ['tick','type','itemId','quantity','entityId'])
        actor=(e.get('actorId') or {}).get('value',0)
        amount=e['amountMinor']
        if kind in SALES or kind in ('ProductionCompleted','BoxesUsed','MaintenanceUsed'):
            ledger[max(0,(tick-1)//100)*100,actor,kind,item]+=qty
        events[kind]+=1
        if kind=='CommandRejected':
            reasons[e['reasonCode']]+=1
            action=commands[e['commandId']]['action']
            cell=action['target']
            key=(actor,e['reasonCode'],action['kind'],cell['x'],cell['z'])
            failures[key].append(tick)
        if not actor:
            continue
        a=stats[actor]
        if kind in ('RouteConfigured','RouteCompleted','UrgentDispatch','EquipmentPurchased',
                    'EquipmentPlaced','ResourcePurchased','ShopPurchase'):
            activity.append((actor,tick,kind,amount,e['reasonCode']))
        if kind in ('ProductionBatchStarted','HandcartPurchased','EquipmentPurchased','RecurringRoute','RouteConfigured','RouteCompleted'):
            mark(actor,kind,tick)
        if kind=='ProductionCompleted':
            a['output']+=qty
            chronology[actor].append((tick,qty,0,0))
        if kind=='ShopPurchase':
            a['localMinor']+=amount
            a['buys']+=1
        if kind in ('StockTransferred','RouteUnloaded'):
            dest=int(e['reasonCode']) if kind=='RouteUnloaded' and e['reasonCode'].isdigit() else entity
            if dest in inputs:
                auto=kind=='RouteUnloaded'
                volume=units[item]*qty
                a['autoVolume' if auto else 'handVolume']+=volume
                chronology[actor].append((tick,0,volume if auto else 0,0 if auto else volume))
                if auto and qty>0:
                    mark(actor,'firstUnload',tick)
                    pending[entity]['delivered']+=volume
        if kind=='RouteConfigured':
            deliveries[entity]=0
            recurring.discard(entity)
            pending[entity]=Counter()
        if kind=='RecurringRoute':
            recurring.add(entity)
        if kind=='UrgentDispatch':
            pending[entity]['urgent']+=1
        if kind=='RouteCompleted':
            c=pending[entity]
            a['cycles']+=1
            if c['urgent']: a['urgentCycles']+=1
            if c['delivered']:
                deliveries[entity]+=1
                a['cyclesWithInput']+=1
                if deliveries[entity]>=3 and entity in recurring:
                    mark(actor,'steady',tick)
            pending[entity]=Counter()
    for (actor,reason,kind,x,z),ticks in sorted(failures.items()):
        gaps=[b-a for a,b in zip(ticks,ticks[1:])]
        rejects.append(dict(world=name,actor=actor,reason=reason,kind=kind,x=x,z=z,
            first=ticks[0],last=ticks[-1],count=len(ticks),medianGap=statistics.median(gaps) if gaps else None))
    for actor,tick,kind,cost,cell in activity:
        if kind in ('EquipmentPurchased','EquipmentPlaced','ResourcePurchased'):
            sites.append(dict(world=name,actor=actor,tick=tick,kind=kind,minor=cost,reason=cell))
    operating=list(operating_rows(windows,diag['payments'],ledger,setup))
    estimate={(r['actor'],r['end']):r['processingEstimate'] for r in operating}
    def processing(rows):
        return sum(rows) if all(x is not None for x in rows) else None
    samples=list(lines(folder/'economy-samples.jsonl'))
    assert samples[-1]['tick']==end
    actors={row['actor']:row['capital'] for row in diag['participants']}
    trucks=[]
    for row in get('fleet')['purchases']:
        actor=row['owner']['value']
        model=next(m for m in scenario['economy']['fleet']['models'] if m['id']==row['modelId'])
        if not model.get('equipmentTypeId') and not model['materialsOnly']:
            trucks.append(row['tick'])
            stats[actor]['trucks']+=1
            mark(actor,'truck',row['tick'])
    totals_all=totals([a for w in windows for a in w['actors'].values()])
    assert totals_all['outputUnits']==sum(a['output'] for a in stats.values())==sum(f['produced'] for f in state['flows'])
    assert totals_all['harvest']==sum(f['harvested'] for f in state['flows'])
    for w in windows:
        group=list(w['actors'].values())
        city.append(dict(world=name,start=w['startTick'],end=w['endTick'],
            processingMinor=processing([estimate[int(actor),w['endTick']] for actor in w['actors']]),
            **totals(group)))
    series=[]
    for p in setup['startingSpecializationRoster']:
        actor=p['actorId']
        buildings=[b for b in state['buildings'] if b['ownerId']['value']==actor and b['kind']=='Production']
        rows=[w['actors'][str(actor)] for w in windows]
        total=totals(rows)
        series.append(total['outputUnits'])
        assert total['outputUnits']==stats[actor]['output']
        assert total['incomeMinor']-total['spendingMinor']==rows[-1]['cashMinor']-scenario['participants'][actor-1]['cashMinor']
        details=stats[actor]
        stages=['HandcartPurchased','ProductionBatchStarted','EquipmentPurchased','truck','RouteConfigured','RecurringRoute','firstUnload','RouteCompleted','steady']
        plant=[r for r in diag['units'] if r['actor']==actor and r['kind']=='workshop']
        if plant:
            first[actor]['opened']=min(r['firstTick'] for r in plant)
        longest=max((r['idle']['longest'] for r in plant),default=None)
        actors_data.append(dict(world=name,actor=actor,initial=p['industryId'],openingDistance=p['decision']['distance'],
            locations='|'.join(f"{b['typeId']}@{b['position']['x']}/{b['position']['z']} L{b['level']}" for b in buildings),
            opened=min((r['firstTick'] for r in plant),default=None),longestIdle=longest,
            **{k:first[actor].get(k) for k in stages},cashMinor=rows[-1]['cashMinor'],capitalMinor=actors[actor]['totalMinor'],
            processingMinor=processing([estimate[actor,w['endTick']] for w in windows]),
            **{k:details[k] for k in ['autoVolume','handVolume','cycles','cyclesWithInput','urgentCycles','localMinor','buys','trucks']},**total))
        for w,a in zip(windows,rows):
            periods.append(dict(world=name,actor=actor,start=w['startTick'],end=w['endTick'],cashMinor=a['cashMinor'],
                processingMinor=estimate[actor,w['endTick']], **totals([a])))
        for stage,at in first[actor].items():
            span=min(500,at,end-at)
            if not span: continue
            for side,start in [('before',at-span),('after',at)]:
                subset=[c for c in chronology[actor] if start<c[0]<=start+span]
                effects.append(dict(world=name,actor=actor,stage=stage,tick=at,side=side,start=start,end=start+span,
                    output=sum(c[1] for c in subset),autoVolume=sum(c[2] for c in subset),handVolume=sum(c[3] for c in subset)))
    transport=diag['transport']
    def convey(rows):
        keys='distance empty work potential emptyCapacityDistance legs cycles delivered urgentTrips queue wait driverShortage budgetShortage autoTicks awaitingStock awaitingSpace loadingTicks unloadingTicks replans payroll'.split()
        values={k:sum(r[k] for r in rows) for k in keys}
        return dict(**values,emptyPct=pct(values['empty'],values['distance']),usePct=pct(values['work'],values['potential']),
                    loadedUsePct=pct(values['work'],values['potential']-values['emptyCapacityDistance']))
    # Числа для исходных горизонтов без новых запусков. Капитал доступен лишь в моменты выборки.
    for t in (4000,5000,6000):
        subset=[w for w in windows if w['endTick']<=t]
        assert subset[-1]['endTick']==t
        sample=next((x for x in samples if x['tick']==t),None)
        rows=[a for w in subset for a in w['actors'].values()]
        totals_to_t=totals(rows)
        actors_at=[sum(w['actors'][str(i)]['outputUnits'] for w in subset) for i in range(1,npc+2)]
        hauls=convey([a for a in transport if a['end']<=t])
        finished=[x for x in activity if x[1]<=t]
        auto=sum(c[2] for events_by_actor in chronology.values() for c in events_by_actor if c[0]<=t)
        hand=sum(c[3] for events_by_actor in chronology.values() for c in events_by_actor if c[0]<=t)
        series_events=Counter(a[2] for a in finished)
        local=sum(a[3] for a in finished if a[2]=='ShopPurchase')
        prefixes.append(dict(world=name,end=t,actors=npc+1,unitsByActor='|'.join(map(str,actors_at)),
            perActor=round(statistics.mean(actors_at),3),cityCapitalMinor=sample['cityCapitalMinor'] if sample else None,
            processingMinor=processing([v for (i,b),v in estimate.items() if b<=t]),
            localMinor=local,localPct=pct(local,totals_to_t['productSalesMinor']),buys=series_events['ShopPurchase'],
            autoPct=pct(auto,auto+hand),plans=series_events['RouteConfigured'],completed=series_events['RouteCompleted'],
            trucks=sum(a<=t for a in trucks),
            **totals_to_t,**hauls))
    for vehicle in sorted({r['vehicle'] for r in transport}):
        rows=[r for r in transport if r['vehicle']==vehicle]
        logistics.append(dict(world=name,actor=rows[0]['actor'],vehicle=vehicle,**convey(rows)))
    combined=sum(stats.values(),Counter())
    report=dict(world=name,map=area,profile=f'1.{rev}',seed=seed,actors=npc+1,ticks=end,
        cityCapitalMinor=samples[-1]['cityCapitalMinor'],**totals_all,
        equipmentFull=sum(r['ticksByReason'].get('NoOutputSpace',0) for r in diag['units'] if r['kind']=='equipment'),
        processingMinor=processing(list(estimate.values())),shopBuys=events['ShopPurchase'],localMinor=combined['localMinor'],
        localPct=pct(combined['localMinor'],totals_all['productSalesMinor']),trucks=combined['trucks'],
        configured=events['RouteConfigured'],recurring=events['RecurringRoute'],completed=events['RouteCompleted'],
        deliveredCycles=combined['cyclesWithInput'],urgentCycles=combined['urgentCycles'],urgentEvents=events['UrgentDispatch'],
        autoVolume=combined['autoVolume'],handVolume=combined['handVolume'],
        autoPct=pct(combined['autoVolume'],combined['autoVolume']+combined['handVolume']),
        topActor=series.index(max(series))+1,topPct=pct(max(series),sum(series)),
        outputPer1000=round(sum(series)*1000/end,3),mean=round(statistics.mean(series),2),median=statistics.median(series),
        low=min(series),high=max(series),rejections=events['CommandRejected'],**convey(transport))
    worlds.append(report)
    profile=get('host-profile')
    timing={r['phase']:r['milliseconds'] for r in profile['phases']}
    trace=list(lines(folder/'performance.jsonl'))
    for start in range(0,end,1000):
        to=min(end,start+1000)
        times=[r for r in profile['windows'] if start<=r['from']<to]
        assert sum(r['to']-r['from'] for r in times)==to-start
        nearest=min(trace,key=lambda r:abs(r['scale']['tick']-to))['scale']
        speed.append(dict(world=name,start=start,end=to,tps=round((to-start)*1000/sum(r['milliseconds'] for r in times),3),
                          **nearest))
    for sample in trace:
        if 'state-hash' not in sample['phases'] or not sample['phases']['state-hash']['calls']:
            continue
        row=dict(world=name,tick=sample['tick'],allocated=sample['allocatedBytes'])
        for k in ('state-hash','core-step','observations','policy-and-feedback','history-record'):
            row[k]=round(sample['phases'].get(k,{}).get('milliseconds',0),3)
        if not traces or (traces[-1]['world'],traces[-1]['tick'])!=(name,row['tick']):
            traces.append(row)
    record=get('decisions-storage')
    costs.append(dict(world=name,simulationMs=round(summary['elapsedMilliseconds'],3),startupMs=round(summary['startupMilliseconds'],3),
        exportMs=round(profile['exportMilliseconds'],3),peakRSS=profile['peakWorkingSetBytes'],rawBytes=record['uncompressedBytes'],
        compressedBytes=record['compressedBytes'],canonicalBytes=profile['counters']['canonicalBytes'],
        allocatedBytes=trace[-1]['allocatedBytes'],simulationTps=round(end*1000/summary['elapsedMilliseconds'],3),
        endToEndTps=round(end/trace[-1]['elapsedSeconds'],3),**{k:timing[k] for k in ['state-hash','core-step','observations',
            'policy-and-feedback','history-record','sampling-including-hash','inspect-sample','step-9']}))
    files=['manifest.json','resolved-settings.json','scenario.json','economy-diagnostics.json','events.jsonl','ledger.jsonl',
           'commands.jsonl','final-state.json','summary.json','host-profile.json']
    files+=['metrics.csv','performance.jsonl','economy-samples.jsonl','decisions-storage.json','fleet.json']
    records.append(dict(id=name,configHash=manifest['configHash'],mapHash=manifest['mapDesign']['sourceSha256'],
        profileHash=sha(ROOT/'profiles'/f'real-v1-{rev}.json'),settingsHash=sha(ROOT/name/'game.json'),
        stateHash=summary['stateHash'],controllerStateHash=summary['controllerStateHash'],controlTurns=summary['controllerDecisionTurns'],
        status=summary['status'],rejections=dict(reasons),decisionsHash=record['sha256'],electionContinuation=manifest['researchElectionContinuation'],
        rawFiles={f:sha(folder/f) for f in files}))
    print(name,report['outputUnits'],report['activePct'],report['nominalPct'],report['processingMinor'],series,flush=True)

city, traces, rejects, sites, prefixes = [], [], [], [], []
worlds, actors_data, periods, effects, logistics, records, speed, costs = ([] for _ in range(8))
names = sys.argv[3:] or list(CASES)
for key in names:
    scan(key)
for file,rows in [('experiments',worlds),('rejections',rejects),('sites',sites),('prefixes',prefixes),('actors',actors_data),('time-windows',periods),('milestones',effects),
                  ('logistics',logistics),('city-windows',city),('timings',traces),('speed',speed),('costs',costs)]:
    if rows: write(file+'.csv',rows)
(OUT/'worlds.json').write_text(json.dumps(dict(commit=BASE,runner=sha(RUNNER),balance=sha(ROOT/'profiles/balance.b1.json'),
    worlds=records),indent=2,ensure_ascii=False)+'\n')

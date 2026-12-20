"""Сверка E6.1 по сохранённым первичным данным. Не запускает симуляцию."""
import argparse
from collections import Counter
import csv
import hashlib
import io
import json
from pathlib import Path
import zipfile

from research_windows import performance_windows

INTERVALS = [(4000,6000),(9000,11000),(18000,19000),(19000,20000),(20000,21000),
             (29000,31000),(33000,35000),(39000,41000),(48000,50000)]
SOURCES = ('metrics.csv','labor.csv','events.jsonl','public-events.jsonl','ledger.jsonl',
           'commands.jsonl','agents.csv','final-state.json','decisions.jsonl.gz')


def read(file):
    return json.loads(file.read_bytes())


def lines(file):
    with file.open(encoding='utf-8-sig') as f:
        yield from map(json.loads,f)


def digest(file):
    with file.open('rb') as f:
        return hashlib.file_digest(f,'sha256').hexdigest()


def write(file, rows):
    rows=list(rows)
    with file.open('w',encoding='utf-8',newline='') as f:
        writer=csv.DictWriter(f,fieldnames=list(dict.fromkeys(k for row in rows for k in row)),lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def timing(run):
    p=read(run/'run-progress.json')
    summary=read(run/'summary.json')
    manifest=read(run/'manifest.json')
    assert summary['tick']==p['target']==p['lastCompletedTick']
    host=read(run/'host-profile.json')
    checkpoints=list(lines(run/'recovery-times.jsonl'))
    windows=list(performance_windows(lines(run/'performance.jsonl')))
    totals={k:p[k] for k in ('tick','configHash','elapsedSeconds','simulationSeconds','serviceSeconds',
            'checkpointSeconds','exportSeconds','peakWorkingSetBytes','scale','allocatedBytes')}
    totals.update({k:summary[k] for k in ('stateHash','controllerStateHash')})
    totals.update(runtime=manifest['runtimeVersion'],gc=p.get('gc'),canonicalBytes=host['counters']['canonicalBytes'],
                  checkpointCount=len(checkpoints), sumRecoveryMs=sum(r['elapsedMs'] for r in checkpoints),
                  phasesMs={k:round(v['milliseconds'],3) for k,v in p['phases'].items() if k.startswith('save-') or
                     k in ('core-step','observations','policy-and-feedback','policy','history-record','state-hash',
                           'hash-prepare','hash-serialize','hash-sha256','economy-observation','economy-snapshot')})
    return totals,windows


def intervals(windows):
    for start,end in INTERVALS:
        segment=[r for r in windows if start<=r['start']<r['end']<=end]
        if not segment:
            continue
        assert segment[0]['start']==start and segment[-1]['end']==end
        total=lambda k:round(sum(r[k] for r in segment),4) if all(r.get(k)!=None for r in segment) else None
        seconds=total('simulationSeconds')
        yield dict(start=start,end=end,tps=round((end-start)/seconds,3),msPerTick=round(1000*seconds/(end-start),3),
                   **{k:total(k) for k in ('simulationSeconds','serviceSeconds','checkpointSeconds','allocatedBytes',
                     'core-stepMs','step-9Ms','invariant-ValidateLandInvariantsMs','invariant-ValidateCapitalDemandInvariantsMs',
                     'invariant-ValidateElectionInvariantsMs','invariant-ValidateDeliveryInvariantsMs','invariant-ValidateProductionContentMs',
                     'observationsMs','history-recordMs','state-hashMs','hash-serializeMs','hash-sha256Ms',
                     'policy-and-feedbackMs','policyMs','economy-observationMs','economy-snapshotMs','save-encodeMs',
                     'save-gzipMs','save-compressionMs','save-write-flushMs','save-verify-newMs','gc_pauseMs')},
                   **{k:segment[-1].get(k) for k in ('events','commands','postings','turns','ledgerBytes','ledgerCapacity',
                       'ledgerUncachedRows','commandBytes','scratchBytes','workingSetBytes','peakWorkingSetBytes')})


def audit(run, archive):
    diag=read(run/'economy-diagnostics.json')
    scenario=read(run/'scenario.json')
    state=read(run/'final-state.json')
    inputs={e['inputId']['value'] for e in state['enterprises']}
    volumes={i['id']:i['unitVolume'] for i in scenario['items']}
    events=Counter()
    wages=Counter()
    handlings=set()
    for e in lines(run/'events.jsonl'):
        kind=e['type']
        if kind in ('RouteLoaded','RouteUnloaded'):
            handlings.add((e['entityId'],e['tick']))
        if kind=='RouteUnloaded' and int(e['reasonCode']) in inputs:
            events['units']+=e['quantity']
            events['volume']+=e['quantity']*volumes[e['itemId']]
        if kind=='RouteCompleted':
            events['cycles']+=1
        if kind=='RouteWages':
            wages[e['entityId'],e['tick']]+=e['amountMinor']
        if kind=='ProductionCompleted':
            events['output']+=e['quantity']
    by_tick=Counter()
    for (route,t),pay in wages.items():
        by_tick[t]+=pay
    ledger=Counter()
    for r in lines(run/'ledger.jsonl'):
        if r['reason']=='LogisticsWages':
            ledger[r['tick']]+=r['amountMinor']
    assert ledger==by_tick
    events['wages']=sum(wages.values())
    cycles=diag['routeCycles']+diag['openCycles']
    assert sum(c['wages'] for c in cycles)==events['wages']
    assert sum(c['status']=='completed' for c in cycles)==events['cycles']
    for c in cycles:
        last=c['end'] or diag['tick']
        assert not c['partial']
        assert c['wages']==sum(wages[c['route'],t] for t in range(c['start'],last+1))
    events['paidOnLastTick']=sum(wages[c['route'],c['end']]>0 for c in cycles if c['status']=='completed')
    events['handlingTicks']=len(handlings)
    assert events['handlingTicks']==sum(v['handlingTicks'] for v in diag['vehicles'].values())
    windows=diag['industrial']['windows']
    ingredients=[i for w in windows for b in w['production'].values() for i in b['inputs'].values()]
    assert sum(i['delivered'] for i in ingredients)==events['units']
    assert sum(i['deliveredVolume'] for i in ingredients)==events['volume']
    assert events['output']==sum(a['outputUnits'] for w in windows for a in w['actors'].values())
    assert events['cycles']==sum(w['cycles'] for w in diag['transport'])
    assert events['wages']==sum(w['payroll'] for w in diag['transport'])
    with zipfile.ZipFile(archive) as z:
        def table(name):
            return list(csv.DictReader(io.StringIO(z.read(name+'.csv').decode('utf-8-sig'))))
        meta=json.loads(z.read('manifest.json'))
        analysis=json.loads(z.read('analysis.json'))
        assert not meta['incomplete'] and meta['industryState']=='ready'
        assert meta['tick']==diag['tick'] and analysis['industrial']['endTick']==diag['tick']
        assert sum(a.get('autoSupply',0) for a in analysis['automation']['actors'])==events['volume']
        assert all(r['residual']=='0' for r in table('treasury'))
        closed=[r for r in table('supply') if r['type']=='RouteCompleted']
        assert sum(int(r['events']) for r in closed)==events['cycles']
        assert sum(int(r['minor']) for r in closed)==sum(c['wages'] for c in cycles if c['status']=='completed')
        events['periods']=len(table('treasury'))
        events['zipSeconds']=meta['preparationSeconds']
    return dict(tick=diag['tick'],stateHash=diag['stateHash'],sha256=digest(archive),**events)


def economy(run):
    diag=read(run/'economy-diagnostics.json')
    windows=diag['industrial']['windows']
    samples=list(lines(run/'economy-samples.jsonl'))
    city={r['tick']:r for r in diag['community']}
    snapshots={k:{p['actor']:p for p in max((s for s in samples if s['tick']<=k),key=lambda s:s['tick'])['participants']}
               for k in (0,5000,12000,20000,30000,34000,40000,50000)}
    previous=0
    stock={}
    with (run/'agents.csv').open() as f:
        for r in csv.DictReader(f):
            t=int(r['tick'])
            if t in snapshots:
                stock[t,int(r['actor_id'])]=int(r['stock_base_value_minor'])
    for end,actors in snapshots.items():
        if not end:
            continue
        for a,p in actors.items():
            w=[r for r in windows if previous<=r['startTick'] and r['endTick']<=end]
            rows=[r['actors'][str(a)] for r in w]
            total=lambda k:sum(r[k] for r in rows)
            plant=[b for r in w for b in r['production'].values() if b['actor']==a]
            stops=Counter()
            for row in rows:
                stops.update(row['idleReasons'])
            assets=[x for x in city[end]['assets'] if x['actor']==a]
            inputs=[i for b in plant for i in b['inputs'].values()]
            cars=[r for r in diag['transport'] if r['actor']==a and previous<=r['start'] and r['end']<=end]
            yield dict(actor=a,start=previous,end=end,capitalAsOf=max(s['tick'] for s in samples if s['tick']<=end),
                       capital=p['capitalMinor'],cash=rows[-1]['cashMinor'],free=rows[-1]['availableMinor'],
                       stockBase=stock[end,a],investment=total('investmentMinor'),sales=total('productSalesMinor'),
                       internal=total('internalSalesMinor'),expenses=total('spendingMinor'),
                       cashFlow=total('incomeMinor')-total('spendingMinor'),output=total('outputUnits'),
                       lines=len(rows[-1]['lines']),lineTicks=total('lineTicks'),advanced=total('advancedTicks'),
                       points=total('workPoints'),noInputs=stops['NoInputs'],noBoxes=stops['NoBoxes'],
                       fullOutput=stops['NoOutputSpace'],staff=stops['NoStaff'],noMoney=stops['NoMoney'],
                       paused=stops['UserPaused'],machineUnits=total('machineUnits'),
                       depleted=sum(i['depletedTicks'] for i in inputs),delivered=sum(i['delivered'] for i in inputs),
                       trips=sum(r['cycles'] for r in cars),urgent=sum(r['urgentTrips'] for r in cars),
                       vehicleEfficiency=min((u['asset']['efficiency'] for u in assets if u['asset']['kind']=='vehicle'),default=None),
                       level=max((u['level'] for u in assets if u['asset']['kind']=='plant'),default=None),
                       lastBatch=plant[-1]['lastBatchTick'],reason=plant[-1]['currentReason'],duration=plant[-1]['reasonTicks'],
                       maxHalt=plant[-1]['longestHalt'])
        previous=end


def compare_owner(archive,run):
    """Только чтение общих полей старого и нового экономических пакетов."""
    with zipfile.ZipFile(archive) as z:
        def data(name):
            entry=z.getinfo(name)
            if entry.file_size>128*1024**2:
                raise ValueError(name)
            return z.read(entry)
        meta=json.loads(data('manifest.json'))
        assert meta['format'] in ('delsk-economic-1','delsk-economic-2')
        assert meta['configHash']==read(run/'manifest.json')['configHash']
        def table(name):
            return csv.DictReader(io.StringIO(data(name+'.csv').decode('utf-8-sig')))
        history={s['tick']:s for s in lines(run/'economy-samples.jsonl')}
        counts=Counter()
        last={}
        first={}
        def compare(name,t,old,current):
            last[name]=max(last.get(name,0),t)
            different=[k for k in old if old[k]!=current.get(k)]
            if different:
                first.setdefault(name,dict(tick=t,fields=different))
            else:
                counts[name]+=1
        for row in table('economy'):
            tick=int(row['tick'])
            compare('economy',tick,json.loads(row['values']),history.get(tick,{}))
        diag=read(run/'economy-diagnostics.json')
        actors={(w['endTick'],a):v for w in diag['industrial']['windows'] for a,v in w['actors'].items()}
        for row in table('production'):
            tick=int(row['end'])
            old={k:json.loads(v) for k,v in row.items() if k not in ('start','end','actor') and v}
            compare('production',tick,old,actors.get((tick,row['actor']),{}))
        community={r['tick']:dict(r['city'],**r['city']['data']) for r in diag['community']}
        for row in table('population'):
            tick=int(row['tick'])
            old={k:json.loads(v) for k,v in row.items() if k!='tick' and v}
            compare('population',tick,old,community.get(tick,{}))
        return dict(version=meta['format'],attemptComplete=meta['attemptComplete'],commitVerified=meta['commitVerified'],
                    tick=meta['tick'],target=meta['target'],matched=counts,through=last,firstMismatch=first)


def equal_runs(first,second):
    summaries=[read(folder/'summary.json') for folder in (first,second)]
    result={}
    for k in ('tick','stateHash','controllerStateHash'):
        assert summaries[0][k]==summaries[1][k],k
        result[k]=summaries[0][k]
    files={}
    for name in SOURCES:
        a,b=[digest(folder/name) for folder in (first,second)]
        assert a==b,name
        files[name]=a
    return dict(result,matchedFiles=files)


def real_probes(folder):
    """Сравнение одного и того же мира в двух сборках без продвижения часов."""
    sizes={r['tick']:r for r in lines(folder/'sizes.jsonl')}
    for a,b in zip(lines(folder/'original.jsonl'),lines(folder/'current.jsonl'),strict=True):
        assert all(a[k]==b[k] for k in ('tick','rows','bytes','repeat','reference'))
        m=sizes.pop(a['tick'])
        for revision,row in [('master',a),('E6.1',b)]:
            yield dict(revision=revision,worldChars=m['length'],fileBytes=m['bytes'],**row)
    assert not sizes


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('root',type=Path)
    parser.add_argument('destination',type=Path)
    parser.add_argument('--long',action='store_true')
    parser.add_argument('--owner',type=Path)
    parser.add_argument('--zip',type=Path)
    parser.add_argument('--resume',type=Path)
    parser.add_argument('--probes',action='store_true')
    args=parser.parse_args()
    if not __debug__:
        parser.error('Для сверки необходимы включённые проверки assert')
    root,out=args.root,args.destination
    out.mkdir(exist_ok=True,parents=True)
    records,periods={},[]
    for name in ['base','after']+(['long'] if args.long else []):
        run=root/name/'run'
        records[name],windows=timing(run)
        periods.extend(dict(world=name,**w) for w in intervals(windows))
    for k in ('configHash','stateHash','controllerStateHash'):
        assert records['base'][k]==records['after'][k]
    records['matchedFiles']=equal_runs(root/'base/run',root/'after/run')['matchedFiles']
    if args.resume:
        original=root/'long/run'
        result=equal_runs(original,args.resume)
        result['from']=read(args.resume/'run-progress.json')['startTick']
        first,second=[read(f/'economy-diagnostics.json') for f in (original,args.resume)]
        result['differingDiagnostics']=sorted(k for k in set(first)|set(second) if first.get(k)!=second.get(k))
        (out/'continuation.json').write_text(json.dumps(result,indent=2)+'\n')
    if args.probes:
        write(out/'real.csv',real_probes(root))
    if args.owner:
        records['owner']=compare_owner(args.owner,root/'long/run')
    if args.zip:
        records['zip']=audit(root/'long/run',args.zip)
    if args.long:
        with (root/'long/run/metrics.csv').open() as f:
            marks={int(r['tick']):r['state_hash'] for r in csv.DictReader(f) if int(r['tick'])%1000==0}
        assert marks[6000]==records['base']['stateHash']
        records['long']['stateHashes']=marks
        write(out/'participants.csv',economy(root/'long/run'))
        write(out/'checkpoints.csv',lines(root/'long/run/recovery-times.jsonl'))
    write(out/'intervals.csv',periods)
    (out/'comparison.json').write_text(json.dumps(records,indent=2)+'\n')


if __name__=='__main__':
    main()

"""Агрегирование полных городов и сверка контрольной сборки с инструментированной."""
import argparse
import csv
import hashlib
import json
from collections import Counter,defaultdict
from pathlib import Path
from statistics import median

from worlds import BASE,RUNS,SETS
from e62_results import read,records,summarize,save,write_csv
from e63_results import enrich,roster
from research_decision_archive import Archive,NAME

def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def select(row,fields):
    return {col:row[col] for col in fields.split()}

def analyze(root,key,tables):
    folder=root/key/'run'
    info=summarize(key,root,tables)
    roster(folder,key,info)
    enrich(folder,key,tables)
    mode=key[-1]
    manifest=read(folder/'manifest.json')
    assert not manifest['developerBuild'] and not manifest['researchModified']
    assert info['commit']==BASE+('+'+mode if mode in 'DKF' else '')
    assert RUNS[key]==tuple(read(folder.parent/'cost.json')['spec'])
    info['files']={name:sha(folder/name) for name in ('commands.jsonl','events.jsonl','controllers.json')}
    info['inputs']={p.name:sha(p) for p in (folder.parent/'profiles/real-v1-8.json',
        folder.parent/'game.json',folder.parent/'controllers.json') if p.exists()}
    samples=list(records(folder/'economy-samples.jsonl'))
    people=[p for p in tables['participants'] if p['run']==key]
    dirs={p['actor']:p['industry'] for p in people}
    cols=defaultdict(list)
    with (folder/'agents.csv').open() as stream:
        for record in csv.DictReader(stream):
            cols[int(record['actor_id'])].append(int(record['stock_base_value_minor']))
    for p in people:
        a=p['actor']
        cash=[next(x for x in s['participants'] if x['actor']==a) for s in samples]
        assert len(cols[a])==info['ticks']
        p.update(initial=cash[0]['capitalMinor'],minCash=min(c['cashMinor'] for c in cash),
                 meanStockBase=round(sum(cols[a])/len(cols[a])),delta=p['capital']-cash[0]['capitalMinor'])
        state=next(x for x in read(folder/'controllers.json') if x['actor']['value']==a)
        if p['version']=='V2':
            for project in json.loads(state['stateJson'])['memory']['investments']:
                tables['assets'].append(dict(run=key,actor=a,**select(project,
                    'goal item cost forecast horizon started baselineUnits units receipts status model actualCost requested asset deployed useful paidAfterUse')))
    trials=[]
    for line in (folder.parent/'log').read_text().splitlines():
        if line.startswith('A2,'):
            _,tick,actor,strategy,original,score,cap,cs,flow,fs,choice,changed=line.split(',')
            trials.append(dict(run=key,tick=int(tick),actor=int(actor),strategy=strategy,original=original,
                 score=int(score),cap=cap,capScore=cs,flow=flow,flowScore=fs,choice=choice,changed=int(changed=='True')))
    tables['interventions'].extend(trials)
    decisions=[r for r in tables['decision-summary'] if r['run']==key]
    phases={x['phase']:x for x in read(folder/'host-profile.json')['phases']}
    exp=tables['experiments'][-1]
    lines=[x for x in tables['logistics'] if x['run']==key]
    total=lambda field:sum(r[field] or 0 for r in lines)
    exp.update(delta=sum(p['delta'] for p in people),minCash=min(p['minCash'] for p in people),
        noDairy=sum(p['sales'] for p in people if p['industry']!='dairy'),
        medianPaid=median(p['sales'] for p in people),meanStockBase=sum(p['meanStockBase'] for p in people),
        cancelled=sum(d['cancelled'] or 0 for d in decisions) if mode!='A' else None,
        repeat=sum(d['repeatedAction'] for d in decisions),
        trips=total('measuredOwnerTrips') or None,tripMAE=round(total('ownerError')/total('measuredOwnerTrips'),2)
            if total('measuredOwnerTrips') else None,
        machineWork=total('equipmentWorkTicks'),machineTime=total('equipmentTicks'),
        withCap=sum(bool(x['cap']) for x in trials) if mode in 'DKF' else None,
        withFlow=sum(bool(x['flow']) for x in trials) if mode in 'DKF' else None,
        changed=sum(x['changed'] for x in trials) if mode in 'DKF' else None)
    if mode=='D':
        assert not exp['changed']
    for phase in ('core-step','observations','policy','history-record','state-hash','economy-observation',
                  'v2-strategy','v2-operations','save-gzip','save-verify-new','hash-serialize','save-diagnostics'):
        if phase in phases:
            tables['phases'].append(dict(run=key,**phases[phase]))
    # В каждом окне берём первую записанную развилку, видимую самому агенту.
    if mode in 'AB':
        with Archive(folder/NAME) as archive:
            for a in dirs:
                seen=set()
                for idx in archive.find(a,0):
                    turn=json.loads(archive.line(idx,observation=False))
                    t=turn['tick']
                    if turn['voting'] or t//300 in seen: continue
                    seen.add(t//300)
                    o=json.loads(archive.line(idx))['observation']
                    book=o['retail']
                    offers=[x for x in book['offers'] if x['seller']!=a and x['canOrder']>0 and x['shelf']['open']]
                    demand=[x for x in book['demand'] if x['buyer']!=a and x['funded']>0]
                    ins={'box','lubricant','spare'}
                    for e in o['enterprises']:
                        for w in e['workshops']:
                            r=next(r for r in o['map']['recipes'] if r['id']==w['recipeId'])
                            ins.update(i['itemId'] for i in r['inputs'])
                    matches=[x for x in offers if x['shelf']['item'] in ins]
                    tables['market'].append(dict(run=key,actor=a,tick=t,orders=len(demand),offers=len(offers),
                        possibleInputs=len(matches),items=' '.join(sorted(set(x['shelf']['item'] for x in matches)))))
    return info

def main(root,out,keys):
    out.mkdir(exist_ok=True,parents=True)
    tables=defaultdict(list)
    runs={}
    for k in keys:
        runs[k]=analyze(root,k,tables)
        print(k,*[tables['experiments'][-1][f] for f in ('output','sales','operatingCash','capital','changed')],flush=True)
    for start in SETS:
        group=[k for k in keys if k[0]==start]
        for field in ('configHash','scenarioSha256','settingsSha256','t0Sha256','runtime'):
            assert len({runs[k][field] for k in group})<=1,(group,field)
        if start+'D' in runs and start+'B' in runs:
            for field in ('stateHash','controllerStateHash','diagnosticsSha256','files'):
                assert runs[start+'D'][field]==runs[start+'B'][field],(start,field)
    for modes in ['AB','DKF']:
        assert len({json.dumps(x['dlls'],sort_keys=True) for k,x in runs.items() if k[-1] in modes})<=1
    fields=dict(participants='run actor version industry x z initial delta capital cash minCash firstPlant firstPaid level lines output paidUnits sales internal imports operatingCash investment meanStockBase batches lastBatch lineTicks noInputs noBoxes noSpace elsewhere longestLineHalt ownerBusy manualUnits machineUnits delivered products',
        **{'decision-summary':'run actor version policyBytes strategyReviews decisions options acceptedPlans cancelled rejected repeatedAction blockedTrips failures goals',
           'windows':'run actor start end lineTicks advancedTicks workPoints batches outputUnits productSalesMinor availableMinor investmentMinor starvedTicks starvedWithStock idle'})
    for k in ('experiments','phases','industries','participants','decision-summary','windows','interventions','assets','market','recovery-cases'):
        if tables[k]:
            write_csv(out/(k+'.csv'), [select(row,fields[k]) for row in tables[k]] if k in fields else tables[k])
    inputs=['global.json','scenarios/vnext/long-tract-v3.json','scenarios/vnext/compact-valley-i6c8c.json',
            'scenarios/baseline-controllers.json','config/vnext/balance.b1.json','config/vnext/economy.i4-mobile-equipment.json',
            'config/vnext/economy-catalog.json','scripts/e63_run.py','scripts/e62_results.py','scripts/e63_results.py']
    save(out/'manifest.json',dict(base=BASE,order=keys,sha256={p:sha(Path(p)) for p in inputs},runs=runs,
        pairedRightMinusLeft=dict(declaredContrasts=['A→B: generation','D→K: capital priority','D→F: merge load']),
        technicalReplicate='B→D: instrumented build',worldTicks=sum(r['ticks'] for r in runs.values()),
        fixtureTicks=sum(x['ticks'] for x in records(root/'bench/reference.jsonl'))))

if __name__=='__main__':
    args=argparse.ArgumentParser()
    args.add_argument('root',type=Path)
    args.add_argument('out',type=Path)
    args.add_argument('keys',nargs='*')
    opts=args.parse_args()
    main(opts.root,opts.out,opts.keys or 'TA TB UA UB HA HB TD TK TF UD UK UF HD HK HF'.split())

"""Сверка Normal, итогов и открытых данных E6.A2. Запуск после серии."""
from collections import Counter,defaultdict
import csv
import json
from pathlib import Path
from statistics import median
import subprocess
import sys
from run import DOC,PLAN,read,sha,save,used
from pairs import summary,csv_file

sys.path.insert(0,str(Path('scripts').resolve()))
from e62_results import summarize,records
from e63_results import enrich,digest,compact
from research_decision_archive import Archive,NAME

KINDS={'entrepreneur-v2':'V2','utility-modular-v3':'V1','entrepreneur-v2-accounting-631':'V2C631',
       'entrepreneur-v2-planning-631':'V2P631'}


def detail(key,base,tables):
    folder=base/key
    run=folder/'run'
    info=summarize(key,base,tables,extra_v2=('entrepreneur-v2-accounting-631','entrepreneur-v2-planning-631'))
    enrich(run,key,tables)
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
    versions={k:KINDS[c['kind']] for k,c in controllers.items()}
    for c in actors:
        actor=c['state']['settings']['actorId']
        expected=group if group!='mixed' else 'V2P631' if actor%2==int(key[-1]) else 'V2'
        assert versions[actor]==expected==KINDS[c['kind']]
    info.update(controllers=versions,scenarioSha256=digest(read(run/'scenario.json')),settingsSha256=digest([cfg,settings]),
                t0Sha256=digest(initial),dlls=cost['dlls'],wallSeconds=cost['seconds'],peakKiB=cost['peakKiB'],
                inputs={p.name:sha(p) for p in (folder/'profiles/real-v1-8.json',folder/'game.json',
                    folder/'controllers.json') if p.exists()},
                files={name:sha(run/name) for name in ('commands.jsonl','events.jsonl','controllers.json')})
    diag=read(run/'economy-diagnostics.json')
    profiles=read(run/'host-profile.json')
    weights={p['phase']:p for p in profiles.get('distributions',[])}
    for phase in profiles['phases']:
        name=phase['phase']
        if name.startswith(('save-','history-','v2-')) or name in ('core-step','observations','policy',
                'policy-and-feedback','decision-barrier','state-hash','hash-serialize','economy-observation'):
            d=weights.get(name,{})
            tables['phases'].append(dict(run=key,**phase,meanUs=round(1000*phase['milliseconds']/phase['calls'],3),
                **{f:d.get(f) for f in ('count','p50Us','p95Us','p99Us','maxUs')}))
    participants=[p for p in tables['participants'] if p['run']==key]
    settlement=read(run/'final-state.json')['settlements']
    cash=defaultdict(list)
    with (run/'agents.csv').open() as stream:
        for record in csv.DictReader(stream):
            cash[int(record['actor_id'])].append(int(record['cash_minor']))
    for p in participants:
        actor=p['actor']
        p['version']=versions[actor]
        assert len(cash[actor])==length
        history=[w['actors'][str(actor)] for w in diag['industrial']['windows']]
        received=[r for r in settlement if r['seller']['value']==actor]
        p.update(minBalance=min(cash[actor]),minAvailable100=min(r['availableMinor'] for r in history),
                 minAvailable=profiles.get('minAvailable',{}).get(str(actor)),
                 lostOrders=sum(r['requested']>r['accepted'] for r in received),
                 unfilled=sum(r['requested']-r['accepted'] for r in received))
        memory=json.loads(controllers[actor]['stateJson']).get('memory',{})
        l=next(row for row in tables['logistics'] if row['run']==key and row['actor']==actor)
        trucks=[x for x in diag['transport'] if x['actor']==actor]
        l.update(**{k:sum(r[k] for r in trucks) for k in ('legs','below10','below20','below50','below70','loadingTicks','unloadingTicks')})
        if ledger:=memory.get('economy'):
            stats=ledger['stats']
            sales=memory['sales']
            assert ledger['receipts']==sum(s['minor'] for s in sales)
            tables['control'].append(dict(run=key,actor=actor,policy=versions[actor],
                **{k:ledger[k] for k in ('payments','receipts','sharedPayments')},
                **{k:stats[k] for k in ('calls','conflicts','switched','continued','completed','cancelled','late',
                    'failedSupply','forecasts','errors','absoluteError','dropped')},
                pending=len(stats['pending']),active=int(stats['active'] is not None),
                fallbacks=compact(stats['fallbacks']),failures=compact(stats['failures'])))
            for project in memory['investments']:
                evidence=project['evidence']
                tables['assets'].append(dict(run=key,actor=actor,**{k:project[k] for k in
                    ('goal','item','started','requested','deployed','useful','paidAfterUse','status','actualCost','cost','forecast','horizon')},
                    **evidence))
    exp=tables['experiments'][-1]
    for k in ('minAvailable100','minAvailable','minBalance'):
        exp[k]=min((p[k] for p in participants if p[k] is not None),default=None)
    other=sorted(participants,key=lambda p:(-p['capital'],p['actor']))[2:]
    exp.update(restSales=sum(p['sales'] for p in other),restFlow=sum(p['operatingCash'] for p in other),
        unfilled=sum(p['unfilled'] for p in participants),lostOrders=sum(p['lostOrders'] for p in participants),
        diagBytes=(run/'economy-diagnostics.json').stat().st_size,
        ticksPerSecond=round(length/exp['simulationSeconds'],2))
    changes=[x for x in tables['control'] if x['run']==key]
    exp['switches']=sum(x['switched'] for x in changes) if changes else None
    if key[-1]=='F':
        exp['switches']=sum(r.startswith('A2,') and r.endswith(',True') for r in (folder/'log').read_text().splitlines())
    if 'V2P631' in versions.values():
        trace(key,run,changes,tables)
    print(key,*(exp[k] for k in ('capital','sales','operatingCash','output','switches','crises','policyUs')),flush=True)
    return info


def trace(key,run,changes,tables):
    with Archive(run/NAME) as archive:
        for row in changes:
            count=0
            for index in archive.find(row['actor'],0):
                turn=json.loads(archive.line(index,observation=False))
                review=(turn['decision'].get('business') or {}).get('review','')
                if not review.startswith('E631 '):
                    continue
                count+=1
                c=json.loads(review[5:])
                assert c['actor']==row['actor'] and turn['tick']==c['tick']
                pair={m+k:x[k] for m,x in [('a',c['first']),('b',c['second'])] for k in
                      ('excluded','end','paidAt','gross','costs','flow','minimum','idle','stock','inputs','atReview','contested','units','ownerTicks')}
                tables['conflicts'].append(dict(run=key,**{k:c[k] for k in ('tick','actor','plant','workshop','item',
                    'original','constraint','supply','source','sources','horizon','reviewAt','selected','reason','deadline','expectedArrival')},
                    wait=None if c.get('wait') is None else compact(c['wait']),**pair))
            assert count==row['conflicts'], (key,row['actor'],count,row['conflicts'])


def collect(tables):
    # Сводим непересекающиеся блоки 100 тиков в интервалы 1000. Остатки берём на правой границе.
    chunks=defaultdict(list)
    for row in tables['windows']:
        chunks[row['run'],row['actor'],row['start']//1000].append(row)
    result=[]
    for (run,actor,_),rows in chunks.items():
        reasons=Counter()
        for row in rows:
            reasons.update(json.loads(row['idle']))
        result.append(dict(run=run,actor=actor,start=rows[0]['start'],end=rows[-1]['end'],
            **{k:sum(r[k] for r in rows) for k in rows[0] if k not in ('run','actor','start','end','idle','availableMinor')},
            idle=compact(reasons),availableMinor=rows[-1]['availableMinor']))
    tables['windows']=result
    for row in tables['decision-summary']:
        row['version']=KINDS[row['kind']]
        row.pop('reviews')
    for row in tables['recovery-cases']:
        row['version']=next(p['version'] for p in tables['participants'] if p['run']==row['run'] and p['actor']==row['actor'])
    for row in tables['industries']:
        members=[p for p in tables['participants'] if p['industry']==row['industry'] and p['run']==row['run']]
        row['paidUnits']=sum(p['paidUnits'] for p in members)
    exp={e['run']:e for e in tables['experiments']}
    for who,base in [('B','A'),('C','B'),('F','B'),('P','B'),('P','C'),('P','F'),('P','A')]:
        for k in ('operatingCash','sales','capital','median','cash','output','paidUnits','inventory','investment',
                  'crises','noInputs','noBoxes','noSpace','elsewhere','rest','restFlow','restSales','processingEstimate'):
            xs=[exp[s+who][k]-exp[s+base][k] for s in PLAN['sets']]
            tables['effects-worlds'].append(dict(pair=who+'-'+base,measure=k,**dict(zip(PLAN['sets'],xs)),**summary(xs)))


def main(root,old,out):
    refs=read(DOC.parent/'e6-a2/data/manifest.json')
    # В E6.A2 после ea64b3d4 в master вошли исследования без изменения рабочих источников.
    subprocess.run(['git','diff','--exit-code',PLAN['control'],PLAN['base'],'--','src','config','scenarios','scripts/e63_run.py'],check=True)
    inputs={k:sha(Path(k)) for k in refs['sha256'] if k.startswith(('config/','scenarios/','global.'))}
    assert all(v==refs['sha256'][k] for k,v in inputs.items())
    data=defaultdict(list)
    runs={}
    keys=['TB']+[s+m for s in PLAN['sets'] for m in 'ABCFP' if s+m!='TB']
    if (root/'M1').exists():
        keys+=['M1','M0']
    for key in keys:
        historical=key in PLAN['reuse']
        info=detail(key,old if historical else root,data)
        runs[key]=info
        if key=='TB' or historical:
            for field in ('configHash','stateHash','controllerStateHash','diagnosticsSha256','scenarioSha256',
                          'settingsSha256','t0Sha256','files','runtime'):
                assert info[field]==refs['runs'][key][field], (key,field)
        if key=='NF':
            assert info['dlls']==refs['runs']['TF']['dlls']
    for code in set(k[0] for k in keys):
        group=[k for k in keys if k[0]==code]
        for k in ('configHash','scenarioSha256','settingsSha256','t0Sha256','runtime'):
            assert len({runs[x][k] for x in group})==1,(group,k)
    collect(data)
    for name in ('experiments','participants','industries','windows','logistics','decision-summary','recovery-cases',
                 'assets','control','conflicts','city','migration','speed','phases','effects-worlds'):
        if data[name]:
            csv_file(out/(name+'.csv'),data[name])
    assert used(root)<=PLAN['limit']
    save(out/'manifest.json',dict(used=used(root),inputs=inputs,pairTicks=sum(read(p)['cost'] for p in root.glob('pairs/*/cost.json')),
        recheckTicks=sum(read(p)['cost'] for p in root.glob('recheck/*/cost.json')),reuse=PLAN['reuse'],runs=runs))


if __name__=='__main__':
    main(*map(Path,sys.argv[1:]))

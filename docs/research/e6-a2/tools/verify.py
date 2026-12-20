"""Быстрые проверки опубликованного среза и необязательная сверка независимого повтора."""
from pathlib import Path
import csv
import json
import sys
import hashlib
from worlds import BASE,RUNS,SETS

def read(path):
    return json.loads(path.read_bytes())

def csvrows(root,key):
    with (root/(key+'.csv')).open() as stream:
        return list(csv.DictReader(stream))

def common(root):
    meta=read(root/'manifest.json')
    runs=meta['runs']
    assert meta['base']==BASE and runs.keys()==RUNS.keys()
    for path,digest in meta['sha256'].items():
        assert hashlib.sha256(Path(path).read_bytes()).hexdigest()==digest,path
    assert hashlib.sha256(Path(__file__).with_name('plans.py').read_bytes()).hexdigest()=='db1f4638988d461ffabf0ae382d90b3df7b3ea82ee1ed079a8587213ffa275aa'
    exp={r['run']:r for r in csvrows(root,'experiments')}
    people=csvrows(root,'participants')
    edits=csvrows(root,'interventions')
    assert exp.keys()==runs.keys()
    for key,spec in RUNS.items():
        total=exp[key]
        actors=[x for x in people if x['run']==key]
        assert len(actors)==spec[1] and int(total['seed'])==spec[0] and int(total['ticks'])==spec[3]
        assert all(r['version']==spec[2] for r in actors)
        for k in ('capital','delta','cash','operatingCash','investment','output','paidUnits','sales','internal',
                  'imports','meanStockBase','manualUnits','machineUnits','batches','noInputs','noBoxes','noSpace','elsewhere'):
            assert sum(int(x[k]) for x in actors)==int(total[k]),(key,k)
        if key[-1] in 'DKF':
            assert sum(int(x['changed']) for x in edits if x['run']==key)==int(total['changed'])
        for field in ('configHash','scenarioSha256','settingsSha256','t0Sha256','runtime'):
            assert runs[key][field]==runs[key[0]+'B'][field]
        same=key[0]+('A' if key[-1] in 'AB' else 'D')
        assert runs[key]['dlls']==runs[same]['dlls']
    for group in SETS:
        for f in ('stateHash','controllerStateHash','files','diagnosticsSha256'):
            assert runs[group+'B'][f]==runs[group+'D'][f],(group,f)
    forks=read(root/'forks.json')
    assert [(r['source'],r['mode']) for r in forks]==[('TD','D'),('TD','K'),('UD','K'),('HD','K')]
    assert forks[0]['base']==forks[0]['continuation']
    for fork in forks:
        for field,key in [('world','stateHash'),('controller','controllerStateHash')]:
            assert fork['base'][field]==runs[fork['source']][key]
    ref=[json.loads(line) for line in (root/'reference.jsonl').read_text().splitlines()]
    assert len(ref)==8 and len({r['opening'] for r in ref[3:]})==1
    assert sum(r['ticks'] for r in ref)==meta['fixtureTicks']==5793
    assert meta['worldTicks']==sum(x['ticks'] for x in runs.values())==90000
    assert meta['worldTicks']+meta['fixtureTicks']+sum(x['end']-x['start'] for x in forks)==99793
    for row in ref[3:]:
        assert sum(row['cashBook'].values())==row['cash']-row['before']['moneyMinor']
        assert row['gross']==row['cashBook'].get('CapitalSettlement',0)
    for r in csvrows(root,'trades'):
        assert r['collected']==r['qty']
    for group in SETS:
        for mode in 'AB':
            assert sum(int(r['paid']) for r in csvrows(root,'trades') if r['run']==group+mode)==int(exp[group+mode]['internal'])
    assert sum(int(x['overlapCount']) for x in csvrows(root,'attribution'))==202
    audit=read(root/'audit.json')
    assert audit['ledger']==2000 and sum(p['Receipts'] for p in audit['projects'])==4000
    assert audit['duplicate']['capitalScore'] is None and not audit['comparison'][2]['offers']
    assert {r['capitalScore'] for r in audit['ranks']}=={1083,2166,4333}
    plans=csvrows(root,'plans')
    assert len(plans)==60
    for r in plans:
        upper=next(x for x in plans if x['recipe']==r['recipe'] and x['case']==r['case'] and x['mode']=='oracle')
        assert int(upper['net'])-int(r['net'])==int(r['regret'])>=0
    print(root,'OK: 15 миров, 4 продолжения, 8 подготовленных опытов, 99 793 тика, 60 планов')
    return runs

def compare(left,right):
    a=common(left)
    b=common(right)
    for k in RUNS:
        for field in ('configHash','stateHash','controllerStateHash','scenarioSha256','settingsSha256','t0Sha256','diagnosticsSha256','files'):
            assert a[k][field]==b[k][field],(k,field)
    transient={'simulationSeconds','elapsedSeconds','policyMs','policyUs','strategicUs','operationalUs',
               'peakBytes','archiveBytes','hashMs','cpuSeconds','economyMs','saveDiagnosticsMs'}
    def comparable(folder):
        return [{k:v for k,v in x.items() if k not in transient} for x in csvrows(folder,'experiments')]
    assert comparable(left)==comparable(right),'experiments.csv'
    for f in left.glob('*.csv'):
        if f.stem in ('experiments','phases'):continue
        assert csvrows(left,f.stem)==csvrows(right,f.stem),f
    for name in ('audit.json','forks.json','reference.jsonl'):
        assert (left/name).read_bytes()==(right/name).read_bytes(),name
    print('Совпали хеши, детерминированные таблицы, микропробы и эталоны')

if __name__=='__main__':
    if not __debug__: raise RuntimeError('Запустить без -O')
    (common if len(sys.argv)==2 else compare)(*map(Path,sys.argv[1:]))

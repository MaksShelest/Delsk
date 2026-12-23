"""Сверка одного каталога запусков. Отдельно от таймера игры."""
import csv
import hashlib
import json
from pathlib import Path
import sys

DOC = Path(__file__).resolve().parents[1]
sys.path.insert(0,str(DOC.parent/'e6-7-4/tools'))
from verify74 import read, digest, summary, recovery, TIMING


def game(row):
    # В прежних версиях отсутствовало поле необязательного окна потребления.
    if row.get('consumerSignals') is None:
        row.pop('consumerSignals',None)
    return {k:v for k,v in row.items() if k not in ('researchMode','perTickHashes','emptyStateHash')}


def compare(a,b):
    names = {f.name for f in a.iterdir() if f.is_file()} - TIMING
    assert names == {f.name for f in b.iterdir() if f.is_file()} - TIMING
    assert game(summary(a)) == game(summary(b))
    files = {}
    for name in sorted(names - {'summary.json','metrics.csv'}):
        if name in ('manifest.json','resolved-settings.json','economy-diagnostics.json','metrics-format.json'):
            assert game(read(a/name)) == game(read(b/name)), name
        else:
            assert digest(a/name) == digest(b/name), name
            files[name] = digest(a/name)
    with (a/'metrics.csv').open() as f, (b/'metrics.csv').open() as g:
        rows = list(csv.DictReader(f))
        other = list(csv.DictReader(g))
    assert len(rows) == len(other) == summary(a)['tick']
    matched = []
    for left,right in zip(rows,other):
        expected, actual = left.pop('state_hash'), right.pop('state_hash')
        assert left == right and len(expected)==64, left
        if actual:
            assert actual == expected
            matched.append(int(left['tick']))
    sparse = summary(b).get('researchMode') == 'fast'
    if sparse:
        assert matched == list(range(1000,len(rows)+1,1000)), matched
    else:
        assert len(matched)==len(rows)
    return dict(a=a.parent.name,b=b.parent.name,ticks=len(rows),hashes=len(matched),sparseTicks=matched if sparse else None,
                world=summary(a)['stateHash'],controller=summary(a)['controllerStateHash'],equalFiles=files)


def record(d):
    p=read(d/'run-progress.json')
    cost=read(d.parent/'cost.json')
    assert p['status']=='completed' and cost['exit']==0 and p['workerLimit']==2 and p['indexedHistory']
    hp=read(d/'host-profile.json')
    phases={x['phase']:x for x in hp['phases']}
    def seconds(k):
        return round(phases.get(k,{}).get('milliseconds',0)/1000,4)
    fast = p.get('researchMode')=='fast'
    assert phases.get('state-hash',{}).get('calls',0)==(0 if fast else cost['ticks'])
    assert fast != p['pipelineHashes']
    if fast:
        assert not any(k in phases for k in ['hash-prepare','hash-serialize','hash-wait'])
    points={x['tick']:x for x in map(json.loads,(d/'performance.jsonl').read_text().splitlines())}
    windows=[]
    for i in range(0,len(hp['windows']),10):
        w=hp['windows'][i:i+10]
        start,end=w[0]['from'],w[-1]['to']
        pt=points[end]
        windows.append(dict(run=d.parent.name,start=start,end=end,
                tps=round((end-start)*1000/sum(x['milliseconds'] for x in w),3),
                managed=pt['gc']['managedBytes'],rss=pt['workingSetBytes'],
                hashMs=round(pt['phases'].get('state-hash',{}).get('milliseconds',0),2),
                **{k:v for k,v in pt['scale'].items() if type(v) is int}))
    stats=dict(run=d.parent.name,ticks=cost['ticks'],wall=cost['seconds'],startupMs=summary_ms(d),sim=round(p['simulationSeconds'],3),
               exportMs=round(hp['exportMilliseconds'],2),tps=round(cost['ticks']/p['simulationSeconds'],3),
               first=windows[0]['tps'],last=windows[-1]['tps'],rssKiB=max(cost['peakKiB'],p['peakWorkingSetBytes']//1024),allocated=p['allocatedBytes'],
               peakManagedSample=max(x['gc']['managedBytes'] for x in points.values()),**p['gc'],
               disk=sum(x.stat().st_size for x in d.parent.rglob('*') if x.is_file()),checkpointS=round(p['checkpointSeconds'],3),
               **{k:seconds(k) for k in ('state-hash','hash-prepare','hash-sha256','hash-wait','hash-serialize','save-encode','save-verify-new','save-gzip','observations','history-record','core-step')})
    return stats,windows


def summary_ms(d):
    return round(read(d/'summary.json')['startupMilliseconds'] or 0,3)


def table(name,rows):
    with (DOC/'data'/name).open('w',newline='') as f:
        writer=csv.DictWriter(f, fieldnames=list(dict.fromkeys(k for r in rows for k in r)),lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def main(root):
    def run(case):
        return root/case/'run'
    pairs=[('base-C',k) for k in ('modes-12-fast-42','tech-12-scientific-42','tech-12-fast-42')]
    if (run('market-13-scientific-42')/'summary.json').exists():
        pairs.extend([('base-C','base-12-old-42'),('market-13-scientific-42','market-13-fast-42'),('base-C','market-12-scientific-42'),
                      ('base-C','market-12-fast-42')])
    comparisons=[compare(run(a),run(b)) for a,b in pairs]
    stats,windows,proof=[],[],{}
    for folder in sorted(root.glob('*/run')):
        if not (folder/'summary.json').exists():
            continue
        key=folder.parent.name
        row,groups=record(folder)
        stats.append(row)
        windows+=groups
        proof[key]=dict(dlls=read(folder.parent/'cost.json')['dlls'],world=summary(folder)['stateHash'],
                        controller=summary(folder)['controllerStateHash'])
        if key.endswith('-resume'):
            proof[key]['recovery']=recovery(run(key.replace('-legacy','').removesuffix('-resume')),folder)
    table('performance.csv',stats)
    table('windows.csv',windows)
    (DOC/'data/evidence.json').write_text(json.dumps(dict(comparisons=comparisons,runs=proof),indent=2)+'\n')
    print(len(comparisons),'pairs',sum(x['ticks'] for x in stats),'ticks')


if __name__=='__main__':
    main(Path(sys.argv[1]).resolve())

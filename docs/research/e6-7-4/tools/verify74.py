"""Сравнение двух каталогов series74. Полные исходные данные остаются вне Git."""
from pathlib import Path
import csv
import hashlib
import json
import sys

DOC = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(DOC.parents[2]/'scripts'))
from research_decision_archive import Archive

TIMING = {'host-profile.json', 'recovery-times.jsonl', 'run-progress.json', 'performance.jsonl'}
TECH = {'startupMilliseconds', 'elapsedMilliseconds', 'averageMillisecondsPerTick', 'ramBytes', 'ramMeasurementReason'}


def read(path):
    return json.loads(path.read_bytes())


def digest(path):
    sha = hashlib.sha256()
    with path.open('rb') as f:
        for chunk in iter(lambda: f.read(1024*1024), b''):
            sha.update(chunk)
    return sha.hexdigest()


def summary(path):
    return {k:v for k,v in read(path/'summary.json').items() if k not in TECH}


def compare(a, b):
    # Строгое сравнение, включая порядок, приватную историю каждого участника
    # и метрики каждого тика. Различаться могут только измерители процесса.
    aa, bb = a/'run', b/'run'
    with (aa/'metrics.csv').open() as f, (bb/'metrics.csv').open() as g:
        for n, line in enumerate(f):
            assert line == g.readline(), (a, b, 'first metric difference', n)
        assert not g.readline() and n == summary(aa)['tick']
    assert summary(aa) == summary(bb), (a, b, 'summary')
    def names(p):
        return {f.relative_to(p).as_posix() for f in p.rglob('*') if f.is_file()} - TIMING - {'summary.json'}
    assert names(aa) == names(bb), names(aa) ^ names(bb)
    hashes = {}
    for name in sorted(names(aa)):
        hashes[name] = digest(aa/name)
        assert hashes[name] == digest(bb/name), (a,b,name)
    assert 'decisions.dag.zip' in hashes
    for name in ('recovery.json', 'recovery.json.bak', 'game.json', 'controllers.json'):
        if (a/name).exists():
            assert digest(a/name) == digest(b/name), (a,b,name)
    if (a/'recovery.json.parts').exists():
        for path in (a/'recovery.json.parts').glob('*.gz'):
            assert digest(path) == digest(b/'recovery.json.parts'/path.name)
    s = summary(aa)
    return dict(a=a.name, b=b.name, ticksChecked=n, equalFiles=len(hashes), state=s['stateHash'],
                controller=s['controllerStateHash'], metrics=hashes['metrics.csv'],
                evidence=hashlib.sha256(json.dumps(hashes, sort_keys=True).encode()).hexdigest())


def recovery(a,b):
    # Runner начинает график и статсчётчики рынка на границе загруженной попытки.
    assert summary(a) == summary(b)
    names = ('metrics.csv','controllers.json','final-state.json','commands.jsonl','ledger.jsonl',
             'events.jsonl','commerce.jsonl','negotiations.json','agents.csv','labor.csv')
    for name in names:
        assert digest(a/name) == digest(b/name), name
    start = read(b/'run-progress.json')['startTick']
    assert start == 5000
    before, after = [read(d/'economy-diagnostics.json') for d in (a,b)]
    assert after['market']['fromExclusive'] == start
    for key in ('fromExclusive','counts'):
        before['market'].pop(key)
        after['market'].pop(key)
    assert before == after
    def samples(d):
        return {row['tick']:row for row in map(json.loads,(d/'economy-samples.jsonl').open()) if row['tick']>start}
    assert samples(a) == samples(b)
    with Archive(a/'decisions.dag.zip') as x, Archive(b/'decisions.dag.zip') as y:
        assert x.rows == y.rows
        for i in range(len(x.rows)):
            assert x.line(i) == y.line(i), ('observation', i)
        return dict(start=start, compared=names, expandedTurns=len(x.rows), commonSamples=len(samples(a)))


def metrics(folder):
    run=folder/'run'
    cost=read(folder/'cost.json')
    progress=read(run/'run-progress.json')
    assert progress['status']=='completed' and cost['exit']==0
    profile=read(run/'host-profile.json')
    phases={x['phase']:x for x in profile['phases']}
    times=[json.loads(line) for line in (run/'recovery-times.jsonl').open()] if (run/'recovery-times.jsonl').exists() else []
    windows=profile['windows']
    assert phases['state-hash']['calls'] == cost['ticks']
    assert progress['workerLimit'] == 2 and progress['indexedHistory'] and progress['pipelineHashes']
    points={p['tick']:p for p in map(json.loads,(run/'performance.jsonl').open())}
    saves={t['tick']:t for t in times}
    intervals=[]
    previous=0
    for i in range(0,len(windows),10):
        g=windows[i:i+10]
        start,end=g[0]['from'],g[-1]['to']
        # У первого heartbeat на границе может ещё быть незавершённый SHA-256.
        point=points[end]
        hashed=point['phases']['state-hash']
        assert hashed['calls']==end-progress['startTick'], (folder,end,hashed['calls'])
        cache=point['scale']['cache']
        intervals.append(dict(run=folder.name,start=start,end=end,
                msPerTick=round(sum(p['milliseconds'] for p in g)/(end-start),5),
                hashMs=round(hashed['milliseconds']-previous,3),
                ledgerBytes=cache['ledgerBytes'],commandBytes=cache['commandBytes'],
                checkpointMs=saves.get(end,{}).get('elapsedMs'),saveBytes=saves.get(end,{}).get('bytes')))
        previous=hashed['milliseconds']
    row=dict(run=folder.name,ticks=cost['ticks'],wall=cost['seconds'],seconds=round(progress['simulationSeconds'],3),
             tps=round(cost['ticks']/progress['simulationSeconds'],3),cpu=round(progress['cpuAverage'],3),
             rssKiB=cost['peakKiB'],allocated=progress['allocatedBytes'],**progress['gc'],
             read=cost['io']['read_bytes'],write=cost['io']['write_bytes'],logicalReads=cost['io']['rchar'],
             logicalWrites=cost['io']['wchar'],checkpoints=len(times),saveMs=sum(i['elapsedMs'] for i in times),
             lastSaveBytes=times[-1]['bytes'] if times else None,exportMs=round(profile['exportMilliseconds'],2),
             hashBytes=profile['counters']['canonicalBytes'],events=progress['scale']['events'],
             commands=progress['scale']['commands'],postings=progress['scale']['postings'])
    for name in ('hash-prepare','hash-serialize','hash-sha256','hash-wait','state-hash','core-step','observations',
                 'decision-barrier','policy','history-record','economy-snapshot','save-verify-new','save-compression','save-encode','save-gzip'):
        row[name]=round(phases.get(name,{}).get('milliseconds',0),2)
    for name in ('history-record','hash-serialize','observations'):
        row[name+'Bytes']=phases[name]['allocatedBytes']
    return row,intervals


def write_csv(name,rows):
    with (DOC/'data'/name).open('w',newline='') as f:
        writer=csv.DictWriter(f,list(rows[0]),lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def main(root):
    pairs=[]
    rows=[]
    windows=[]
    for case in ('C-warm','C','C-resume','A','V7','D','V6','V5','C-second'):
        a,b=[root/(version+'-'+case) for version in ('base','opt')]
        pairs.append(compare(a,b))
        for d in (a,b):
            r,w=metrics(d)
            rows.append(r)
            windows.extend(w)
    pairs.append(compare(root/'base-C',root/'opt-C-second'))
    pairs.append(compare(root/'opt-C',root/'base-C-second'))
    for case in ('C','C-resume'):
        pairs.append(compare(root/('base-'+case),root/('final-'+case)))
        r,w=metrics(root/('final-'+case))
        rows.append(r)
        windows.extend(w)
    resume={v:recovery(root/(v+'-C/run'),root/(v+'-C-resume/run')) for v in ('base','opt','final')}
    write_csv('performance.csv',rows)
    write_csv('windows.csv',windows)
    write_csv('identity.csv',pairs)
    value=dict(resume=resume,ticks=sum(r['ticks'] for r in rows),
               binaries={v:read(root/(v+'-C')/'cost.json')['dlls'] for v in ('base','opt','final')})
    (DOC/'data/evidence.json').write_text(json.dumps(value,indent=2)+'\n')
    print(value['ticks'],'тиков, все сравнения прошли')


if __name__=='__main__':
    main(Path(sys.argv[1]))

"""E6.1.1. Только сверка первичных данных, без запуска симуляции."""
import argparse
import base64
import csv
import gzip
import hashlib
import json
from pathlib import Path
import tempfile

from e61_results import SOURCES, audit, digest, economy, intervals, lines, read, timing, write
from research_checkpoint import pages, unpack


def contents(path):
    item = read(path)
    result = hashlib.sha256()
    if item['formatVersion']==3:
        assert hashlib.sha256(item['payloadJson'].encode()).hexdigest()==item['sha256']
        result.update(gzip.decompress(base64.b64decode(item['payloadJson'],validate=True)))
    else:
        assert item['formatVersion']==4
        for _,raw,n in pages(item):
            result.update(unpack(raw,n))
    return result.hexdigest()


def match(a,b):
    hashes = {}
    for name in (*SOURCES[:-1], 'scenario.json','controllers.json','research-modifications.json','economy-samples.jsonl'):
        hashes[name] = digest(a/name)
        assert hashes[name]==digest(b/name),name
    first,second = [read(run/'economy-diagnostics.json') for run in (a,b)]
    diff = sorted(k for k in set(first)|set(second) if first.get(k)!=second.get(k))
    assert not diff,diff
    inspections = [contents(next((run/'world-checkpoints').glob('t*.checkpoint.json'))) for run in (a,b)]
    assert inspections[0]==inspections[1],inspections
    return dict(matched=hashes,sessionUtf8Sha256=inspections[0],diagnosticsDelta=diff,
                absentVsNull=sorted(set(first)^set(second)))


def disk(directory):
    return sum(p.stat().st_size for p in directory.rglob('*') if p.is_file())


def measure(run):
    entry,windows = timing(run)
    profile = read(run/'host-profile.json')
    progress = read(run/'run-progress.json')
    phases = progress['phases']
    inv = {k[10:]:round(v['milliseconds'],2) for k,v in phases.items() if k.startswith('invariant-')}
    entry['invariantsMs'] = round(sum(inv.values()),2)
    entry['invariantCalls'] = phases['invariant-ValidateLandInvariants']['calls']
    entry['invariants'] = inv
    entry['phasesMs'].update({k:round(phases[k]['milliseconds'],3) for k in ('hash-wait','export-decisions') if k in phases})
    assert phases['hash-sha256']['calls']==entry['tick']
    entry.update(inspection=next((run/'world-checkpoints').glob('t*.checkpoint.json')).stat().st_size,
                 history=read(run/'decisions-storage.json'), runBytes=disk(run),attemptBytes=disk(run.parent),
                 workers=progress['workerLimit'],cpuSeconds=progress.get('cpuSeconds'),
                 lastCheckpoint=list(lines(run/'recovery-times.jsonl'))[-1],
                 meanTps=entry['tick']/entry['simulationSeconds'],
                 source=read(run/'manifest.json').get('commit'))
    for k in ('save-raw-bytes','save-reused-raw','save-page-written-bytes'):
        entry[k] = profile['counters'].get(k)
    return entry,windows


def reuse(folder):
    previous = set()
    rows = []
    for tick,path in [(48000,folder/'recovery.json.bak'),(49000,folder/'recovery.json'),
                      (50000,folder/'run/world-checkpoints/t50000.checkpoint.json')]:
        pageset = json.loads(read(path)['payloadJson'])
        same = [p for p in pageset if p['sha256'] in previous]
        def totals(parts):
            return dict(count=len(parts),plain=sum(p['plain'] for p in parts),packed=sum(p['bytes'] for p in parts))
        rows.append(dict(tick=tick,**totals(pageset),matched=totals(same) if previous else None))
        previous = {p['sha256'] for p in pageset}
    return rows


def report(args):
    root,old,out = args.root,args.old,args.out
    out.mkdir(parents=True,exist_ok=True)
    results = {}
    times = []
    checks = []
    for name,run in [('base',root/'base/run'),('short',root/'short/run'),('E6.1',old),('E6.1.1',root/'long/run')]:
        case,windows = measure(run)
        results[name] = case
        if name in ('base','short'):
            continue
        recovery = list(lines(run/'recovery-times.jsonl'))
        assert [row['tick'] for row in recovery]==list(range(1000,50000,1000))
        assert not any(row['skipped'] for row in recovery)
        checks.extend(dict(case=name,**row) for row in recovery)
        for row in intervals(windows):
            selected = [w for w in windows if row['start']<=w['start']<w['end']<=row['end']]
            for field in ('invariant-capital-budgetsMs','hash-waitMs'):
                if all(w.get(field) is not None for w in selected):
                    row[field]=round(sum(w[field] for w in selected),3)
            for field in ('managedBytes','lohBytes','checkpointTick','checkpointBytes','checkpointMs'):
                row[field]=selected[-1].get(field)
            times.append(dict(case=name,**row))
    write(out/'intervals.csv',times)
    write(out/'checkpoints.csv',checks)
    if (root/'resources.jsonl').exists():
        write(out/'memory.csv',({k:v for k,v in row.items() if k not in ('gc','cgroup')}|row['gc']|row['cgroup']
                            for row in lines(root/'resources.jsonl')))
    world = root/'long/run'
    for k,v in [('short',root/'base/run'),('E6.1.1',old)]:
        run = root/'short/run' if k=='short' else world
        result = match(v,run)
        result['expanded']=read(root/('history-short.json' if k=='short' else 'history.json'))
        assert all(result['expanded'][s]==read(v/'decisions-storage.json')[s] for s in ('sha256','uncompressedBytes'))
        results[k]['comparison']=result
    results['pageReuse']=reuse(world.parent)
    metrics=audit(world,args.archive)
    participants=list(economy(world))
    with tempfile.TemporaryDirectory() as temp:
        path=Path(temp)/'participants.csv'
        write(path,participants)
        assert path.read_bytes()==Path('docs/research/e6-1/participants.csv').read_bytes()
    metrics.update(treasuryMinor=read(world/'economy-diagnostics.json')['community'][-1]['city']['treasury'],
                   capitalMinor=[r['capital'] for r in participants if r['end']==50000],archiveBytes=args.archive.stat().st_size)
    results['economy']=metrics
    results['restore']={k:read(root/f'load-{k}.json') for k in ('old','new')}
    results['seeks']={d:{k:read(root/f'{d}-{k}.json') for k in ('single','group')} for d in ('base','short','long')}
    for k in ('single','group'):
        assert results['seeks']['base'][k]['sha256']==results['seeks']['short'][k]['sha256']
    results['synthetic']=read(root/'synthetic-final.json')
    results['micro']=list(lines(root/'worlds.jsonl'))
    with Path('docs/research/e6-1/real.csv').open() as stream:
        hashes={int(r['tick']):r['reference'] for r in csv.DictReader(stream) if r['revision']=='E6.1'}
    assert hashes=={r['tick']:r['reference'] for r in results['micro']}
    results['controls']=read(root/'control.json')
    results['continuation']=read(root/'continuation.json')
    continuation = results['continuation']
    for case in continuation:
        assert not case['diagnosticsDelta'],case
        if not case['sameArchive']:
            other = next(r for r in continuation if r['decisions']==case['decisions'])
            path = root/(other['name']+'-history.json')
            case['expanded'] = read(path)
            assert all(case['expanded'][s]==results['E6.1']['history'][s] for s in ('sha256','uncompressedBytes'))
    if (root/'sections.csv').exists():
        (out/'sections.csv').write_bytes((root/'sections.csv').read_bytes())
    results['ticks']=sum(r['ticks'] for r in results['controls']+results['continuation'])+sum(
        results[k]['tick'] for k in ('base','short','E6.1.1'))
    (out/'comparison.json').write_text(json.dumps(results,indent=2,ensure_ascii=False)+'\n')
    (out/'fields.csv').write_bytes((root/'fields.csv').read_bytes())


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('root','old','archive','out'):
        parser.add_argument(name,type=Path)
    report(parser.parse_args())

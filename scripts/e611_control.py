"""Адресные миры E6.1.1. Нужны выпущенные профили и каталог с новым длинным запуском."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import subprocess
import time

from e6a.worlds import RUNNER, CASES
from e61_results import read, digest, SOURCES
from research_decision_archive import records

VOTE = '--research-human algorithmic --research-continue-after-victory true --research-ballot self'.split()
NORMAL = '--economy-diagnostics true --economy-sample true'.split()
INDEX = '--compress-controller-turns true --indexed-history true'.split()
BASE = Path('docs/research/e6-1')


def start(root, name='M2'):
    area, rev, seed, count, _ = CASES[name]
    game = root/f'game-{name}.json'
    if not game.exists():
        game.write_text(json.dumps(dict(npcCount=count,difficulty='Medium',seed=seed)))
    return ['--script','baseline','--scenario',f'scenarios/vnext/{area}.json','--economy',
            str(root/'profiles'/f'real-v1-{rev}.json'),'--new-game',str(game),*VOTE]


def wait_status(out, process, condition):
    until = time.monotonic()+120
    while process.poll() is None and time.monotonic() < until:
        try:
            progress = read(out/'run-progress.json')
            if condition(progress):
                return progress
        except (OSError,ValueError):
            pass
        time.sleep(.05)
    raise RuntimeError(f'{out.name} did not reach expected boundary')


def run(root, name, end, args, *, index=True, stop=False, workers=2):
    out = root/name
    cmd = ['dotnet',RUNNER,'--ticks',str(end),'--progress','true','--output',str(out),
           *(INDEX if index else []),*args]
    with (root/(name+'.log')).open('x') as log:
        begin = time.monotonic()
        with subprocess.Popen(cmd,stdout=log,stderr=subprocess.STDOUT,
                              env=os.environ | dict(DELSK_WORKERS=str(workers))) as process:
            try:
                if stop:
                    wait_status(out, process, lambda p:p['tick'] >= 150)
                    (out/'control.json').write_text('{"action":"paused"}')
                    paused = wait_status(out,process,lambda p:p['status']=='paused')
                    time.sleep(.5)
                    assert read(out/'run-progress.json')['tick'] == paused['tick']
                    (out/'control.json').write_text('{"action":"running"}')
                    wait_status(out,process,lambda p:p['tick'] > paused['tick']+60)
                    (out/'control.json').write_text('{"action":"cancelled"}')
                code = process.wait(900)
            finally:
                if process.poll() is None:
                    process.kill()
        if code != (2 if stop else 0):
            raise RuntimeError(f'{name} exit {code}')
    total = round(time.monotonic()-begin,4)
    p = read(out/'run-progress.json')
    s = read(out/'summary.json')
    if stop:
        assert p['status']=='cancelled' and p['checkpointTick']==p['tick'] and p['pauseSeconds']>0
    else:
        assert p['status']=='completed' and s['tick']==end
    print(name,p['tick']-p['startTick'],total,flush=True)
    return dict(name=name, ticks=p['tick']-p['startTick'], start=p['startTick'],end=p['tick'],
                configHash=p['configHash'], stateHash=s['stateHash'],controllerStateHash=s['controllerStateHash'],
                pause=p['pauseSeconds'],seconds=total,simulation=p['simulationSeconds'],checkpoint=p['checkpointTick'],
                startupMs=s.get('startupMilliseconds'), workers=p['workerLimit'])


def controls(root):
    reference = read(BASE/'control.json')
    cases = []
    for case in ('M1','M2'):
        result = run(root,case,CASES[case][-1],start(root,case)+NORMAL)
        assert all(result[k]==reference[case][k] for k in ('configHash','stateHash','controllerStateHash'))
        cases.append(result)
    setup = start(root)
    single = run(root,'single',800,setup,workers=1)
    cases.append(single)
    assert single['stateHash']==reference['K'][0]['world']
    save = root/'stop.save'
    with ThreadPoolExecutor(2) as pool:
        a = pool.submit(run,root,'paused',800,setup+NORMAL+['--checkpoint',str(save),'--checkpoint-on-cancel','true'],stop=True)
        b = pool.submit(run,root,'parallel',800,setup+NORMAL+['--checkpoint',str(root/'parallel.save'),
                        '--checkpoint-interval','250','--host-profile','true'])
        cases.extend([a.result(),b.result()])
    cases.append(run(root,'resumed',800,['--load',str(save)]+VOTE+NORMAL))
    cases.append(run(root,'detailed',800,setup+NORMAL+['--research','true'],index=False))
    base = root/'single'
    cases.append(run(root,'replay',800,['--scenario',str(base/'scenario.json'),'--replay',str(base/'commands.jsonl'),
                                        '--research-modifications',str(base/'research-modifications.json')],index=False))
    for case in cases[2:]:
        if case['name']=='paused':
            continue
        assert case['stateHash']==single['stateHash']
        if case['name']=='replay':
            continue
        assert case['controllerStateHash']==single['controllerStateHash']
        dest = root/case['name']
        for name in SOURCES[:-1]:
            assert digest(base/name)==digest(dest/name), (case['name'],name)
        if dest!=base:
            from itertools import zip_longest
            for i,(one,two) in enumerate(zip_longest(records(base),records(dest))):
                assert json.loads(one)==json.loads(two), (case['name'],i)
    return cases


def resume(root,old):
    cases = []
    for name,file,workers in [('v3',old,1),('v4',root/'long/recovery.json',2)]:
        result = run(root,name,50000,['--load',str(file)]+VOTE+NORMAL+['--host-profile','true'],workers=workers)
        assert result['start']==49000
        before = root/'long/run'
        after = root/name
        for key in ('stateHash','controllerStateHash'):
            assert result[key]==read(before/'summary.json')[key]
        for source in SOURCES[:-1]:
            assert digest(before/source)==digest(after/source),source
        a,b = [read(f/'economy-diagnostics.json') for f in (before,after)]
        result['diagnosticsDelta'] = sorted(k for k in set(a)|set(b) if a.get(k)!=b.get(k))
        result['decisions'] = read(after/'decisions-storage.json')['archiveSha256']
        result['sameArchive'] = result['decisions']==read(before/'decisions-storage.json')['archiveSha256']
        cases.append(result)
    return cases


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('root',type=Path)
    parser.add_argument('--old',type=Path,help='Продолжить прежнюю и новую t49000 вместо коротких миров')
    args = parser.parse_args()
    root = args.root
    dest = root/('continuation.json' if args.old else 'control.json')
    cases = resume(root,args.old) if args.old else controls(root)
    dest.write_text(json.dumps(cases,indent=2)+'\n')

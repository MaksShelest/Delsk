"""Проверка парного опыта и сводка счётчиков хоста для E6.18."""
import argparse
import csv
import json
from pathlib import Path
import subprocess
import sys


HERE = Path(__file__).resolve().parent
DATA = HERE / 'data'
PHASES = ['core-step', 'step-7', 'invariant-ValidateBilling', 'observations', 'policy',
          'history-record', 'sampling-including-hash', 'economy-observation', 'decision-journal',
          'invariant-ValidateLogisticsInvariants', 'invariant-ValidateDevelopmentBuildings',
          'invariant-ValidateCapitalDemandInvariants', 'invariant-accounts-and-inventories',
          'field-record-PersonalAccount', 'field-record-Retail', 'field-record-Fleet',
          'save-encode', 'save-gzip', 'save-write-flush', 'save-verify-new']


def save(file, rows):
    with (DATA/file).open('w', newline='', encoding='utf-8') as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0].keys(), lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def samples(file, world, stage):
    """Доля времени основного потока по стекам .NET, включая вложенные вызовы."""
    scope = json.loads(file.read_bytes())
    methods = ('ObserveControllers', 'Decide', 'RecordTurn', 'ValidateInvariants',
               'ValidateBilling', 'PersonalTicks', 'VehiclePath', 'FindPath', 'FindOriented',
               'CapitalOf', 'RoadCapital', 'LogisticsPlan', 'SessionMeasurements.End')
    names = [f['name'].partition('(')[0] for f in scope['shared']['frames']]
    target = {i: k for i, method in enumerate(names) for k in methods if method.endswith('.' + k)}
    for thread in scope['profiles']:
        stack = []
        hits = dict.fromkeys(methods, 0)
        start = thread['startValue']
        main = False
        for e in thread['events']:
            if e['at'] > start:
                for k in {target[f] for f in stack if f in target}:
                    hits[k] += e['at'] - start
            start = e['at']
            if e['type'] == 'O':
                stack.append(e['frame'])
                main |= 'Program.<Main>' in names[e['frame']]
            else:
                frame = stack.pop()
                assert frame == e['frame']
        if main:
            duration = start - thread['startValue']
            return dict(world=world, stage=stage, durationMs=round(duration,2),
                        **{k:round(100*t/duration,2) for k,t in hits.items()})
    raise ValueError(f'Нет стека главного потока в {file}')


def windows(file, name):
    snapshots = {}
    keep = (2000,3000,7000,8000)
    for line in file.open():
        row = json.loads(line)
        if row['tick'] in keep:
            snapshots[row['tick']] = row
    for start in keep[::2]:
        a,b = snapshots[start], snapshots[start+1000]
        def delta(phase):
            return b['phases'][phase]['allocatedBytes'] - a['phases'][phase]['allocatedBytes']
        yield dict(world=name, start=start, end=start+1000,
                   events=b['scale']['events'], ledger=b['scale']['postings'],
                   cpu=round(b['cpuSeconds']-a['cpuSeconds'],3),
                   alloc=b['allocatedBytes']-a['allocatedBytes'],
                   **{k:delta(k) for k in ('core-step','observations','policy','history-record',
                       'economy-observation','invariant-ValidateBilling','invariant-ValidateLogisticsInvariants')})


def collect(root, names):
    costs, phases = [], []
    for name in names:
        folder = root/name
        def read(stem):
            return json.loads((folder/(stem + '.json')).read_bytes())
        cost = read('cost')
        summary = read('run/summary')
        progress = read('run/run-progress')
        assert cost['exit'] == 0 and summary['status'] == 'succeeded' and summary['tick'] == 8500
        assert str(progress['seed']) == '42' and not progress['perTickHashes']
        start = progress['startTick']
        assert start == (6500 if name == 'restored' else 0)
        costs.append(dict(world=name, revision=cost['revision'], start=start, end=summary['tick'],
                          invoices=len(read('run/billing')['invoices']),
                          **{k:progress['scale'][k] for k in ('events','turns','postings','commands')},
                          cpu=cost['cpu'], wall=cost['seconds'], peakKiB=cost['rssKiB'],
                          allocation=progress['allocatedBytes'], simulation=round(progress['simulationSeconds'],3),
                          checkpoint=round(progress['checkpointSeconds'],3), export=round(progress['exportSeconds'],3),
                          saveBytes=progress['checkpointBytes'], saveMs=progress['checkpointMs'],
                          state=summary['stateHash'], controller=summary['controllerStateHash'],
                          coreSha=cost['dlls']['Simulation.Core.dll'], runnerSha=cost['dlls']['Research.Runner.dll']))
        profile = read('run/host-profile')
        host = {row['phase']:row for row in profile['phases']}
        parts = ['public-economy', 'inspect', 'parcels', 'navigation', 'prices-resources']
        host.update({k:profile['observations']['parts'][k] for k in parts})
        for phase in PHASES + parts:
            if phase.startswith('save-') and start:
                continue
            row = host[phase]
            phases.append(dict(world=name, phase=phase, calls=row['calls'],
                               seconds=round(row['milliseconds']/1000,4), bytes=row['allocatedBytes']))
    assert len({(row['state'],row['controller']) for row in costs}) == 1
    assert len({row['calls'] for row in phases if row['phase']=='invariant-ValidateBilling'
                and row['world'] in ('base','optimized')}) == 1
    for name in names[1:]:
        subprocess.run([sys.executable, HERE.parent/'e6-10'/'compare.py', root/'base', root/name,
                        DATA/('perf-'+name+'.csv')],check=True)
    save('perf-windows.csv',[row for name in names if name != 'restored'
                            for row in windows(root/name/'run/performance.jsonl', name)])
    save('perf-runs.csv',costs)
    save('perf-phases.csv',phases)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('--traces', action='store_true',help='Ожидает <world>-<stage>.speedscope.json в out')
    args = parser.parse_args()
    collect(args.out,['base','optimized','restored'])
    if args.traces:
        save('perf-stacks.csv', [samples(args.out/f'{w}-{s}.speedscope.json',w,s)
                                for w in ('base','optimized') for s in ('early','warm')])

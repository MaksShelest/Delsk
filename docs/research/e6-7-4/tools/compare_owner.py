"""Сверка экономических ZIP плана C. Архивы открываются только на чтение."""
import argparse
import csv
import hashlib
import io
import json
from pathlib import Path
import zipfile


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read(path, horizon):
    with zipfile.ZipFile(path) as z:
        def rows(name):
            with z.open(name) as stream:
                yield from csv.DictReader(io.TextIOWrapper(stream, encoding='utf-8-sig', newline=''))

        def sha(name):
            with z.open(name) as stream:
                return hashlib.file_digest(stream, 'sha256').hexdigest()

        require(len(set(z.namelist())) == len(z.namelist()) and z.testzip() is None, 'Проверьте ZIP')
        m, s, perf = [json.loads(z.read(n+'.json')) for n in ('manifest','settings','performance-diagnostics')]
        require(m['attemptComplete'] and not m['incomplete'] and m['startTick'] == 0, 'Нужна полная попытка от t0')
        require(m['tick'] == m['target'] == s['horizon'] == horizon, 'Разный горизонт')
        require(m['seed'] == s['seed'] == 42 and m['configHash'], 'Проверьте seed и configHash')
        sim = s['simulation']
        require(sim['scenarioId'] == 'long_tract_v3' and sim['difficulty'] == 'Medium', 'Карта или сложность')
        require(s['economy']['id'] == 'real-economy-v1-12' and s['appliedCity']['movementSpeedMultiplier'] == 1,
                'Нужны экономика 1.12 и движение ×1.00')
        c = s['controllers']
        require(len(c) == 10 and all(a['kind'] == 'entrepreneur-v8-enterprise' and
                a['settings']['decisionIntervalTicks'] == 5 and a['settings']['cashReserveMinor'] == 6000 for a in c),
                'Проверьте V8, интервал и резерв')
        plan = json.loads((Path(__file__).resolve().parents[1]/'plans/C.json').read_bytes())
        require([(a['actorId'],a['industryId']) for a in s['startingSpecializationRoster']] ==
                list(enumerate(plan['opening']['frozen'], 1)), 'Другая расстановка участников')
        require(perf['recording'] == 'normal', 'Нужна запись Normal')
        ticks = [int(r['tick']) for r in rows('economy.csv')]
        require(ticks == [0,1] + list(range(30, horizon+1, 30)), 'Проверьте покрытие срезов')
        saves = [int(r['tick']) for r in rows('checkpoints.csv')]
        totals = perf['totals']
        measures = {k:totals.get(k) for k in ('simulationSeconds','serviceSeconds','exportSeconds','checkpointSeconds',
                    'allocatedBytes','peakWorkingSetBytes','gc','workerLimit','pipelineHashes','indexedHistory')}
        measures['phaseSeconds'] = {k:round(p['milliseconds']/1000,3) for k,p in totals['phases'].items()
                if k in ('state-hash','hash-prepare','hash-serialize','hash-sha256','hash-wait','history-record',
                         'core-step','observations','save-verify-new','save-gzip','economy-snapshot')}
        measures['windows'] = [{k:r.get(k) for k in ('start','end','simulationSeconds','state-hashMs','hash-waitMs',
                'workingSetBytes','managedBytes','lohBytes','gc_pauseMs','save-verify-newMs','allocatedBytes')}
                for r in rows('performance-windows.csv') if r['end'] != r['start']]
        # Даты упаковки, статистика исполнения и паспорт сборки не являются игровыми данными.
        for key in ('commit','runtimeVersion'):
            sim.pop(key, None)
        files = {name:sha(name) for name in z.namelist() if
                 (name.endswith('.csv') or name in ('analysis.json','city-economy.json'))
                 and name not in ('performance.csv','performance-windows.csv','checkpoints.csv')}
        return dict(series=m['series'], job=m['job'], attempt=m['attempt'], commit=m['commit'],
                    config=m['configHash'], rules=m['rules'], metricsVersion=m['metricsVersion'],
                    settings=s, measured=measures, files=files, checkpoints=saves,
                    expectedCheckpoints=saves == list(range(1000,horizon,1000)))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('old')
    parser.add_argument('new')
    parser.add_argument('--short',action='store_true',help='Проверить сам инструмент на t6000')
    args = parser.parse_args()
    a,b = [read(path, 6000 if args.short else 60000) for path in (args.old,args.new)]
    changed = [k for k in ('config','rules','metricsVersion','settings','checkpoints') if a[k]!=b[k]]
    tables = sorted(k for k in set(a['files'])|set(b['files']) if a['files'].get(k)!=b['files'].get(k))
    print(json.dumps(dict(differentInputs=changed,differentTables=tables,
        samples=[{k:v for k,v in m.items() if k not in ('settings','files')} for m in (a,b)]),
        indent=2,ensure_ascii=False))
    if changed or tables or not a['expectedCheckpoints'] or not b['expectedCheckpoints']:
        raise SystemExit(1)

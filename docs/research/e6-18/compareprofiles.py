"""E6.18.1. Сравнение полных тысяч тиков трёх длинных миров N42."""
import argparse
import hashlib
import json
from pathlib import Path
import re

from lateprofile import difference, save

# Цель, шаг сохранения, коэффициент движения и профиль экономики из cost.json.
WORLDS = {
    'long42': (92000, 45000, 1, 'real-v1-21.json'),
    'trade42': (100000, 40000, 1.2, 'real-v1-23-income70.json'),
    'cityLong42': (100000, 36000, 1.2, 'real-v1-23-city.json'),
}
PHASES = ['core-step', 'step-9', 'observations', 'policy', 'history-record',
          'invariant-ValidateBilling', 'invariant-ValidateDemolition',
          'invariant-ValidateLogisticsInvariants', 'save-verify-new']
STEP = 1000
TICK = re.compile(rb'"tick":(\d+)')


def read(path):
    return json.loads(path.read_bytes())


def check_run(root, final):
    target, interval, speed, economy = WORLDS[root.name]
    cost = read(root/'cost.json')
    game = read(root/'game.json')
    bots = read(root/'controllers.json')
    args = cost['command']
    flags = {'--checkpoint-interval': str(interval), '--decision-journal': 'off',
             '--indexed-history': 'true', '--host-profile': 'true', '--ticks': str(target),
             '--research-human': 'algorithmic', '--research-ballot': 'self'}
    if (game['seed'] != 42 or game['movementSpeedMultiplier'] != speed
            or game['difficulty'] != 'Medium' or game['npcCount'] != 10
            or not all(game['cityTrial'].values())
            or bots['generations'] != {str(i): 'V18' for i in range(1, 12)}
            or Path(args[args.index('--economy')+1]).name != economy
            or any(args[args.index(k)+1] != v for k, v in flags.items())):
        raise ValueError(f'{root.name} — настройки не совпадают с опытом')
    if final:
        if cost.get('exit') != 0:
            raise ValueError(f'{root.name} — нет успешного выхода процесса')
        progress = read(root/'run'/'run-progress.json')
        summary = read(root/'run'/'summary.json')
        export = read(root/'run'/'export-complete.json')
        if (progress['status'] != 'completed' or summary['status'] != 'succeeded'
                or not export['complete'] or export['controllerHistory'] != 'decisions.dag.zip'
                or not (progress['tick'] == summary['tick'] == export['tick'] == target)):
            raise ValueError(f'{root.name} — нет подтверждения завершения и экспорта')
    print(root.name, cost['revision'], cost['dlls']['Simulation.Core.dll'], cost['dlls']['Research.Runner.dll'])


def points(root, final, through):
    # Фиксируем объём при открытии и не читаем незаписанный конец последней строки.
    target = WORLDS[root.name][0]
    path = root/'run'/'performance.jsonl'
    result = {}
    digest = hashlib.sha256()
    completed = False
    last = -1
    with path.open('rb') as stream:
        left = path.stat().st_size
        while left:
            raw = stream.readline(left)
            if not raw.endswith(b'\n'):
                if final:
                    raise ValueError(f'{path} — незакрытая строка')
                break
            left -= len(raw)
            digest.update(raw)
            # У версии 3 верхний tick идёт перед вложенными tick. Не разбираем
            # большой словарь фаз в тысячах промежуточных строк.
            match = TICK.search(raw)
            if not match:
                raise ValueError(f'{path} — не найден верхний tick')
            tick = int(match[1])
            if tick < last:
                raise ValueError(f'{path} — нарушен порядок тиков на {tick}')
            last = tick
            if through is not None and tick > through:
                break
            if tick % STEP:
                continue
            row = json.loads(raw)
            if row['version'] != 3 or row['tick'] != tick:
                raise ValueError(f'{path} — неизвестный формат профиля')
            completed = tick == target and row['status'] == 'completed'
            if (row['status'] != 'running' or row['waitingForBallots']
                    or row['scale']['tick'] != tick or row['lastCompletedTick'] != tick):
                continue
            if (row['seed'] != '42' or row['target'] != target or row['startTick'] != 0
                    or row['researchMode'] != 'fast' or row['workerLimit'] != 1
                    or row['parallelChecks'] or row['perTickHashes'] or not row['indexedHistory']
                    or (tick and any(k not in row['phases'] for k in PHASES[:-1]))):
                raise ValueError(f'{path} — несовместимые счётчики на {tick}')
            # Первая граница включает прогрев. Позднее берём последнюю запись
            # running данного тика, включая возврат после голосования или сохранения.
            if tick or not result:
                row['digest'] = digest.hexdigest()
                row['phases'] = {k: row['phases'][k] for k in PHASES if k in row['phases']}
                result[tick] = row
    if final and not completed:
        raise ValueError(f'{path} — нет последней строки completed')
    if not completed:
        # Последний наблюдаемый тик ещё может получить запись с тем же номером.
        result.pop(last, None)
    if not result or sorted(result) != list(range(0, max(result)+1, STEP)):
        raise ValueError(f'{path} — пропуск границы тысячи')
    if len({r['configHash'] for r in result.values()}) != 1:
        raise ValueError(f'{path} — менялся configHash')
    return result


def window(world, a, b, final):
    row = dict(world=world, scope='final' if final else 'prefix', start=a['tick'], end=b['tick'])
    for k in ('cpuSeconds', 'elapsedSeconds', 'simulationSeconds', 'checkpointSeconds', 'allocatedBytes'):
        row[k] = round(b[k]-a[k], 6)
    row.update(rssMiB=round(b['workingSetBytes']/2**20, 2),
               peakMiB=round(b['peakWorkingSetBytes']/2**20, 2),
               managedMiB=round(b['gc']['managedBytes']/2**20, 2),
               lohMiB=round(b['gc']['lohBytes']/2**20, 2),
               pauseMs=round(b['gc']['pauseMs']-a['gc']['pauseMs'], 3),
               checkpointTick=b['checkpointTick'], checkpointBytes=b['checkpointBytes'],
               checkpointMs=b['checkpointMs'],
               **{k: b['scale'][k] for k in ('events', 'commands', 'postings', 'turns')})
    for k in PHASES:
        row[k+'Ms'] = round(difference(a, b, k), 3)
        row[k+'Bytes'] = difference(a, b, k, 'allocatedBytes')
    row['prefixSHA256'] = b['digest']
    return row


def compare(root, through, final):
    for w in WORLDS:
        check_run(root/w, final)
    data = {w: points(root/w, final, through) for w in WORLDS}
    common = min(max(p) for p in data.values())
    if final and any(max(data[w]) != WORLDS[w][0] for w in data):
        raise ValueError('Нет границы running на целевом тике')
    end = common if through is None else through
    if not 0 < end <= common or end % STEP:
        raise ValueError(f'Нужен общий срез, кратный 1000, не позднее {common}')
    rows = []
    for w, p in data.items():
        print(w, p[end]['configHash'], p[end]['digest'])
        rows.extend(window(w, p[t-STEP], p[t], final) for t in range(STEP, end+1, STEP))
    print('Итого за окно. Время в секундах, выделения в ГБ, память в МиБ.')
    print('| Мир | Тики | CPU | По часам | Симуляция | Тик/с | Выделено | Паузы GC | RSS | Пик | Куча | LOH | Событий |')
    print('|---|' + '---:|'*12)
    for start, stop in dict.fromkeys([(0, end), (5000, 10000), (end-5000, end)]):
        if stop > end or start < 0:
            continue
        for w, p in data.items():
            r = window(w, p[start], p[stop], final)
            print(f"| {w} | {start}–{stop} | {r['cpuSeconds']:.1f} | {r['elapsedSeconds']:.1f} | "
                  f"{r['simulationSeconds']:.1f} | {(stop-start)/r['simulationSeconds']:.2f} | "
                  f"{r['allocatedBytes']/1e9:.2f} | {r['pauseMs']/1000:.1f} | {r['rssMiB']:.0f} | "
                  f"{r['peakMiB']:.0f} | {r['managedMiB']:.0f} | {r['lohMiB']:.0f} | {r['events']} |")
    save('perf-matched.csv', rows)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('root', type=Path, help='каталог с тремя запусками')
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--through', type=int, help='общая граница промежуточного среза')
    mode.add_argument('--final', action='store_true', help='требовать закрытия всех трёх миров')
    args = parser.parse_args()
    try:
        compare(args.root, args.through, args.final)
    except (ValueError, KeyError, OSError) as exc:
        parser.error(str(exc))

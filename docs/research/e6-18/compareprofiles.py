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
CITY = 'cityLong42'
SPLIT = 60000
SCALE = ('events', 'commands', 'postings', 'turns')
TICK = re.compile(rb'"tick":(\d+)')


def read(path):
    return json.loads(path.read_bytes())


def check_run(root, final, *, stopped=False, loaded_from=None):
    target, interval, speed, economy = WORLDS[root.name]
    cost = read(root/'cost.json')
    args = cost['command']
    flags = {'--checkpoint-interval': str(interval), '--decision-journal': 'off',
             '--indexed-history': 'true', '--host-profile': 'true', '--ticks': str(target),
             '--research-human': 'algorithmic', '--research-ballot': 'self'}
    if stopped:
        flags['--checkpoint-on-cancel'] = 'true'
    if loaded_from:
        # При --load bench.py не создаёт game.json и controllers.json повторно.
        original = read(loaded_from/'cost.json')
        command = original['command']
        flags['--load'] = command[command.index('--checkpoint')+1]
        flags['--recovery-seed'] = '42'
        if cost['dlls'] != original['dlls'] or '--recover-backup' in args:
            raise ValueError(f'{root} — изменились сборки или источник восстановления')
    else:
        game = read(root/'game.json')
        bots = read(root/'controllers.json')
        if (game['seed'] != 42 or game['movementSpeedMultiplier'] != speed
                or game['difficulty'] != 'Medium' or game['npcCount'] != 10
                or not all(game['cityTrial'].values()) or '--load' in args
                or bots['generations'] != {str(i): 'V18' for i in range(1, 12)}
                or Path(args[args.index('--economy')+1]).name != economy):
            raise ValueError(f'{root} — настройки нового мира не совпадают с опытом')
    if any(args[args.index(k)+1] != v for k, v in flags.items()):
        raise ValueError(f'{root.name} — настройки не совпадают с опытом')
    if final:
        exit_code, end = (2, SPLIT) if stopped else (0, target)
        if cost.get('exit') != exit_code:
            raise ValueError(f'{root} — ожидался код выхода {exit_code}')
        progress = read(root/'run'/'run-progress.json')
        summary = read(root/'run'/'summary.json')
        export = read(root/'run'/'export-complete.json')
        if (progress['status'] != ('cancelled' if stopped else 'completed')
                or summary['status'] != ('cancelled' if stopped else 'succeeded')
                or progress['startTick'] != (SPLIT if loaded_from else 0)
                or progress['target'] != target or progress['waitingForBallots']
                or not export['complete'] or export['controllerHistory'] != 'decisions.dag.zip'
                or not (progress['tick'] == progress['lastCompletedTick'] == summary['tick'] == export['tick'] == end)):
            raise ValueError(f'{root} — нет подтверждения завершения и экспорта')
        if stopped:
            proof = progress['recoveryFile'] or {}
            if ((progress['failure'] or {}).get('code') != 'ResearcherCancelled'
                    or progress['checkpointTick'] != end or proof.get('tick') != end
                    or proof.get('sha256') != hashlib.sha256((root/'recovery.json').read_bytes()).hexdigest()):
                raise ValueError(f'{root} — не подтверждена остановка с сохранением на {end}')
    print(root.name, cost['revision'], cost['dlls']['Simulation.Core.dll'], cost['dlls']['Research.Runner.dll'])


def points(root, final, through, *, stopped=False, start=0):
    # Фиксируем объём при открытии и не читаем незаписанный конец последней строки.
    target = WORLDS[root.name][0]
    status, end = ('cancelled', SPLIT) if stopped else ('completed', target)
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
            completed = tick == end and row['status'] == status
            if (row['status'] != 'running' or row['waitingForBallots']
                    or row['scale']['tick'] != tick or row['lastCompletedTick'] != tick):
                continue
            if (row['seed'] != '42' or row['target'] != target or row['startTick'] != start
                    or row['researchMode'] != 'fast' or row['workerLimit'] != 1
                    or row['parallelChecks'] or row['perTickHashes'] or not row['indexedHistory']
                    or (tick != start and any(k not in row['phases'] for k in PHASES[:-1]))):
                raise ValueError(f'{path} — несовместимые счётчики на {tick}')
            # Первая граница включает прогрев. Позднее берём последнюю запись
            # running данного тика, включая возврат после голосования или сохранения.
            if tick != start or not result:
                row['digest'] = digest.hexdigest()
                row['phases'] = {k: row['phases'][k] for k in PHASES if k in row['phases']}
                result[tick] = row
    if final and (not completed or last != end or end not in result):
        raise ValueError(f'{path} — нет границы running и закрытия {status} на {end}')
    if not completed:
        # Последний наблюдаемый тик ещё может получить запись с тем же номером.
        result.pop(last, None)
    if not result or sorted(result) != list(range(start, max(result)+1, STEP)):
        raise ValueError(f'{path} — пропуск границы тысячи')
    if len({r['configHash'] for r in result.values()}) != 1:
        raise ValueError(f'{path} — менялся configHash')
    return result


def window(world, a, b, final):
    if a['startTick'] != b['startTick']:
        raise ValueError(f'{world} — попытка вычесть счётчики разных процессов')
    row = dict(world=world, scope='final' if final else 'prefix', start=a['tick'], end=b['tick'])
    if final:
        row.update(processStartTick=a['startTick'], manualPauseSeconds=round(b['pauseSeconds']-a['pauseSeconds'], 6),
                   activeSeconds=round(b['activeSeconds']-a['activeSeconds'], 6))
    for k in ('cpuSeconds', 'elapsedSeconds', 'simulationSeconds', 'checkpointSeconds', 'allocatedBytes'):
        row[k] = round(b[k]-a[k], 6)
    row.update(rssMiB=round(b['workingSetBytes']/2**20, 2),
               peakMiB=round(b['peakWorkingSetBytes']/2**20, 2),
               managedMiB=round(b['gc']['managedBytes']/2**20, 2),
               lohMiB=round(b['gc']['lohBytes']/2**20, 2),
               pauseMs=round(b['gc']['pauseMs']-a['gc']['pauseMs'], 3),
               checkpointTick=b['checkpointTick'], checkpointBytes=b['checkpointBytes'],
               checkpointMs=b['checkpointMs'],
               **{k: b['scale'][k] for k in SCALE})
    for k in PHASES:
        row[k+'Ms'] = round(difference(a, b, k), 3)
        row[k+'Bytes'] = difference(a, b, k, 'allocatedBytes')
    row['prefixSHA256'] = b['digest']
    return row


def compare(root, through, final):
    # Частичное завершение допустимо только для первого процесса cityLong42.
    split = final and read(root/CITY/'cost.json').get('exit') == 2
    for w in WORLDS:
        check_run(root/w, final, stopped=split and w == CITY)
    if split:
        second = root/'part2'/CITY
        check_run(second, final, loaded_from=root/CITY)
    data = {w: points(root/w, final, through, stopped=split and w == CITY) for w in WORLDS}
    if split:
        tail = points(second, final, through, start=SPLIT)
        before, after = data[CITY][SPLIT], tail[SPLIT]
        if (before['configHash'] != after['configHash']
                or any(before['scale'][k] != after['scale'][k] for k in SCALE)):
            raise ValueError(f'{CITY} — не совпали конфигурация или история на {SPLIT}')
        data[CITY].update({k: v for k, v in tail.items() if k > SPLIT})
    common = min(max(p) for p in data.values())
    if final and any(max(data[w]) != WORLDS[w][0] for w in data):
        raise ValueError('Нет границы running на целевом тике')
    end = common if through is None else through
    if not 0 < end <= common or end % STEP:
        raise ValueError(f'Нужен общий срез, кратный 1000, не позднее {common}')
    ranges = [(0, SPLIT), (SPLIT+STEP, end)] if split else [(0, end)]
    rows = []
    for w, p in data.items():
        for start, stop in ranges:
            print(w, start, stop, p[stop]['configHash'], p[stop]['digest'])
            rows.extend(window(w, p[t-STEP], p[t], final) for t in range(start+STEP, stop+1, STEP))
    print('Итого за окно. Время в секундах, выделения в ГБ, память в МиБ.')
    print('| Мир | Тики | CPU | Без ручных пауз | Симуляция | Тик/с | Выделено | Паузы GC | RSS | Пик | Куча | LOH | Событий |')
    print('|---|' + '---:|'*12)
    for start, stop in dict.fromkeys([*ranges, (5000, 10000), (end-5000, end)]):
        if stop > end or start < 0:
            continue
        for w, p in data.items():
            r = window(w, p[start], p[stop], final)
            active = p[stop]['activeSeconds'] - p[start]['activeSeconds']
            print(f"| {w} | {start}–{stop} | {r['cpuSeconds']:.1f} | {active:.1f} | "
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

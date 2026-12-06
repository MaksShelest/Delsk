#!/usr/bin/env python3
"""REA-01. Повторный разбор уже записанных таблиц и пилота скрытого найма.

Скрипт не исполняет экономику и не подменяет Core. Он читает CSV/JSON.
Каталог пилота по умолчанию — /tmp/rea01-pilot, если он ещё на диске.
Author: Шелестов Максим Евгеньевич.
"""
from __future__ import annotations

import csv
import json
import math
import sys
from decimal import Decimal
from pathlib import Path

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / 'scripts'))
from research_statistics import paired, student_t_critical, student_t_two_sided_p  # noqa: E402


def sign_test(differences):
    """Двусторонний точный знаковый критерий. Нули не голосуют."""
    nonzero = [value for value in differences if value != 0]
    n = len(nonzero)
    if n == 0:
        return {'nonzero': 0, 'positive': 0, 'pValue': 1.0}
    positive = sum(value > 0 for value in nonzero)
    smaller = min(positive, n - positive)
    tail = sum(math.comb(n, i) for i in range(smaller + 1))
    return {'nonzero': n, 'positive': positive, 'pValue': min(1.0, 2 * tail / 2 ** n)}


def coins(text):
    return Decimal(text.strip().replace(',', '.').replace(' ', ''))


def read_r2():
    path = ROOT / 'docs/verification/i10/r2-runs.csv'
    with path.open(encoding='utf-8-sig', newline='') as stream:
        return list(csv.DictReader(stream, delimiter=';'))


def i10_contrasts():
    rows = [row for row in read_r2() if row['Группа'] in ('Medium', 'Hard')]
    metrics = [name for name in rows[0] if name not in ('Прогон', 'Группа', 'Seed', 'Повтор', 'Статус', 'В статистике', 'Причина исключения')]
    report = []
    for metric in metrics:
        left, right = {}, {}
        for row in rows:
            target = left if row['Группа'] == 'Medium' else right
            target[int(row['Seed'])] = coins(row[metric])
        contrast = paired(left, right)
        differences = [float(item) for item in contrast['differences']]
        report.append({
            'metric': metric,
            'pairs': contrast['pairs'],
            'mean': str(contrast['mean']),
            'standardDeviation': None if contrast['standardDeviation'] is None else str(contrast['standardDeviation']),
            'effectSize': None if contrast['effectSize'] is None else str(contrast['effectSize']),
            'studentP': contrast['pValue'],
            'interval': None if contrast['confidenceInterval'] is None else [str(item) for item in contrast['confidenceInterval']],
            'signTest': sign_test(differences),
            'studentAndSignDisagreeAt005': bool(
                contrast['pValue'] is not None and ((contrast['pValue'] < 0.05) != (sign_test(differences)['pValue'] < 0.05))
            ),
        })
    return report


def sandbox_share():
    path = ROOT / 'docs/verification/i10/runs.csv'
    with path.open(encoding='utf-8-sig', newline='') as stream:
        rows = list(csv.DictReader(stream))
    result = []
    for row in rows:
        horizon = int(row['final_tick'])
        victory = row['victory_tick']
        if victory == '':
            result.append({'map': row['map'], 'difficulty': row['difficulty'], 'seed': int(row['seed']),
                           'victoryTick': None, 'sandboxTicks': 0, 'sandboxShare': 0, 'winner': row['winner'],
                           'politicalMode': row['political_mode']})
            continue
        victory_tick = int(victory)
        sandbox = horizon - victory_tick
        result.append({'map': row['map'], 'difficulty': row['difficulty'], 'seed': int(row['seed']),
                       'victoryTick': victory_tick, 'sandboxTicks': sandbox,
                       'sandboxShare': sandbox / horizon, 'winner': row['winner'],
                       'politicalMode': row['political_mode']})
    return result


def human_cash():
    path = ROOT / 'docs/verification/i10/participants.csv'
    with path.open(encoding='utf-8-sig', newline='') as stream:
        rows = list(csv.DictReader(stream))
    humans = [row for row in rows if row['actor'] == '1']
    return {
        'rows': len(humans),
        'cashMinor': sorted({int(row['cash_minor']) for row in humans}),
        'revenueMinor': sorted({int(row['revenue_minor']) for row in humans}),
        'factories': sorted({row['factories'] for row in humans}),
    }


def remainder_status(population, places):
    """Повтор целочисленного водоразбора LaborAllocation без случайного тай-брейка.

    places — пары (вместимость, вес). Возвращает назначение первого места и признак ничьей
    на границе остатка. Это проверка механизма, не прогон Core.
    """
    active = [(index, capacity, weight) for index, (capacity, weight) in enumerate(places) if capacity > 0 and weight > 0]
    remaining = min(population, sum(capacity for _, capacity, _ in active))
    assigned = [0] * len(places)
    tied = False
    while remaining > 0 and active:
        total = sum(weight for _, _, weight in active)
        saturated = [item for item in active if remaining * item[2] >= item[1] * total]
        if saturated:
            for index, capacity, _ in saturated:
                assigned[index] = capacity
                remaining -= capacity
            active = [item for item in active if item not in saturated]
            continue
        base = {index: (remaining * weight) // total for index, _, weight in active}
        extra = remaining - sum(base.values())
        remainders = sorted(((remaining * weight) % total, index) for index, _, weight in active)
        remainders.reverse()
        if extra:
            cutoff = remainders[extra - 1][0]
            chosen = [index for remainder, index in remainders if remainder > cutoff]
            boundary = [index for remainder, index in remainders if remainder == cutoff]
            if len(chosen) + len(boundary) > extra and len(boundary) > 1:
                tied = True
            else:
                for index in (chosen + boundary)[:extra]:
                    base[index] += 1
        for index, value in base.items():
            assigned[index] = value
        break
    return {'assigned': assigned, 'tie': tied}


def hiring_mechanism():
    """Сравнение двух опубликованных и пилотных клеток с целочисленным правилом."""
    cells = []
    for wage_a, exponent, population in (
        (15, 1, 7), (25, 1, 6), (25, 1, 7), (25, 2, 6), (25, 2, 7), (25, 3, 6), (25, 3, 7),
        (27, 1, 7), (23, 1, 6), (23, 1, 7),
    ):
        places = [(5, wage_a ** exponent), (5, 15 ** exponent)]
        cells.append({'wageA': wage_a, 'wageB': 15, 'exponent': exponent, 'population': population,
                      **remainder_status(population, places)})
    return cells


def load_json(path):
    return json.loads(Path(path).read_text(encoding='utf-8'))


def pilot(directory):
    folder = Path(directory)
    if not folder.is_dir():
        return None
    verify = []
    for path in sorted(folder.glob('verify-*/hiring-summary.json')):
        seed = int(path.parent.name.split('-')[1])
        proof = load_json(path)['proof']
        verify.append({'seed': seed, 'rows': [
            {'exponent': row['exponent'], 'control': row['control'], 'treatment': row['treatment']} for row in proof]})
    patterns = {}
    for item in verify:
        key = json.dumps(item['rows'], separators=(',', ':'))
        patterns.setdefault(key, []).append(item['seed'])
    discovery = []
    for path in sorted(folder.glob('discovery-*/hiring-summary.json')):
        if path.parent.name.endswith('-replay'):
            continue
        document = load_json(path)
        discovery.append({
            'seed': document['seed'],
            'decisions': document['decisions'],
            'groups': document['groups'],
            'episodes': [{
                'group': row['group'], 'actualExponent': row['actualExponent'],
                'finalHypothesis': row['finalHypothesis'], 'correct': row['correct'],
                'finalConfidence': row['finalConfidence'], 'holdoutError': row['holdoutError'],
                'experiments': row['experiments'],
            } for row in document['scores']],
        })
    change = load_json(folder / 'change-19/hiring-summary.json')
    boundaries = load_json(folder / 'boundaries-19/hiring-summary.json')
    published = load_json(ROOT / 'docs/verification/lab-economy-hiring/discovery-summary.json')
    fresh = next(item for item in discovery if item['seed'] == 17)

    def episode_key(rows):
        return [(row['group'], row['actualExponent'], row['finalHypothesis'], row['correct'], row['holdoutError'], row['experiments'])
                for row in rows]

    published_rows = [{
        'group': row['group'], 'actualExponent': row['actualExponent'], 'finalHypothesis': row['finalHypothesis'],
        'correct': row['correct'], 'holdoutError': row['holdoutError'], 'experiments': row['experiments'],
    } for row in published['scores']]
    return {
        'directory': str(folder),
        'verifySeeds': [item['seed'] for item in verify],
        'distinctVerifyPatterns': len(patterns),
        'patternSeedCounts': [len(seeds) for seeds in patterns.values()],
        'treatmentIdenticalAcrossSeeds': len({json.dumps([row['treatment'] for row in item['rows']]) for item in verify}) == 1,
        'discoveryMatchesPublishedSeed17': episode_key(fresh['episodes']) == episode_key(published_rows),
        'discovery': discovery,
        'change19': [{
            'group': row['group'], 'actualExponent': row['actualExponent'], 'diagnosis': row['diagnosis'],
            'diagnosisCorrect': row['diagnosisCorrect'], 'falseAlarm': row['falseAlarm'],
            'holdoutError': row['holdoutError'], 'recoveryTicks': row['recoveryTicks'],
        } for row in change['scores']],
        'boundaries19': boundaries['groups'],
    }


def statistics_reference():
    known = {1: 12.706204736432095, 5: 2.5705818366147395, 30: 2.042272456301237}
    return {
        'criticalAbsoluteError': {str(df): abs(student_t_critical(df) - value) for df, value in known.items()},
        'pAtStatistic1Df1': student_t_two_sided_p(1, 1),
    }


def main():
    directory = Path(sys.argv[1]) if len(sys.argv) > 1 else Path('/tmp/rea01-pilot')
    output = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).with_name('pilot_results.json')
    document = {
        'baseCommit': '92b6f6d4287190a3ee58b26d730976392f9f6509',
        'i10Paired': i10_contrasts(),
        'i10Sandbox': sandbox_share(),
        'i10Human': human_cash(),
        'hiringMechanism': hiring_mechanism(),
        'pilot': pilot(directory),
        'studentReference': statistics_reference(),
    }
    output.write_text(json.dumps(document, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(output)


if __name__ == '__main__':
    main()

#!/usr/bin/env python3
"""Run matched economy variants using Core commands and three standard NPCs."""
import argparse
import concurrent.futures
import csv
import itertools
import json
from pathlib import Path
import shutil
import subprocess

from research_lab import ROOT

MAPS = ('compact-valley', 'woodland-region')
PROFILES = ('i6c8d', 'demand', 'development', 'combined')
TARGETS = {'woodworking': 4, 'food': 4, 'materials': 4.5, 'dairy': .75}
MEASURES = ('firstRawSale', 'firstProductSale', 'productRevenueMinor', 'rawRevenueMinor',
            'inputBaseCostMinor', 'productionWagesMinor', 'productionEnergyMinor', 'productionProfitMinor',
            'paidProductUnits', 'paidProductUnitsPerActiveMinute', 'paidProductUnitsPerMinuteSinceFirstSale',
            'sputnikTick', 'expansionTick', 'expansionReadyTick')


def run(output, ticks, seeds, industry, workers, maps, strategies):
    runner = ['dotnet', str(ROOT/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll')]
    output.mkdir(parents=True, exist_ok=False)
    profiles = output/'profiles'
    subprocess.run([*runner, '--export-i6c8-profiles', 'config/vnext/economy.i4-mobile-equipment.json', profiles],
                   cwd=ROOT, check=True, timeout=60)
    shutil.copyfile(ROOT/'config/vnext/balance.b1.json', profiles/'balance.b1.json')

    def attempt(task):
        map_id, seed, profile, strategy = task
        stem = f'{map_id}-{seed}-{profile}-{strategy}'
        cmd = [*runner, '--study-lab-economy', f'scenarios/vnext/{map_id}-i6c8c.json',
               str(profiles/(profile+'.json')), industry, str(seed), strategy, str(ticks)]
        with (output/(stem+'.json')).open('wb') as stdout, (output/(stem+'.stderr')).open('wb') as stderr:
            done = subprocess.run(cmd, cwd=ROOT, stdout=stdout, stderr=stderr, timeout=900)
        if done.returncode:
            raise RuntimeError(f'{stem}: runner exit {done.returncode}')
        result = json.loads((output/(stem+'.json')).read_text(encoding='utf-8'))
        if result['tick'] != ticks or result['status'] != 'complete':
            raise RuntimeError(f'{stem}: incomplete horizon')
        print(stem, flush=True)
        return task, result

    jobs = itertools.product(maps, seeds, PROFILES, strategies)
    with concurrent.futures.ThreadPoolExecutor(max_workers=workers) as pool:
        results = dict(pool.map(attempt, jobs))
    cells = ('map', 'seed', 'profile', 'strategy')
    with (output/'runs.csv').open('w', encoding='utf-8', newline='') as stream:
        writer = csv.writer(stream, lineterminator='\n')
        writer.writerow((*cells, 'industry', 'ticks', *MEASURES, 'targetPerMinute', 'stocks', 'expansionCost', 'stateHash'))
        for key, row in results.items():
            writer.writerow((*key, industry, ticks, *(row[m] for m in MEASURES), TARGETS[industry],
                             json.dumps(row['stocks']), json.dumps(row['expansionCost']), row['stateHash']))
    with (output/'paired-differences.csv').open('w', encoding='utf-8', newline='') as stream:
        writer = csv.writer(stream, lineterminator='\n')
        writer.writerow((*cells, 'industry', *MEASURES))
        for (map_id, seed, profile, strategy), row in results.items():
            if profile == 'i6c8d':
                continue
            control = results[map_id, seed, 'i6c8d', strategy]
            writer.writerow((map_id, seed, profile, strategy, industry, *(
                row[m]-control[m] if row[m] is not None and control[m] is not None else None for m in MEASURES)))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--ticks', type=int, default=1200)
    parser.add_argument('--seeds', type=int, nargs='+', default=[17, 18])
    parser.add_argument('--industry', choices=TARGETS, default='woodworking')
    parser.add_argument('--workers', type=int, default=2)
    parser.add_argument('--maps', choices=MAPS, nargs='+', default=MAPS)
    parser.add_argument('--strategies', choices=('production', 'raw'), nargs='+', default=('production', 'raw'))
    args = parser.parse_args()
    if not 1 <= args.workers <= 8 or not 1 <= args.ticks <= 36000 or len(set(args.seeds)) != len(args.seeds):
        parser.error('Use 1..8 workers, 1..36000 ticks and distinct seeds')
    run(args.output.resolve(), args.ticks, args.seeds, args.industry, args.workers, args.maps, args.strategies)


if __name__ == '__main__':
    main()

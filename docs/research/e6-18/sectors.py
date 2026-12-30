"""E6.18.1. Выпуск, оплата и причины остановок по отраслям на одной дате."""
from argparse import ArgumentParser
from collections import Counter, defaultdict
from pathlib import Path
import csv
import json

from economics import HERE, table
from observations import read_diagnostics


def read(folder, file, world):
    with (folder / f'{file}.csv').open(encoding='utf-8-sig', newline='') as stream:
        return [r for r in csv.DictReader(stream) if r['world'] == world]


def study(path, model, data, products):
    run, world = path / 'run', path.name
    prefix, = [r for r in read(model, 'seen-prefixes', world) if r['end'] == '90000']
    all_windows = read(data, 'windows', world)
    final = max(int(r['end']) for r in all_windows)
    projects = read(model, 'seen-growth', world)
    sectors = {int(r['plant']): r['sector'] for r in projects if r['kind'] == 'BuildingConstructed'}
    grants = json.loads((run / 'development.json').read_bytes())['grants']
    diag = read_diagnostics(run, final)
    units = {u['id']: u for u in diag['units'] if u['kind'] == 'workshop'}
    for lower, upper in [(0, 90000), (80000, 90000), (0, final)]:
        by_sector, by_item = defaultdict(Counter), defaultdict(Counter)
        for p in projects:
            if lower < int(p['ready']) <= upper:
                by_sector[p['sector']][p['kind']] += 1
        # Зачёт на дату оплаты. За отдельный интервал он может превысить
        # выпуск текущих партий за счёт продаж из прежних запасов.
        for grant in grants:
            if lower < grant['tick'] <= upper and grant['source'] in ('Production', 'Paid'):
                s, item = grant['industry'], grant['itemId']
                field = 'made' if grant['source'] == 'Production' else 'credited'
                by_sector[s][field] += grant['quantity']
                by_item[s, item][field] += grant['quantity']
        for window in diag['industrial']['windows'][lower // 1000:upper // 1000]:
            for actor in window['actors'].values():
                for uid, line in actor['lines'].items():
                    unit = units[int(uid)]
                    c = by_sector[sectors[unit['enterprise']]]
                    c.update(line)
                    if int(uid) == unit['enterprise'] and window['startTick'] < unit['firstTick'] <= window['endTick']:
                        c['UserPaused'] += 1
            for plant, row in window['production'].items():
                by_sector[sectors[int(plant)]].update(row['stops'])
        total = Counter()
        for sector, c in sorted(by_sector.items()):
            total.update(c)
            if lower == 0:
                assert c['made'] >= c['credited']
            if lower == 0 and upper == final:
                r, = (r for r in read(model, 'seen-industries', world)
                      if r['by'] == 'sector' and r['group'] == sector)
                for key in ('made', 'credited'):
                    assert c[key] == int(r[key]), (world, sector, key)
                assert c['lineTicks'] == int(r['line']) and c['advancedTicks'] == int(r['work'])
            yield dict(world=world, start=lower, end=upper, sector=sector,
                       newPlants=c['BuildingConstructed'], extra=c['WorkshopOutfitCompleted'],
                       upgrades=c['BuildingUpgraded'], modern=c['WorkshopModernizationCompleted'],
                       line=c['lineTicks'], work=c['advancedTicks'], load=100*c['advancedTicks']/c['lineTicks'],
                       enabled=c['enabledTicks'], paused=c['UserPaused'], missing=c['NoInputs'], noStaff=c['NoStaff'],
                       open=c['openOrderTicks'], workOpen=c['openOrderAdvancedTicks'],
                       made=c['made'], credited=c['credited'])
        w, = (r for r in all_windows if int(r['start']) == lower and int(r['end']) == upper)
        for field, column in [('lineTicks', 'line'), ('advancedTicks', 'work'), ('made', 'output'),
                              ('UserPaused', 'paused'), ('NoInputs', 'missing')]:
            assert total[field] == int(w[column]), (world, upper, field)
        if lower == 0 and upper == 90000:
            assert total['credited'] == int(prefix['credited'])
        for (sector, item), c in sorted(by_item.items()):
            products.append(dict(world=world, start=lower, end=upper, sector=sector, item=item,
                                 made=c['made'], credited=c['credited']))


if __name__ == '__main__':
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('paths', type=Path, nargs='+')
    parser.add_argument('--model', type=Path, default=HERE / 'model')
    parser.add_argument('--data', type=Path, default=HERE / 'data')
    args = parser.parse_args()
    details = []
    records = [r for path in sorted(args.paths, key=lambda x: x.name)
               for r in study(path, args.model, args.data, details)]
    table(args.model, 'seen-sectors', records)
    table(args.model, 'seen-products', details)

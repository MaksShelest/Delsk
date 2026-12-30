"""E6.18.1. Баланс стали и муки по закрытым интервалам из событий и чеков."""
from argparse import ArgumentParser
from collections import Counter, defaultdict
from decimal import Decimal
from pathlib import Path
import csv
import json

from economics import HERE, table
from receipts import Receipts


ITEMS = ('flour', 'steel')
EVENTS = {'ProductionCompleted': 'produced', 'ProvincialSupplyDelivered': 'support',
          'ProductionBatchStarted': 'ingredient', 'MaintenanceUsed': 'service', 'DefectMaterial': 'defect',
          'ConstructionMaterialConsumed': 'construction', 'OverflowLost': 'lost'}


def intervals(path, flows):
    run = path / 'run'
    with (run / 'final-state.json').open(encoding='utf-8-sig') as source:
        state = json.load(source)
    end = state['tick']
    summary = json.loads((run / 'summary.json').read_bytes())
    assert summary['status'] == 'succeeded' and summary['tick'] == end
    final = {r['itemId']: Counter(r) for r in state['flows'] if r['itemId'] in ITEMS}
    sales = Receipts(state, json.loads((run / 'scenario.json').read_bytes()))
    del state
    counts, makers = defaultdict(Counter), defaultdict(set)
    with (run / 'events.jsonl').open('rb') as stream:
        for line in stream:
            if b'"itemId":"steel"' not in line and b'"itemId":"flour"' not in line:
                continue
            e = json.loads(line)
            start = max(0, e['tick'] - 1) // 10000 * 10000
            item, kind = e['itemId'], e['type']
            c = counts[start, item]
            if kind in EVENTS:
                c[EVENTS[kind]] += e['quantity']
                if kind == 'ProductionCompleted':
                    makers[start, item].add(e['actorId']['value'])
            channel = sales.event(e)
            if channel:
                c[channel] += e['quantity']
                c[channel + 'Minor'] += e['amountMinor']
    for item in ITEMS:
        f = final[item]
        assert f['constructionRecovered'] == f['harvested'] == 0
        total = Counter()
        stock = f['initial']
        for start in range(0, end, 10000):
            finish = min(end, start + 10000)
            key = path.name, str(start), str(finish), item
            c = counts[start, item]
            row = flows[key]
            assert c['produced'] == int(row['produced']), key
            assert c['ownerImports'] == int(row['imported']) and c['b2b'] == int(row['localB2B']), key
            assert c['ownerImportsMinor'] == Decimal(row['cost']) * 100 and c['b2bMinor'] == Decimal(row['b2b']) * 100, key
            c['exported'] = c['ordinary'] + c['technology']
            c['public'] = c['municipality'] + c['municipalImports']
            c['household'] = c['residents'] + c['residentImports']
            c['otherImports'] = c['municipalImports'] + c['residentImports']
            c['inflow'] = c['produced'] + c['support'] + c['ownerImports'] + c['otherImports']
            c['used'] = c['ingredient'] + c['defect'] + c['service'] + c['construction'] + c['public'] + c['household']
            initial = stock
            stock += c['inflow'] - c['used'] - c['exported'] - c['lost']
            assert stock >= 0, (key, stock)
            total.update(c)
            yield dict(world=path.name, start=start, end=finish, item=item, initial=initial,
                       makers=len(makers[start, item]),
                       **{k: c[k] for k in ('produced', 'support', 'ownerImports', 'otherImports', 'ingredient', 'defect',
                                            'service', 'construction', 'public', 'household', 'exported', 'lost')},
                       closing=stock, localBought=c['b2b'],
                       localMean=c['b2bMinor']/100/c['b2b'] if c['b2b'] else None,
                       importMean=c['ownerImportsMinor']/100/c['ownerImports'] if c['ownerImports'] else None)
        assert f['produced'] == total['produced'] and f['provincialSupplied'] == total['support'], key
        assert f['imported'] == total['ownerImports'] + total['otherImports'], key
        assert f['recipeInput'] == total['ingredient'] + total['defect'] + total['service'], key
        assert f['constructionInput'] == total['construction'], key
        assert f['exported'] == total['exported'] and f['lost'] == total['lost'], key
        assert f['finalUse'] == total['public'] + total['household'], key


def save(paths, data, folder, append):
    folder.mkdir(exist_ok=True, parents=True)
    with (data / 'flows.csv').open(encoding='utf-8-sig', newline='') as feed:
        flows = {(r['world'], r['start'], r['end'], r['item']): r for r in csv.DictReader(feed)}
    records = []
    for path in paths:
        print(path.name, flush=True)
        records.extend(intervals(path, flows))
    output = folder / 'seen-materials.csv'
    if append and output.exists():
        names = {p.name for p in paths}
        with output.open(encoding='utf-8-sig', newline='') as feed:
            records.extend(r for r in csv.DictReader(feed) if r['world'] not in names)
    table(folder, 'seen-materials', sorted(records, key=lambda x: (x['world'], int(x['start']), x['item'])))


if __name__ == '__main__':
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('paths', nargs='+', type=Path)
    parser.add_argument('--data', type=Path, default=HERE / 'data')
    parser.add_argument('--out', type=Path, default=HERE / 'model')
    parser.add_argument('--append', action='store_true')
    args = parser.parse_args()
    save(args.paths, args.data, args.out, args.append)

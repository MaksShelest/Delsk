"""E6.18.1. Денежные результаты каждого владельца на общей границе 90 тысяч."""
from argparse import ArgumentParser
from collections import Counter
from decimal import Decimal
from pathlib import Path
from statistics import median
import csv
import json
import sys

from economics import HERE, table

sys.path.insert(0, str(HERE.parent / 'e6-10'))
from study import CAPEX, GRANTS, SALES, rows

LIMIT = 90000
FREIGHT = {'LogisticsWages', 'HandlingService', 'HandlingWages', 'ServiceDriverWages',
           'RoadPrincipal', 'RoadPenalty'}


def study(path, model, data):
    run = path / 'run'
    state = json.loads((run / 'final-state.json').read_bytes())
    assert state['tick'] >= LIMIT
    owners = {p['accountId']['value']: p['id']['value'] for p in state['participants']}
    del state
    business = {a: Counter() for a in owners.values()}
    for row in rows(run / 'ledger.jsonl'):
        amount = row['amountMinor']
        if not amount or row['tick'] > LIMIT:
            continue
        reason = row['reason'].split(':')[0]
        if reason in GRANTS:
            continue
        seller = owners.get(row['creditAccount']['value'])
        buyer = owners.get(row['debitAccount']['value'])
        if seller:
            account = business[seller]
            account['op'] += amount
            account[SALES.get(reason, 'otherIn')] += amount
            if reason in SALES:
                account['paid'] += amount
        if buyer:
            account = business[buyer]
            if reason in CAPEX:
                account['capex'] += amount
                continue
            account['op'] -= amount
            if reason in FREIGHT:
                key = 'freight'
            elif SALES.get(reason) == 'b2b':
                key = 'localInput'
            else:
                key = {'Wages': 'wages', 'ImportPurchase': 'business', 'Energy': 'energy'}.get(reason, 'otherOut')
            account[key] += amount
    receipts = ['resident', 'municipal', 'b2b', 'export', 'tech']
    costs = ['localInput', 'business', 'wages', 'energy', 'freight', 'otherOut']
    fields = ['paid', *receipts, 'otherIn', *costs, 'op', 'capex', 'net']
    total = Counter()
    for actor, account in sorted(business.items()):
        assert account['paid'] == sum(account[k] for k in receipts)
        assert account['op'] == account['paid'] + account['otherIn'] - sum(account[k] for k in costs)
        account['net'] = account['op'] - account['capex']
        total.update(account)
        yield dict(world=path.name, end=LIMIT, actor=actor, **{k: account[k] / 100 for k in fields})
    assert total['b2b'] == total['localInput']
    with (data / 'windows.csv').open(encoding='utf-8-sig', newline='') as stream:
        window, = (r for r in csv.DictReader(stream)
                   if r['world'] == path.name and r['start'] == '0' and int(r['end']) == LIMIT)
        for field in ('paid', *receipts, 'business', 'freight', 'op', 'capex', 'net'):
            assert total[field] == Decimal(window[field]) * 100, field
        assert median(a['op'] for a in business.values()) == Decimal(window['median']) * 100
    with (model / 'seen-prefixes.csv').open(encoding='utf-8-sig', newline='') as stream:
        prefix, = (r for r in csv.DictReader(stream) if r['world'] == path.name and int(r['end']) == LIMIT)
        for k in ('energy', 'op', 'capex'):
            assert total[k] == Decimal(prefix[k]) * 100


if __name__ == '__main__':
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('paths', type=Path, nargs='+')
    parser.add_argument('--model', type=Path, default=HERE / 'model')
    parser.add_argument('--data', type=Path, default=HERE / 'data')
    parser.add_argument('--append', action='store_true')
    args = parser.parse_args()
    records = [r for path in args.paths for r in study(path, args.model, args.data)]
    output = args.model / 'seen-owners90.csv'
    if args.append and output.exists():
        names = {path.name for path in args.paths}
        with output.open(encoding='utf-8-sig', newline='') as stream:
            records.extend(row for row in csv.DictReader(stream) if row['world'] not in names)
    table(args.model, 'seen-owners90', sorted(records, key=lambda x: (x['world'], int(x['actor']))))

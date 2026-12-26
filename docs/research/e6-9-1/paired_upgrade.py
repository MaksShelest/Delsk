"""Сравнение двух автономных продолжений из одной точки. Отдельно от средних по городам."""
from collections import Counter, defaultdict
from itertools import zip_longest
import json
from pathlib import Path
import sys

from measure import GRANTS, CAPEX, SALE, read, records, sha, write
from industrial_recovery import DATA, LONG

LOGS = ('commands', 'events', 'ledger')


def first_difference(left, right, name):
    key = 'submittedAtTick' if name == 'commands' else 'tick'

    def describe(line):
        if line is None:
            return None
        row = json.loads(line)
        if name == 'commands':
            return dict(tick=row[key], actor=row['authenticatedActor']['value'],
                        action=row['command']['action']['kind'])
        if name == 'events':
            return dict(tick=row[key], event=row['type'], actor=(row.get('actorId') or {}).get('value'))
        return dict(tick=row[key], reason=row['reason'], minor=row['amountMinor'])

    with (left / (name + '.jsonl')).open('rb') as a, (right / (name + '.jsonl')).open('rb') as b:
        for i, (x, y) in enumerate(zip_longest(a, b)):
            if x != y:
                return dict(commonLines=i, normal=describe(x), diagnostic=describe(y))
    return None


def audit(run, branch, start, plant):
    summary = read(run / 'summary.json')
    diag = read(run / 'economy-diagnostics.json')
    assert summary['status'] == 'succeeded' and summary['tick'] == diag['observedTicks'] == 50000
    assert summary['stateHash'] == diag['stateHash']
    assert all(not d['city']['error'] and d['city']['available'] >= 0 for d in diag['community'])
    end = read(run / 'final-state.json')
    assert all(min(a['availableMinor'], a['reservedMinor']) >= 0 for a in end['accounts'])
    assert all(0 <= s['reserved'] <= s['quantity'] for i in end['inventories'] for s in i['stock'])
    assert all(i['occupiedVolume'] + i['reservedCapacity'] <= i['capacity'] for i in end['inventories'])
    actors = {p['accountId']['value']: p['id']['value'] for p in end['participants']}
    shops = {w['id']: p['id']['value'] for p in end['enterprises'] for w in p['workshops']}
    plant_level = next(p['level'] for p in end['enterprises'] if p['id']['value'] == plant)
    experiment = diag['experiment']
    assert all(not item['error'] for item in experiment['goods'])
    total = Counter()
    cash = defaultdict(Counter)
    owner_flow = Counter()
    goods = defaultdict(Counter)
    for event in records(run / 'ledger.jsonl'):
        if event['reason'] in GRANTS:
            continue
        for sign, k in [(-1, 'debitAccount'), (1, 'creditAccount')]:
            actor = actors.get(event[k]['value'])
            if actor is None:
                continue
            n = event['amountMinor']
            cash[actor]['all'] += sign*n
            if actor == 7 and event['tick'] > 36000:
                owner_flow[event['tick']] += sign*n
            if event['tick'] >= start:
                if sign < 0 and event['reason'] in CAPEX:
                    cash[actor]['investment'] += n
                else:
                    cash[actor]['operating'] += sign*n

    batches = {}
    upgrades = []
    for event in records(run / 'events.jsonl'):
        actor = (event.get('actorId') or {}).get('value')
        t, kind, i = event['tick'], event['type'], event['entityId']
        if kind == 'WorkshopBatchStarted':
            shop = int(event['reasonCode'])
            batches[i] = shops.get(shop, shop)
        elif kind == 'BuildingUpgraded' and event['reasonCode'] == '5':
            upgrades.append([t, actor, i])
        elif kind == 'ProductionCompleted':
            source = batches.pop(i)
            total['made'] += event['quantity']
            if t >= start:
                output = goods[actor, event['itemId']]
                output['made'] += event['quantity']
                if plant == source:
                    output['atPlant'] += event['quantity']
        elif kind in SALE:
            total['sales'] += event['amountMinor']
            if t >= start:
                sales = goods[actor, event['itemId']]
                sales['units'] += event['quantity']
                sales['revenue'] += event['amountMinor']
    turnover = experiment['commerce']['turnover']['npc']
    assert total['made'] == sum(row['produced'] for row in experiment['goods'])
    assert total['sales'] == turnover['minor']
    owners = []
    for row in experiment['owners']:
        actor = row['actor']
        funds = cash[actor]
        assert funds['all'] == row['afterInvestment'] == row['cash']-row['initialCash']-row['cashGrants']
        portfolio = sum((v for (a, _), v in goods.items() if a == actor), Counter())
        owners.append(dict(branch=branch, start=start, end=summary['tick'], actor=actor,
                           output=portfolio['made'], atPlant=portfolio['atPlant'], sold=portfolio['units'],
                           sales=portfolio['revenue']/100, operating=funds['operating']/100,
                           investment=funds['investment']/100, net=(funds['operating']-funds['investment'])/100,
                           totalNet=funds['all']/100, cash=row['cash']/100,
                           comparableCapital=row['comparableCapital']/100, personalTicks=row['personalTicks']))
    items = [dict(branch=branch, start=start, actor=a, item=x, output=v['made'], atPlant=v['atPlant'],
                  sold=v['units'], sales=v['revenue']/100) for (a, x), v in sorted(goods.items())]
    facts = dict(state=summary['stateHash'], controllers=summary['controllerStateHash'],
                 level=plant_level, upgrades=upgrades, output=total['made'], npc=total['sales']/100,
                 hashes={name: sha(run / (name + '.jsonl')) for name in LOGS})
    return facts, owners, items, owner_flow


def assemblies(original, changed):
    def hashes(path):
        return {p.name: sha(p) for p in sorted(path.glob('*.dll'))}
    baseline, diagnostic = hashes(original), hashes(changed)
    assert baseline.keys() == diagnostic.keys()
    assert [k for k, v in baseline.items() if diagnostic[k] != v] == ['Agents.Algorithmic.dll']
    return dict(baseline=baseline, replacement=diagnostic['Agents.Algorithmic.dll'])


def compare(origin, normal, diagnostic, output, dlls):
    initial = read(origin / 'summary.json')
    repeat = read(normal / 'summary.json')
    config = read(origin / 'manifest.json')['configHash']
    for path in [normal, diagnostic]:
        progress = read(path / 'run-progress.json')
        assert progress['configHash'] == config and progress['startTick'] == 36000
        assert progress['tick'] == 50000 and progress['status'] == 'completed'
    for k in ('tick', 'stateHash', 'controllerStateHash', 'flows', 'accounts'):
        assert initial[k] == repeat[k], k
    for name in LOGS:
        assert sha(origin / (name + '.jsonl')) == sha(normal / (name + '.jsonl')), name

    initial_diagnostics = read(origin / 'economy-diagnostics.json')
    restored_diagnostics = read(normal / 'economy-diagnostics.json')
    market_start = [d.pop('market')['fromExclusive'] for d in (initial_diagnostics, restored_diagnostics)]
    assert initial_diagnostics == restored_diagnostics
    del initial_diagnostics, restored_diagnostics
    assert sha(origin / 'final-state.json') == sha(normal / 'final-state.json')
    differences = {name: first_difference(normal, diagnostic, name) for name in LOGS}
    start = min(row['tick'] for diff in differences.values() if diff
                for row in (diff['normal'], diff['diagnostic']) if row)
    assert 36000 <= start <= 50000
    details = dict(config=config, source=read(origin / 'run-progress.json')['recoveryFile'],
                   repeatMatches=True, marketFromExclusive=market_start,
                   firstDifference=differences, plant=1499, dlls=dlls)
    owners, goods, flows = [], [], {}
    for label, run in [('I', normal), ('IV', diagnostic)]:
        facts, people, items, flows[label] = audit(run, label, start, details['plant'])
        details[label] = facts
        owners.extend(people)
        goods.extend(items)
    assert details['I']['upgrades'] == [[42963, 7, details['plant']]] and not details['IV']['upgrades']
    output.mkdir(parents=True, exist_ok=True)
    series = []
    actual = control = 0
    for t in range(36001, 50001):
        actual += flows['I'][t]
        control += flows['IV'][t]
        if t < start:
            assert actual == control
        if t % 100 == 0 or t in (start, 38706, 39822, 40737, 41759, 42483, 42963):
            series.append(dict(tick=t, normal=actual/100, diagnostic=control/100,
                               difference=(actual-control)/100))
    assert actual-control == sum(round(row['net']*100)*(1 if row['branch']=='I' else -1)
                                 for row in owners if row['actor']==7)
    write(output / 'paired_cash.csv', series)
    write(output / 'paired_owners.csv', owners)
    write(output / 'paired_items.csv', goods)
    (output / 'paired_upgrade.json').write_text(json.dumps(details, indent=2) + '\n')
    print(details)
    for row in owners:
        if row['actor'] == 7:
            print(row)


if __name__ == '__main__':
    root, runs, app, control = map(Path, sys.argv[1:])
    compare(root / LONG / 'run', runs / 'restore50/run', runs / 'cap50/run', DATA,
            assemblies(app, control))

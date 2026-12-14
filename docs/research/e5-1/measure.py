"""Сводка E5.1 из первичных экспортов Research.Lab. Денежные поля в сотых монеты."""
from collections import Counter
import csv
import hashlib
import json
from pathlib import Path
import statistics
import sys


def rows(path):
    with path.open(encoding='utf-8') as file:
        for line in file:
            yield json.loads(line)


def performance(path):
    series = list(rows(path / 'performance.jsonl'))
    end = series[-1]
    result = dict(seconds=round(end['activeSeconds'], 2), cpu=round(end['cpuSeconds'], 2),
                  peakMiB=round(end['peakWorkingSetBytes'] / 2**20), ticksPerSecond=round(end['ticksPerSecond'], 2))

    def window(a, b):
        first, last = (min(series, key=lambda x: abs(x['tick']-t)) for t in (a, b))
        n = last['tick']-first['tick']
        ms = {k: round((v['milliseconds']-first['phases'].get(k, {}).get('milliseconds', 0))/n, 3)
              for k, v in last['phases'].items() if k in ('observations', 'policy-and-feedback', 'core-step', 'travel-quantum')}
        return dict(start=first['tick'], end=last['tick'], tps=round(n/(last['activeSeconds']-first['activeSeconds']), 2),
                    millisecondsPerTick=ms)

    if end['tick'] >= 10000:
        result.update(first=window(0, 1000), last=window(end['tick']-1000, end['tick']))
    return result


def measure(path):
    def get(name):
        return json.loads((path / (name+'.json')).read_text(encoding='utf-8'))

    scenario, state, summary = get('scenario'), get('final-state'), get('summary')
    plan = get('../../../plan')
    assert summary['status'] == 'succeeded' and summary['tick'] == plan['ticks']
    diag = get('economy-diagnostics')
    assert diag['observedTicks'] == summary['tick'] and diag['stateHash'] == summary['stateHash']
    snapshots = list(rows(path / 'economy-samples.jsonl'))
    sample = snapshots[-1]
    assert sample['tick'] == summary['tick']
    reasons = Counter()
    for phase in diag['phases'].values():
        reasons.update(phase['ticksByReason'])
    time = sum(reasons.values())
    actors = {a['actorId'] for a in plan['design']['actors']}
    assert actors == {2, 3, 4}
    prices = {i['id']: i['basePriceMinor'] for i in scenario['items']}
    products = {r['outputItem'] for r in scenario['recipes']}
    workshops = {u['id'] for u in diag['units'] if u['kind'] == 'workshop'}
    accounts = {a['id']['value']: a for a in state['accounts']}
    people = {a['id']['value']: a for a in state['participants']}
    positions = {a['id']: a['position'] for a in scenario['participants']}
    commands = {v['command']['commandId']: v['command']['action'] for v in rows(path / 'commands.jsonl')}
    paid, units, first, expenses, equipment = Counter(), Counter(), {}, Counter(), Counter()
    hiring = Counter()
    loaded, trips = set(), []
    extracted, local = Counter(), Counter()
    for e in rows(path / 'events.jsonl'):
        actor = (e['actorId'] or {}).get('value')
        kind, item, qty, money = e['type'], e['itemId'], e['quantity'], e['amountMinor']
        if kind == 'ResourceConsumed':
            extracted[item] += qty
            if scenario['mapWidth'] == 120 and int(e['reasonCode'].split(',')[0]) >= 80:
                local[item] += qty
        if actor not in actors:
            continue
        action = commands.get(e['commandId'], {})
        if kind == 'MovementArrived':
            dest = action['target']
            if actor in loaded:
                trips.append(sum(abs(positions[actor][k]-dest[k]) for k in ('x', 'z')))
                loaded.remove(actor)
            positions[actor] = dest
        if kind == 'HarvestCompleted' or (kind == 'TransferCompleted' and
                                          action['destination'] == people[actor]['inventoryId']):
            loaded.add(actor)
        if kind == 'TransferCompleted' and action['source'] == people[actor]['inventoryId']:
            loaded.discard(actor)
        if kind in ('CapitalSaleSettled', 'ProvincialOutputPurchased', 'DeliveryReceived') and money:
            channel = {'CapitalSaleSettled': 'capital', 'ProvincialOutputPurchased': 'province',
                       'DeliveryReceived': 'delivery'}[kind]
            group = 'product' if item in products else 'raw'
            for key in (channel, group, item):
                paid[key] += money
                units[key] += qty
                first.setdefault(key, e['tick'])
            loaded.discard(actor)
        if kind == 'EmploymentAssessed' and e['entityId'] in workshops:
            hiring[e['reasonCode']] += 1
        if kind == 'ProductionBatchStarted':
            expenses['ingredients'] += prices[item]*qty
        if kind in ('WagesPaid', 'EnergyPaid') and e['entityId'] in workshops:
            expenses[kind] += money
        if kind in ('VehiclePurchased', 'EquipmentPurchased', 'EquipmentCycleCompleted', 'BillingDistance', 'BillingInvoicePaid'):
            equipment[kind] += 1
            equipment['cost'] += money
            if kind == 'BillingDistance':
                equipment['roadDistance800'] += qty
    nearby = [r for r in get('physical-state')['resources'] if r['position']['x'] >= 80]
    npc = [dict(id=a['actor'], available=accounts[people[a['actor']]['accountId']['value']]['availableMinor'],
                cash=a['cashMinor'], capital=a['capitalMinor'], xp=a['industrialXp'],
                level=a['maximumProductionLevel'], plants=a['productionBuildings'])
           for a in sample['participants'] if a['actor'] in actors]
    peaks = Counter()
    goals = Counter()
    busy = 0
    with (path / 'agents.csv').open(encoding='utf-8') as file:
        for record in csv.DictReader(file):
            actor = int(record['actor_id'])
            if actor in actors:
                peaks[actor] = max(peaks[actor], int(record['cash_minor']))
                goals[record['goal']] += 1
                busy += record['busy'] == 'True'
    for a in npc:
        a['peakCash'] = peaks[a['id']]
    progress = {s['tick']: max(p['industrialXp'] for p in s['participants'] if p['actor'] in actors)
                for s in snapshots if s['tick'] in (990, 3000, 6000, sample['tick'])}
    assert sum(goals.values()) == summary['tick']*len(actors)
    assert sum(extracted.values()) == sample['harvested']
    assert time == sum(p['workshopTicks'] for p in diag['phases'].values())
    assert expenses['ingredients'] == sum(f['recipeInput']*prices[f['itemId']] for f in state['flows'])
    return dict(arm=plan['title'][0], seed=scenario['seed'], ticks=summary['tick'],
                scenario=scenario['id'], profile=scenario['economyProfileId'],
                profileHash=hashlib.sha256((path / 'economy-profile.json').read_bytes()).hexdigest(),
                stateHash=summary['stateHash'], controllerHash=summary['controllerStateHash'],
                runner=get('resources')['binaries']['Research.Runner.dll'], npc=npc,
                peakXpAtTick=progress, hiring=hiring, blockers={e['actor']: e['quote']['blockers'] for e in diag['expansionQuotes']},
                batches=sum(e['completedBatches'] for e in state['enterprises']),
                workshops=time, reasons=dict(reasons), activePercent=round(100*reasons['Working']/time, 2) if time else None,
                workerTicks=sum(p['employedTicks'] for p in diag['phases'].values()), employedEnd=sample['employed'],
                populationEnd=sample['population'], produced=sample['produced'], harvested=extracted,
                nearHarvest=local, nearCapacity=sum(r['capacity'] for r in nearby),
                nearStock=sum(r['stock'] for r in nearby),
                nearDeficit={k: sum(r['capacity']-r['stock'] for r in nearby if r['itemId'] == k)
                             for k in sorted(local)}, goals=dict(goals.most_common(5)), busy=busy, revenue=paid, sold=units, first=first,
                costs=expenses, operating=paid['product']-sum(expenses.values()), equipment=equipment,
                trips=len(trips), medianCells=statistics.median(trips) if trips else None,
                maximumCells=max(trips, default=None), performance=performance(path))


if __name__ == '__main__':
    runs = [measure(path.parent) for root in sys.argv[1:]
            for path in Path(root).glob('*/runs/*/*/export-complete.json')]
    assert runs and len({(r['arm'], r['seed']) for r in runs}) == len(runs)
    print(json.dumps(sorted(runs, key=lambda r: (r['seed'], r['arm'])), indent=2, ensure_ascii=False))

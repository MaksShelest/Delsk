"""E6.A • сверка старой таблицы и завершённых M-миров, без вызова Step или изменения экспорта."""
import argparse
from collections import Counter
import csv
import io
import json
from pathlib import Path
import shutil
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'scripts'))
from research_analysis import Snapshot, economic_package
from research_city_report import ident, report
from research_health import matching_diagnostics
from research_industry import industry


def load(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def total(rows, key):
    return sum(int(row[key]) for row in rows)


def operating(rows):
    for row in rows:
        base = int(row['productionBase']) - int(row['soldBase'])
        assert base == int(row['outputLessSoldBase'])
        if row['processingEstimate']:
            costs = sum(int(row[k]) for k in ('inputsBase', 'suppliesBase', 'payroll', 'energy', 'freightExWages', 'tax'))
            assert int(row['processingEstimate']) == int(row['sales']) + base - costs
    return total(rows, 'processingEstimate') if all(r['processingEstimate'] for r in rows) else None


def historical():
    path = ROOT / 'docs/research/e6-0'
    with (path / 'operating.csv').open(encoding='utf-8-sig') as file:
        data = list(csv.DictReader(file))
    for study in load(path / 'measurements.json'):
        profile, area = study['economyProfileId'], study['mapId']
        rows = [r for r in data if (r['profile'], r['map']) == (profile, area)]
        actors, trucks = (study['automation'][k] for k in ('actors', 'trucks'))
        assert len(rows) == len(actors) * (study['tick'] // 1000)
        assert operating(rows) == study['processingEstimateMinor']
        assert total(rows, 'sales') == study['productSalesMinor']
        for k in ('lineTicks', 'advancedTicks', 'starvedTicks', 'outputUnits', 'productSalesMinor',
                  'ownerHarvestTicks', 'ownerLoadedTicks', 'ownerDrivingTicks'):
            assert total(actors, k) == study[k]
        for a in actors:
            assert a['outputUnits'] == a.get('beforeOutput', 0) + a.get('afterOutput', 0)
        for k, num, den in [('activePercent', study['advancedTicks'], study['lineTicks']),
                            ('starvedPercent', study['starvedTicks'], study['lineTicks']),
                            ('b2bPercent', study['local']['minor'], study['productSalesMinor'])]:
            assert round(100 * num / den, 2) == study[k]
        assert total(trucks, 'cycles') == study['events']['RouteCompleted']
        auto = sum(a.get('autoSupply', 0) for a in actors)
        yield dict(map=area, profile=profile, operatingRows=len(rows), processingMinor=operating(rows),
                   harvested=study['manualUnits']+study['machineUnits'], output=study['outputUnits'],
                   **{f"actor{a['actor']}": a['outputUnits'] for a in actors}, trucks=len(trucks),
                   planChanges=study['events']['RouteConfigured'], cycles=total(trucks, 'cycles'),
                   noDriver=total(trucks, 'driverShortage'),
                   emptyPct=round(100*total(trucks, 'empty')/total(trucks, 'distance'), 2),
                   autoSupplyPct=round(100*auto/(auto+total(actors, 'manualSupply')), 2),
                   **{k: study[k] for k in ('activePercent','starvedPercent','b2bPercent','ownerHarvestTicks',
                                              'ownerLoadedTicks','ownerDrivingTicks','logisticsMinor')})


def packaged(run, world, seed, tick):
    # Snapshot проверяет дерево отдельной попытки. Временный каталог с теми же файлами.
    with tempfile.TemporaryDirectory(dir=run.parent) as temp:
        dest = Path(temp) / 'runs' / world / '1'
        dest.mkdir(parents=True)
        for path in run.iterdir():
            if path.is_file() and not path.is_symlink() and path.suffix in ('.json', '.jsonl', '.csv', '.gz'):
                try:
                    (dest/path.name).hardlink_to(path)
                except OSError:
                    shutil.copyfile(path, dest/path.name)
        job = dict(id=world, attempt=1, status='succeeded', arm='arm-0', ticks=tick,
                   seed=seed, mode='algorithmic', recording='normal')
        snap = Snapshot(Path(temp), dict(id='E6A', job=job, plan=dict(electionPolicy=dict(human='algorithmic'))), 1)
        stream = io.BytesIO()
        economic_package(snap, stream)
        with zipfile.ZipFile(stream) as z:
            assert z.testzip() is None
            manifest = json.loads(z.read('manifest.json'))
            assert manifest['tick'] == tick and manifest['reportState'] == 'ready', snap.issues

            def read(name):
                return list(csv.DictReader(io.StringIO(z.read(name+'.csv').decode('utf-8-sig'))))

            return json.loads(z.read('analysis.json')), read('production'), read('operating'), read('supply')


def current(run, world):
    summary, state, scenario, diag = (load(run/(key+'.json')) for key in
                                      ('summary', 'final-state', 'scenario', 'economy-diagnostics'))
    assert summary['status'] == 'succeeded' and matching_diagnostics(summary, diag)
    assert diag['startingTick'] == 0 and state['tick'] == summary['tick'] == diag['observedTicks']
    city = report(run)
    study, prod, costs, supply = packaged(run, world, scenario['seed'], diag['tick'])
    windows = diag['industrial']['windows']
    assert bool(industry(diag, load(run/'services.json'))) == bool(city['industrial']) == bool(study['industrial'])
    rows = [a for w in windows for a in w['actors'].values()]
    plants = [p for w in windows for p in w['production'].values()]
    lines = [l for a in rows for l in a['lines'].values()]
    parts = [i for p in plants for i in p['inputs'].values()]
    for k in ('outputUnits', 'advancedTicks', 'lineTicks', 'workPoints', 'starvedTicks', 'productSalesMinor'):
        assert total(rows,k) == total(prod,k)
    for k in ('advancedTicks', 'lineTicks', 'workPoints'):
        assert total(rows,k) == total(lines,k)
    for row in rows:
        for reason in ('idleReasons', 'idleCauses'):
            assert row['lineTicks'] == row['advancedTicks'] + sum(row[reason].values())
    assert total(rows, 'outputUnits') == total(state['flows'], 'produced')
    assert total(rows, 'machineUnits') + total(rows, 'manualUnits') == total(state['flows'], 'harvested')
    assert total(rows, 'productSalesMinor') == total(costs, 'sales')
    assert total(rows, 'lineTicks') == sum(sum(u['ticksByReason'].values()) for u in diag['units'] if u['kind']=='workshop')
    assert total(rows, 'advancedTicks') == total(diag['phases'].values(), 'advancedWorkshopTicks')
    gap = [w['populationTicks'] - w['unemployedTicks'] - w['netRecruitment']
           - total(w['actors'].values(), 'staffTicks') for w in windows]
    # Независимый расчёт по двум обычным CSV после найма и общественной занятости.
    staff = Counter()
    with (run/'labor.csv').open(encoding='utf-8-sig') as file:
        for record in csv.DictReader(file):
            staff[int(record['tick'])] += int(record['headcount'])
    inferred_jobs = Counter()
    election_labor = {e['votingTick']: e['unemployed'] for e in state['elections']['results']}
    electoral_gaps = []
    samples = {s['tick']: s['city']['data']['jobs'] for s in diag['community']}
    with (run/'metrics.csv').open(encoding='utf-8-sig') as file:
        for record in csv.DictReader(file):
            tick = int(record['tick'])
            jobs = int(record['population']) - int(record['unemployed']) - staff[tick]
            if tick in samples:
                assert sum(samples[tick]) == jobs
            inferred_jobs[(tick-1)//1000] += jobs
            if tick in election_labor:
                difference = election_labor[tick] - int(record['unemployed'])
                assert difference == jobs
                electoral_gaps.append(difference)
    assert gap == [inferred_jobs[i] for i in range(len(windows))]
    final = windows[-1]['living']
    community = diag['community'][-1]['city']['data']
    assert final['earnedMinor'] - total(rows,'payrollMinor') == sum(community['salary'])
    assert final['fundedMinor'] - final['residentPaidMinor'] - final['budgetMinor'] == community['expired']
    # Независимая сверка остатка. Резерв входит в запас, FinalUse уходит из оборота.
    physical = Counter()
    for inv in state['inventories']:
        for lot in inv['stock'] + (inv.get('overflow') or []):
            physical[lot['itemId']] += lot['quantity']
    final_use = Counter()
    for flow in summary['flows']:
        item = flow['itemId']
        sources = sum(flow.get(k, 0) for k in ('initial', 'harvested', 'produced', 'imported',
                                               'constructionRecovered', 'provincialSupplied'))
        sinks = sum(flow.get(k, 0) for k in ('recipeInput', 'constructionInput', 'lost', 'exported'))
        assert sources - sinks - physical[item] == flow.get('finalUse', 0)
        if flow.get('finalUse'):
            final_use[item] = flow['finalUse']
    inputs = {ident(e['inputId']) for e in state['enterprises']}
    volumes = {i['id']: i['unitVolume'] for i in scenario['items']}
    events, prior, paid, completed = Counter(), {}, Counter(), []
    handled = set()
    with (run/'events.jsonl').open(encoding='utf-8-sig') as f:
        for line in f:
            if not any(k in line for k in ('Route', 'ProductionCompleted', 'StockTransferred', 'UrgentDispatch')):
                continue
            e = json.loads(line)
            t, kind, key = e['tick'], e['type'], e['entityId']
            events[kind] += 1
            if kind == 'ProductionCompleted':
                events['output'] += e['quantity']
            if kind in ('RouteUnloaded', 'RouteLoaded'):
                handled.add((key, t))
            if kind in ('RouteUnloaded','StockTransferred'):
                dest = int(e['reasonCode']) if kind=='RouteUnloaded' else key
                if dest in inputs:
                    events[kind+'Units'] += e['quantity']
                    events[kind+'Volume'] += e['quantity'] * volumes[e['itemId']]
            if kind == 'RouteConfigured':
                prior[key] = t - 1
            if kind == 'RouteWages':
                paid[key,t] += e['amountMinor']
            if kind == 'RouteCompleted':
                completed.append((key, t, e['amountMinor'], prior[key]))
                prior[key] = t
    # NextOperation может завершить цикл до события оплаты того же тика.
    assert events['output'] == total(rows,'outputUnits')
    assert events['RouteCompleted'] == total(diag['transport'],'cycles')
    with (run/'ledger.jsonl').open(encoding='utf-8-sig') as file:
        wage = Counter()
        for row in map(json.loads, file):
            if row['reason'] == 'LogisticsWages':
                wage[row['tick']] += row['amountMinor']
    paid_by_tick = Counter()
    for (route, t), amount in paid.items():
        paid_by_tick[t] += amount
    assert wage == paid_by_tick
    assert sum(paid.values()) == total(diag['transport'],'payroll')
    assert sum(a.get('autoSupply',0) for a in study['automation']['actors']) == events['RouteUnloadedVolume']
    assert sum(a.get('manualSupply',0) for a in study['automation']['actors']) == events['StockTransferredVolume']
    assert events['RouteCompleted'] == sum(int(r['events']) for r in supply if r['type']=='RouteCompleted')
    differences = []
    for key, t, money, previous in completed:
        amount = sum(paid[key,tick] for tick in range(previous + 1, t + 1))
        if money != amount:
            differences.append((key, t, money, amount))
    return dict(world=world, hash=diag['stateHash'], windows=len(windows), privateStaffGapWindows=sum(d!=0 for d in gap),
                electionGaps=sum(d != 0 for d in electoral_gaps),
                consumed=json.dumps(final_use,sort_keys=True), missingPersonTicks=sum(gap), publicIncomeMinor=sum(community['salary']), expiredMinor=community['expired'],
                zipIndustry=bool(study['industrial']), uiSections=len(city['industrial']), uiPerformance=len(city['performance']),
                zipRows=len(prod), zipProcessingMinor=operating(costs),
                lineTicks=total(rows,'lineTicks'), flowLineTicks=total(plants,'lineTicks'),
                enabled=total(lines,'enabledTicks'), advanced=total(rows,'advancedTicks'),
                workPoints=total(rows,'workPoints'), starved=total(rows,'starvedTicks'),
                prodPaidTicks=total(rows, 'productionWorkingTicks'), prodStaffTicks=total(rows, 'productionStaffTicks'),
                noInputs=sum(a['idleReasons'].get('NoInputs',0) for a in rows),
                noStaff=sum(a['idleReasons'].get('NoStaff',0) for a in rows),
                noRoom=sum(a['idleReasons'].get('NoOutputSpace',0) for a in rows),
                paused=sum(a['idleReasons'].get('UserPaused',0) for a in rows),
                preparing=sum(a['idleReasons'].get('PreparingDevelopment',0) for a in rows),
                inUnits=events['RouteUnloadedUnits'], inVolume=events['RouteUnloadedVolume'],
                flowDelivered=total(parts,'delivered'), flowTrips=total(parts,'trips'),
                routeCycles=len(completed), routePaidMinor=sum(paid.values()),
                cycleMismatches=len(differences), firstMismatch=differences[0] if differences else None,
                loadOrUnloadTicks=len(handled), vehicleHandlingTicks=total(diag['vehicles'].values(), 'handlingTicks'))


def save(path, rows):
    with path.open('w', encoding='utf-8', newline='') as f:
        out = csv.DictWriter(f, fieldnames=rows[0].keys(), lineterminator='\n')
        out.writeheader()
        out.writerows(rows)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('out', type=Path)
    parser.add_argument('--root', type=Path)
    parser.add_argument('--worlds', nargs='+', default=['M1', 'M2'])
    args = parser.parse_args()
    if not __debug__:
        parser.error('Для сверок нужен Python без -O')
    args.out.mkdir(parents=True, exist_ok=True)
    save(args.out/'metrics-history.csv', list(historical()))
    if args.root:
        save(args.out/'metrics-current.csv', [current(args.root/name/'run', name) for name in args.worlds])

"""E6.18.1. Сверка наблюдений с журналом чеков и неперекрывающиеся окна вложений."""
from argparse import ArgumentParser
from collections import Counter, defaultdict
from decimal import Decimal
from pathlib import Path
from statistics import median
import csv

from economics import HERE, table


def read(folder, name, *identity):
    with (folder / f'{name}.csv').open(encoding='utf-8-sig', newline='') as stream:
        index = {}
        for row in csv.DictReader(stream):
            key = tuple(row[k] for k in ('world', *identity))
            assert key not in index, (name, 'повтор', key)
            index[key] = row
        return index


def verify(model, data):
    lines = read(model, 'seen-lines')
    panel = read(model, 'seen-industries', 'by', 'group')
    projects = read(model, 'seen-growth', 'actor', 'plant', 'kind', 'start')
    baskets = read(model, 'seen-baskets', 'end', 'group')
    earnings = read(model, 'seen-earnings', 'end')
    wallets = read(model, 'seen-wallets', 'end', 'group')
    stress = read(model, 'seen-stress', 'end', 'rule')
    for section in (panel, projects, baskets, earnings, wallets, stress):
        assert {(k[0],) for k in section} == set(lines)

    owners = read(data, 'owners', 'end', 'actor')
    windows = read(data, 'windows', 'start', 'end')
    receipts = read(data, 'receipts', 'start', 'end')
    runs = read(data, 'runs')
    long_worlds = {world for (world,), r in lines.items() if int(r['end']) >= 90000}
    if long_worlds:
        prefixes = read(model, 'seen-prefixes', 'end')
        assert {k[0] for k in prefixes} == long_worlds
        for (world, t), cut in prefixes.items():
            w = windows[world, '0', t]
            for k, field in [('work', 'work'), ('line', 'line'), ('made', 'output'), ('op', 'op'),
                             ('after', 'net'), ('capex', 'capex')]:
                assert Decimal(cut[k]) == Decimal(w[field]), (world, t, k)
            done = Counter(p['kind'] for key, p in projects.items()
                           if key[0] == world and int(p['ready']) <= int(t))
            for k, field in [('BuildingConstructed', 'plants'), ('BuildingUpgraded', 'upgrades'),
                             ('WorkshopOutfitCompleted', 'extra'), ('WorkshopModernizationCompleted', 'modern')]:
                assert done[k] == int(cut[field]), (world, t, field)
            if t == lines[world,]['end']:
                for k in ('credited', 'paidLoad', 'pay', 'energy'):
                    assert Decimal(cut[k]) == Decimal(lines[world,][k]), (world, k)

    for (world,), row in lines.items():
        end = row['end']
        assert runs[world,]['ticks'] == end
        w = windows[world, '0', end]
        for field in ('line', 'work', 'starved', 'missing', 'paused'):
            assert row[field] == w[field], (world, field)
        assert row['made'] == w['output']
        for view in ('level', 'sector'):
            parts = [r for (a, v, _), r in panel.items() if a == world and v == view]
            for field in ('line', 'work', 'made', 'credited', 'pay', 'energy', 'stock', 'oldStock',
                          'plank', 'steel', 'lubricant', 'spare', 'unfinished'):
                assert sum(Decimal(r[field]) for r in parts) == Decimal(row[field]), (world, view, field)
        people = [r for (a, t, _), r in owners.items() if a == world and t == end]
        assert len(people) == int(w['owners'])
        for field in ('op', 'capex', 'resident', 'tech', 'b2b'):
            assert sum(Decimal(r[field]) for r in people) == Decimal(w[field]), (world, field)
        kinds = Counter(r['kind'] for key, r in projects.items() if key[0] == world)
        for k, field in [('BuildingConstructed', 'plants'), ('BuildingUpgraded', 'upgrades'),
                         ('WorkshopOutfitCompleted', 'extra'), ('WorkshopModernizationCompleted', 'modern')]:
            assert kinds[k] == int(row[field]), (world, field)
        m = Counter()
        for start in range(0, int(end), 10000):
            t = str(min(start + 10000, int(end)))
            period = receipts[world, str(start), t]
            for k in ('needs', 'covered', 'allocated', 'regular', 'regularImport', 'durable',
                      'durableImport', 'durablePaid', 'durableAbroad', 'residentsMinor', 'residentImportsMinor'):
                m[k] += Decimal(period[k])
            ordinary, durable = (baskets[world, t, key] for key in ('regular', 'durable'))
            amounts = earnings[world, t]
            assert m['needs'] == int(ordinary['demand']) and m['covered'] == int(ordinary['sold'])
            assert m['allocated'] == Decimal(amounts['assigned'])
            assert int(ordinary['local']) == m['regular'] and int(ordinary['imported']) == m['regularImport']
            assert int(durable['local']) == m['durable'] and int(durable['imported']) == m['durableImport']
            assert Decimal(durable['localPaid']) == m['durablePaid'] and Decimal(durable['importPaid']) == m['durableAbroad']
            for side, field in [('localPaid', 'residentsMinor'), ('importPaid', 'residentImportsMinor')]:
                assert (Decimal(ordinary[side]) + Decimal(durable[side])) * 100 == m[field], (world, t, field)
            groups = [r for (a, b, g), r in baskets.items() if a == world and b == t and g.isdigit()]
            for field in ('demand', 'sold', 'local', 'imported', 'noMoney', 'noStock', 'price', 'pending',
                          'paid', 'limited', 'short'):
                assert sum(Decimal(r[field]) for r in groups) == Decimal(ordinary[field]), (world, t, field)
            for part in groups:
                q = wallets[world, t, part['group']]
                assert q['spent'] == part['paid'] and q['allocated'] == part['assigned']
            for rule in ('65', '70', '75', 'steps'):
                case = stress[world, t, rule]
                assert case['distributed'] == amounts['assigned'] and case['net'] == amounts['net']
                assert case['durable'] == amounts['durable']
            assert sum(int(amounts[f'periods{q}']) for q in (65, 70, 75, 80)) == int(t) // 100
    return projects.values()


def cohorts(projects):
    # Ранее начавшийся проект получает приоритет. Каждая пара окон
    # отнимает ровно 2h тиков у одного владельца независимо от вида проекта.
    samples = defaultdict(list)
    projects = sorted(projects, key=lambda x: (x['world'], x['actor'], int(x['start']), int(x['plant']), x['kind']))
    for h in (3000, 10000):
        last = Counter()
        for p in projects:
            world, actor, start = p['world'], p['actor'], int(p['start'])
            complete = bool(p[f'op{h}'])
            separate = complete and start - h >= last[world, actor]
            if separate:
                last[world, actor] = start + h
            samples[world, p['kind'], h].append((p, complete, separate))
    return samples


def summary(samples):
    for (world, kind, h), group in sorted(samples.items()):
        pairs = [p for p, ok, _ in group if ok]
        separate = [p for p, _, free in group if free]
        op = [Decimal(r[f'op{h}']) for r in pairs]
        net = [Decimal(r[f'afterAll{h}']) for r in pairs]
        assert all(g - Decimal(r[f'capital{h}']) == n for g, n, r in zip(op, net, pairs))
        yield dict(world=world, kind=kind, horizon=h, completed=len(group), pairs=len(pairs),
                   better=sum(x > 0 for x in op), medianOp=median(op) if op else '',
                   positive=sum(x > 0 for x in net), medianAfter=median(net) if net else '',
                   withoutKit=sum(x > Decimal(p[f'kit{h}']) for x, p in zip(net, pairs)),
                   disjoint=len(separate),
                   disjointPositive=sum(Decimal(r[f'afterAll{h}']) > 0 for r in separate),
                   isolated=sum(int(r[f'other{h}']) == 0 for r in pairs))


def late(samples, data):
    # Фиксируем границы по дате списания. Для стадии после 440 обе
    # половины пары должны целиком идти после первого достижения предела.
    # Оценка возврата существует только для полностью наблюдаемых пар.
    windows = read(data, 'receipts', 'start', 'end')
    for (world, lo, hi), window in sorted(windows.items(), key=lambda x: (x[0][0], int(x[0][1]))):
        lower, upper = int(lo), int(hi)
        first = int(window['firstCap']) if window['firstCap'] else None
        for (name, kind, h), cohort in sorted(samples.items()):
            if world != name or h != 3000:
                continue
            group = [(p, ok, free) for p, ok, free in cohort if lower < int(p['start']) <= upper]
            if not group:
                continue
            pairs = [p for p, ok, _ in group if ok]
            disjoint = [p for p, _, free in group if free]
            after = [p for p in pairs if first and int(p['start']) - h > first]
            solo = [p for p in pairs if Decimal(p['capital3000']) == Decimal(p['price'])]
            recovered = [int(p['recovered3000']) for p in pairs if p['recovered3000']]
            def positive(rows):
                return sum(Decimal(p['afterAll3000']) > 0 for p in rows)
            yield dict(world=world, start=lower, end=upper, kind=kind, firstCap=first,
                       projects=len(group), pairs=len(pairs), positive=positive(pairs),
                       medianAfter=median(Decimal(p['afterAll3000']) for p in pairs) if pairs else '',
                       medianRecovered=median(recovered) if recovered else '', recovered=len(recovered),
                       disjoint=len(disjoint), disjointPositive=positive(disjoint),
                       onlyThisPayment=len(solo), onlyPositive=positive(solo),
                       postCap=len(after), postCapPositive=positive(after))


def matched(projects, model, boundary=90000):
    # Не используем доступные в более длинном экспорте дополнительные
    # платежи, завершения и продажи после общей границы.
    worlds = {k[0] for k, r in read(model, 'seen-lines').items() if int(r['end']) >= boundary}
    selected = [dict(p) for p in projects if p['world'] in worlds and int(p['ready']) <= boundary]
    by_owner = defaultdict(list)
    for p in selected:
        by_owner[p['world'], p['actor']].append(int(p['start']))
    for p in selected:
        t = int(p['start'])
        for h in (3000, 10000):
            if t + h - 1 > boundary:
                p[f'op{h}'] = ''
            p[f'other{h}'] = sum(t - h <= u < t + h for u in by_owner[p['world'], p['actor']]) - 1
    return selected


def recovery(projects, model):
    # Сравниваем одни и те же проекты на двух горизонтах. Выбор
    # непересекающихся окон делаем по более широкому из них.
    for boundary in (30000, 90000):
        samples = cohorts(matched(projects, model, boundary))
        for (world, kind, h), group in sorted(samples.items()):
            if h != 10000:
                continue
            pairs = [p for p, ok, _ in group if ok]
            if not pairs:
                continue
            assert all(p['op3000'] for p in pairs)
            def signs(p):
                return Decimal(p['afterAll3000']) > 0, Decimal(p['afterAll10000']) > 0
            counts = Counter(signs(p) for p in pairs)
            free = [p for p, _, disjoint in group if disjoint]
            out = dict(world=world, end=boundary, kind=kind, pairs=len(pairs),
                       both=counts[True, True], shortOnly=counts[True, False],
                       longOnly=counts[False, True], neither=counts[False, False],
                       disjoint=len(free), disjointBoth=sum(all(signs(p)) for p in free))
            for horizon in (3000, 10000):
                times = [int(p[f'recovered{horizon}']) for p in pairs if p[f'recovered{horizon}']]
                assert len(times) == sum(Decimal(p[f'afterAll{horizon}']) >= 0 for p in pairs)
                out[f'recovered{horizon}'] = len(times)
                out[f'medianRecovered{horizon}'] = median(times) if times else None
            yield out


if __name__ == '__main__':
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('--model', type=Path, default=HERE / 'model')
    parser.add_argument('--data', type=Path, default=HERE / 'data')
    args = parser.parse_args()
    projects = verify(args.model, args.data)
    samples = cohorts(projects)
    table(args.model, 'seen-results', summary(samples))
    table(args.model, 'seen-late', late(samples, args.data))
    common = matched(projects, args.model)
    if common:
        table(args.model, 'seen-90k', summary(cohorts(common)))
    changes = list(recovery(projects, args.model))
    if changes:
        table(args.model, 'seen-recovery', changes)

"""E6.18.1. Начисленная потребность в стали и погашение долга по цехам."""
from argparse import ArgumentParser
from bisect import bisect_right
from collections import Counter, defaultdict
from pathlib import Path
import csv
import json

from economics import HERE, table


def read(model, name, world):
    with (model / ('seen-' + name + '.csv')).open(encoding='utf-8-sig', newline='') as stream:
        return [r for r in csv.DictReader(stream) if r['world'] == world]


def study(path, model, details):
    run, world = path / 'run', path.name
    lines, = read(model, 'lines', world)
    end = int(lines['end'])
    settings = json.loads((run / 'scenario.json').read_bytes())
    den = 200 * settings['economy']['industry']['supply']['serviceTicks']
    dates, sites = defaultdict(list), {}
    for project in read(model, 'growth', world):
        if project['kind'] in ('BuildingConstructed', 'BuildingUpgraded'):
            dates[int(project['plant'])].append(int(project['ready']))
            sites[int(project['plant'])] = project
    for days in dates.values():
        days.sort()
    assert len(dates) == int(lines['plants'])
    parent = {p: p for p in dates}
    for line in json.loads((run / 'workshops.json').read_bytes())['additional']:
        parent[line['unit']['definition']['id']] = line['enterprise']
    intervals = defaultdict(Counter)
    work = {p: bytearray(end + 1) for p in dates}
    parts = ('plank', 'steel', 'lubricant', 'spare')
    issued = defaultdict(lambda: defaultdict(list))
    warnings = defaultdict(dict)
    levels = defaultdict(Counter)
    for plant, days in dates.items():
        # Единица базовой нагрузки на корпус за тик, в том числе при паузе.
        for level, day in enumerate(days, 1):
            last = days[level] - 1 if level < len(days) else end
            levels[level]['line'] += last - day + 1
            while day <= last:
                start = (day - 1) // 10000 * 10000
                stop = min(start + 10000, last)
                intervals[start, plant]['points'] += (level - 1) * (stop - day + 1)
                day = stop + 1
    with (run / 'events.jsonl').open('rb') as stream:
        for raw in stream:
            if b'"type":"WagesPaid"' not in raw and b'"type":"Maintenance' not in raw:
                continue
            e = json.loads(raw)
            unit = e['entityId']
            if unit not in parent:
                continue
            tick = e['tick']
            plant = parent[unit]
            level = bisect_right(dates[plant], tick)
            assert level > 0
            c = intervals[(tick - 1) // 10000 * 10000, plant]
            if e['type'] == 'WagesPaid':
                c['points'] += 199 * (level - 1)
                work[plant][tick] += 1
                c['work'] += 1
                levels[level]['work'] += 1
            elif e['type'] == 'MaintenanceUsed':
                issued[plant][tick].append((parts.index(e['itemId']), e['quantity']))
                if e['itemId'] == 'steel':
                    c['issued'] += e['quantity']
            elif e['type'] in ('MaintenanceDue', 'MaintenanceSettled'):
                assert tick not in warnings[plant]
                warnings[plant][tick] = e['type'] == 'MaintenanceDue'
    for row in read(model, 'industries', world):
        if row['by'] == 'level':
            level = int(row['group'])
            assert levels[level]['work'] == int(row['work'])
            if not int(lines['extra']):
                assert levels[level]['line'] == int(row['line'])
    debt, tails = Counter(), Counter()
    accounts = {p: [0] * len(parts) for p in dates}
    for row in read(model, 'materials', world):
        if row['item'] != 'steel':
            continue
        start = int(row['start'])
        first = sum(value // den for value in debt.values())
        total = Counter()
        for plant in dates:
            c = intervals[start, plant]
            total.update(c)
            opening = debt[plant]
            debt[plant] += c['points'] - c['issued'] * den
            assert debt[plant] >= 0, (world, start, plant, debt[plant])
            # Верификация вторым способом. Пересчитываем заявку по каждому
            # тику с учётом параллельных линий и фактического списания стали.
            begin, stop = max(start + 1, dates[plant][0]), int(row['end'])
            if begin > stop:
                continue
            meters, prior, days = accounts[plant], tails[plant], dates[plant]
            due = max(meters) >= den
            switches = warnings[plant]
            paid = issued[plant]
            activity = work[plant]
            overdue = peak = streak = longest = any_part = steel_only = 0
            pay_ticks = []
            for t in range(begin, stop + 1):
                level, load = bisect_right(days, t), 1 + 199 * activity[t]
                for i in range(min(level, len(parts))):
                    meters[i] += (level - i) * load
                if t in paid:
                    for i, qty in paid[t]:
                        meters[i] -= qty * den
                        assert meters[i] >= 0, (world, plant, t, parts[i])
                        if parts[i] == 'steel':
                            pay_ticks.append(t)
                # События предупреждения возникают при смене статуса по
                # совокупности всех четырёх материалов здания.
                was_due, due = due, max(meters) >= den
                assert switches.get(t) == (due if was_due != due else None), (world, plant, t)
                any_part += due
                meter = meters[1]
                if meter >= den:
                    steel_only += max(meters[0], meters[2], meters[3]) < den
                    overdue += 1
                    prior += 1
                    streak += 1
                    longest = max(longest, streak)
                    peak = max(peak, meter // den)
                else:
                    prior = streak = 0
            tails[plant] = prior
            assert meter == debt[plant]
            assert len(pay_ticks) == len(set(pay_ticks))
            details.append(dict(world=world, start=start, end=stop, plant=plant,
                                actor=sites[plant]['actor'], sector=sites[plant]['sector'],
                                level=bisect_right(days, stop), available=stop - begin + 1,
                                work=c['work'], openingDue=opening // den,
                                newDue=meter // den + c['issued'] - opening // den,
                                used=c['issued'], closingDue=meter // den,
                                issueTicks=len(pay_ticks), firstIssue=pay_ticks[0] if pay_ticks else None,
                                lastIssue=pay_ticks[-1] if pay_ticks else None, dueTicks=overdue,
                                peakDue=peak, longestInPeriod=longest, tail=prior,
                                anyDueTicks=any_part, steelOnlyTicks=steel_only))
        assert total['issued'] == int(row['service'])
        last = sum(value // den for value in debt.values())
        yield dict(world=world, start=start, end=row['end'], work=total['work'],
                   serviceTicks=den // 200, accrued=total['points'] / den,
                   openingDue=first, newDue=last + total['issued'] - first,
                   used=total['issued'], closingDue=last,
                   plantsDue=sum(value >= den for value in debt.values()))


if __name__ == '__main__':
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('paths', type=Path, nargs='+')
    parser.add_argument('--model', type=Path, default=HERE / 'model')
    parser.add_argument('--append', action='store_true')
    args = parser.parse_args()
    details = []
    records = [r for path in args.paths for r in study(path, args.model, details)]
    for name, rows in [('seen-wear', records), ('seen-plant-wear', details)]:
        output = args.model / (name + '.csv')
        if args.append and output.exists():
            names = {path.name for path in args.paths}
            with output.open(encoding='utf-8-sig', newline='') as stream:
                rows.extend(row for row in csv.DictReader(stream) if row['world'] not in names)
        table(args.model, name, sorted(rows, key=lambda x: (x['world'], int(x['start']), int(x.get('plant', 0)))))

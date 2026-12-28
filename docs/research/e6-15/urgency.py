"""Разделяем срабатывание правила отправки и реальное движение груза."""
from collections import defaultdict, Counter
import csv
import json
from pathlib import Path
import sys


def trace(world):
    root = world/'run'
    plans = {}
    for raw in (root/'commands.jsonl').open('rb'):
        if b'"SetItinerary"' in raw:
            cmd = json.loads(raw)['command']
            a = cmd['action']
            if a.get('route'):
                plans[cmd['notBeforeTick'], a['vehicleId']] = a['route']
    rows = defaultdict(Counter)
    routes, pending = {}, {}
    for raw in (root/'events.jsonl').open('rb'):
        if not (b'"Route' in raw or b'"UrgentDispatch"' in raw) or b'"RouteWages"' in raw:
            continue
        ev = json.loads(raw)
        t, kind, r, q = (ev[k] for k in ('tick','type','entityId','quantity'))
        if kind == 'RouteConfigured':
            plan = plans[t,q]
            actions = [a for s in plan['stops'] for a in s['actions'] if a['load']]
            d = plan.get('dispatch') or {}
            key = (world.name,ev['actorId']['value'],q,'+'.join(sorted(set(a['item'] for a in actions))),
                   len(actions),d.get('minimumPercent',0),d.get('stockBatches',0))
            routes[r] = key
            rows[key]['configured'] += 1
        if r not in routes:
            continue
        key = routes[r]
        c = rows[key]
        if kind == 'UrgentDispatch':
            c['urgent'] += 1
            if r in pending:
                c['overlap'] += 1
            pending[r] = t
            c['announcedVolume'] += q
        if kind == 'RouteCompleted':
            c['cycles'] += 1
        if r in pending:
            if kind == 'RouteDeparture' and not q and not ev['amountMinor']==0:
                c['capacity'] += ev['amountMinor']
            if kind == 'RouteLoaded':
                c['loaded'] += q
            if kind == 'RouteUnloaded':
                c['delivered'] += q
            if kind == 'RouteCompleted':
                c['closed'] += 1
                c['ticks'] += t-pending.pop(r)
    for k,c in sorted(rows.items()):
        yield (*k,*(c[n] for n in FIELDS))


FIELDS = 'configured cycles urgent overlap closed ticks announcedVolume capacity loaded delivered'.split()
if __name__ == '__main__':
    writer = csv.writer(sys.stdout,lineterminator='\n')
    writer.writerow(['world','owner','truck','items','sources','threshold','batches',*FIELDS])
    for folder in sys.argv[1:]:
        writer.writerows(trace(Path(folder)))

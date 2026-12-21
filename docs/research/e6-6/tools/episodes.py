"""Дефициты по срезам, временные отметки команд и длительность физической выдачи."""
import sys
import json
from bisect import bisect_right
from collections import Counter, defaultdict
from pathlib import Path
from statistics import median
from measure66 import DOC, read, table


def analyze(folder, rows, activity):
    d = read(folder/'run/economy-diagnostics.json')
    signals = defaultdict(list)
    by_actor = defaultdict(Counter)
    last = {}
    waited = defaultdict(list)
    with (folder/'run/commands.jsonl').open() as f:
        for x in map(json.loads,f):
            a = x['command']['action']
            who = x['authenticatedActor']['value']
            if a['kind'] in ('BuyImport','BuyGoods','PublishNeed','Harvest','StartHarvesting','Transfer'):
                signals[who,a['itemId']].append(x['submittedAtTick'])
            by_actor[who][a['kind']] += 1
    with (folder/'run/events.jsonl').open() as f:
        for x in map(json.loads,f):
            if not x['actorId']:
                continue
            who = x['actorId']['value']
            k = x['type']
            if k=='ShopPurchase':
                last[x['entityId']] = (x['tick'],x['quantity'])
            if k=='GoodsCollected':
                t,q = last[x['entityId']]
                waited[who].extend([x['tick']-t]*x['quantity'])
                assert q>=x['quantity'] and t<=x['tick']
                last[x['entityId']] = (t,q-x['quantity'])
            if k=='CommandRejected':
                by_actor[who]['reject:'+x['reasonCode']] += 1
            if k in ('RouteCompleted','RouteDeparture','RouteUnloaded','BoxesUsed','MaintenanceUsed'):
                by_actor[who][k] += 1
    for who,c in sorted(by_actor.items()):
        activity.append(dict(run=folder.name,actor=who,delivered=len(waited[who]),
            lagMedian=median(waited[who]) if waited[who] else None,lagTicks=sum(waited[who]),lagMax=max(waited[who],default=None),
            actions=c))
    for x in d['availability']:
        c = x.get('context')
        if not c or x['input']>=c['required']:
            continue
        actor,item,tick = x['actor'],x['item'],x['tick']
        commands = signals[actor,item]
        pos = bisect_right(commands,tick)
        rows.append(dict(run=folder.name,actor=actor,item=item,tick=tick,needed=c['required']-x['input'],
            prior=commands[pos-1] if pos else None,following=commands[pos] if pos<len(commands) else None,
            **{k:x[k] for k in ('input','machines','inTransit','waiting','orderable','importUnits','ownFree')},**c))


if __name__=='__main__':
    root = Path(sys.argv[1])
    rows, activity = [], []
    for case in sorted(root.glob('*/cost.json')):
        if read(case)['ticks']==6000:
            analyze(case.parent,rows,activity)
    table(root/'contexts.csv',rows)
    table(DOC/'data/activity.csv',activity)
    print(len(rows),'срезов с неполным комплектом')

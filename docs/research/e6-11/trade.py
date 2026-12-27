"""Сверка сделок и доступных предложений в наблюдениях именно покупателя."""
from pathlib import Path
from collections import Counter, defaultdict
import argparse
import json
import sys

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'e6-10'))
from study import read, rows, write, window
from research_business import BusinessAudit
from research_decision_archive import Archive


def offers(folder, imports):
    by_key = {(t-1,a) for t,a,*_ in imports}
    observed = {}
    snapshots = {}
    standing = {x['command']['commandId']:x['command']['action']['mandate'] for x in rows(folder/'commands.jsonl')
                if x['command']['action']['kind']=='SetSupplyPolicy'}
    with Archive(folder/'decisions.dag.zip') as ar:
        idx = ar.fields.index(b'"retail":')
        for i, key in enumerate(ar.rows):
            if tuple(key) not in by_key or not key[0]:
                continue
            entry = ar._entry('turns',i)
            meta = json.loads(entry['metadata'])
            if meta.get('voting') or not meta.get('decision'):
                continue
            decision = meta['decision']
            orders = {cmd:act for cmd, act in zip(meta['commandIds'],decision['actions'])
                      if act['kind']=='BuyImport'}
            view = json.loads(ar._render(entry['roots'][idx]))
            if not view:
                continue
            snapshots[tuple(key)] = view['offers'], view.get('wholesale',[])
            for cmd, act in orders.items():
                observed[cmd] = act['itemId'], decision['reason']
    for tick, actor, item, qty, amount, cmd in imports:
        match = observed.get(cmd)
        policy=standing.get(cmd)
        channel='Policy' if policy else 'Direct' if match and match[0]==item else 'Other'
        result = dict(start=window(tick),tick=tick,buyer=actor,item=item,units=qty,minor=amount,
                      channel=channel,localEnabled=policy.get('local') if policy else None,
                      planned=policy.get('planned') if policy else None)
        if (tick-1,actor) not in snapshots or channel=='Other':
            yield dict(**result,status='NoSnapshot')
            continue
        reason=match[1] if match else 'SetSupplyPolicy'
        retail,wholesale=snapshots[tick-1,actor]
        quotes = [(s['shelf']['price'], s['canOrder'], s['seller']) for s in retail
                  if s['seller']!=actor and s['shelf']['item']==item and s['shelf']['open']]
        for x in wholesale:
            w=x['order']
            if (w['item']==item and w['seller']!=actor and w['buyer'] in (actor,0)
                    and w['end']>tick and w['status']=='Active'):
                limit=min(w['minimum'],w['remaining'])
                quotes.append((w['price'], x['available'] if qty>=limit else 0,w['seller']))
        valid=sorted(x for x in quotes if x[1]>=qty)
        status = ('NotListed' if not quotes else 'Insufficient' if not valid else
                  'HigherAsk' if valid[0][0]*qty>amount else 'AtOrBelowImport')
        yield dict(**result,status=status,reason=reason,listings=len(quotes),
                   lowest=valid[0][0] if valid else None,seller=valid[0][2] if valid else None)


def measure(path, out, inspect):
    folder=path/'run'
    audit=BusinessAudit()
    state=read(folder/'final-state.json')
    sectors={r['actorId']:r['industryId'] for r in read(folder/'scenario.json')['startingSpecializationRoster']}
    accounts={p['accountId']['value']:p['id']['value'] for p in state['participants']}
    for r in rows(folder/'events.jsonl'):
        audit.event(r,(r.get('actorId') or {}).get('value'))
    for r in rows(folder/'ledger.jsonl'):
        audit.payment(r,accounts)
    assert not audit.unknown, audit.unknown
    assert not any(audit.events.values())
    for name, table in audit.tables(sectors):
        write(out/(name+'.csv'),[dict(world=path.name,**x) for x in table])
    print(path.name, sum(x['minor'] for x in audit.pairs.values()),len(audit.imports), flush=True)
    if inspect:
        table=list(offers(folder,audit.imports))
        write(out/'offers.csv',[dict(world=path.name,**x) for x in table])
        totals=defaultdict(Counter)
        for x in table:
            totals[x['status'],x['item'],x['channel']].update(payments=1,units=x['units'],minor=x['minor'])
        write(out/'import-options.csv',[dict(world=path.name,status=k[0],item=k[1],channel=k[2],**v)
              for k,v in sorted(totals.items())])


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('out',type=Path)
    p.add_argument('runs',type=Path,nargs='+')
    p.add_argument('--inspect',action='store_true')
    a=p.parse_args()
    for path in a.runs:
        out=a.out/path.name
        out.mkdir(exist_ok=True,parents=True)
        measure(path,out,a.inspect)

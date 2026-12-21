"""Проверки компактных материалов E6.7 без сборки и запуска экономического мира."""
from collections import Counter
import csv
import json
from pathlib import Path

root=Path(__file__).resolve().parents[1]
def read(name):
    return json.loads((root/name).read_bytes())


def rows(name):
    with (root/'data'/(name+'.csv')).open(encoding='utf-8') as f:
        return list(csv.DictReader(f))


design=read('data/design.json')
runs=read('data/runs.json')['worlds']
recovery=read('data/recovery.json')
budget=read('data/budget.json')
assert sum(x['ticks'] for x in runs.values())==design['target']==budget['series']
assert sum(budget.values())<=design['limit']
assert len(runs)==18 and set(runs)=={x['run'] for x in rows('worlds')}
assert max(x['ticks'] for x in runs.values())<=design['perRunLimit']
for name,state in recovery.items():
    assert state['stateHash']==runs[name]['state'] and state['controllerStateHash']==runs[name]['controller']
for key,r in runs.items():
    control=runs[('A' if key[0] in 'AC' else 'B')+key[1:]]
    assert r['scenarioWithoutVersion']==control['scenarioWithoutVersion']
    assert r['roster']==control['roster']
a,b=[read('plans/'+v+'.json') for v in ('V5','V6')]
assert a['ticks']==b['ticks']==60000 and a['opening']['frozen']==runs['A42']['roster']
assert {k for k in set(a)|set(b) if a.get(k)!=b.get(k)}=={'id','title','generations','commerce'}
assert set(a['generations'].values())=={'V5'} and set(b['generations'].values())=={'V6'}
assert b['commerce']==dict(direct=True,preorders=True)

worlds={r['run']:r for r in rows('worlds')}
talks,links=rows('talks'),rows('pairs')
for c in rows('commerce'):
    k=c['run']
    t=[r for r in talks if r['run']==k]
    pairs=[p for p in links if p['run']==k]
    signed=[r for r in t if int(r['contract'])]
    assert len({r['id'] for r in t})==len(t)==int(c['requests'])
    assert len({r['contract'] for r in signed})==len(signed)==int(c['contracts'])
    assert all(x['seller']!=x['buyer'] and int(x['delivered'])<=int(x['units']) and
               int(x['price'])*int(x['delivered'])==int(x['paidMinor']) for x in t)
    for field,col in [('paidMinor','deliveryMinor'),('delivered','delivered')]:
        assert sum(int(x[field]) for x in t)==int(c[field])==sum(int(x[col]) for x in pairs)
    assert sum(int(x['paidMinor'])-int(x['taxMinor'])-int(x['fineMinor']) for x in t)==int(c['sellerNetMinor'])
    assert int(worlds[k]['interUnits'])==sum(int(x['delivered'])+int(x['shelfHanded']) for x in pairs if x['source']!=x['destination'])
    assert sum(x['status']=='Fulfilled' for x in t)==int(c['fulfilled'])
    assert sum(x['repeat']=='True' for x in t)==int(c['repeats'])
    for row in signed:
        if row['status']=='Breached':
            assert int(row['refund'])==int(row['price'])*(int(row['units'])-int(row['delivered']))
print(len(worlds),'миров,',sum(budget.values()),'тиков,',Counter(t['status'] for t in talks))

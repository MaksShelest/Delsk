"""Автономная проверка первичных таблиц из Git. Записи мира и .NET не требуются."""
from collections import Counter
import csv
import json
from statistics import mean
from run import DOC, PLAN, read

data=DOC/'data'


def table(name):
    with (data/(name+'.csv')).open(encoding='utf-8',newline='') as f:
        return list(csv.DictReader(f))


def counters(rows):
    result=Counter()
    for r in rows:
        result.update(json.loads(r['counts']))
    return result


worlds=table('worlds')
sectors=table('sectors')
items=table('items')
stamps=table('chains')
decisions=table('decisions')
runs=read(data/'runs.json')
replays=read(data/'replays.json')
assert len(worlds)==len(runs)==8 and len(sectors)==64 and len(stamps)==16
for w in worlds:
    name=w['run']
    group=[s for s in sectors if s['run']==name]
    assert len({s['id'] for s in group})==8
    assert sum(int(s['starters']) for s in group)==PLAN['players']
    for col,key in [('units','output'),('plants','built'),('importMinor','imports'),('active','staffed'),
                    ('salesMinor','sales'),('capitalMinor','capital'),('operatingMinor','operating'),
                    ('lessSupportMinor','lessSupport'),('goodsSupportMinor','goods'),('cashSupportMinor','cash'),
                    ('investmentMinor','investment'),('machineUnits','mechanized'),('lineTicks','lineTicks')]:
        assert sum(int(s[col]) for s in group)==int(w[key]),(name,key)
    assert int(w['capital'])==sum(int(w[k]) for k in ('goods','cash','lessSupport'))
    totals=counters(x for x in items if x['run']==name)
    assert totals['CapitalSaleSettledMinor']+totals['ResidentPurchaseMinor']==int(w['sales'])
    assert totals['ImportPurchasedMinor']==int(w['imports'])
    assert totals['ProductionCompleted']==int(w['output'])
    if name.startswith('D'):
        assert all(int(s['firstPaid'])>=int(s['firstOutput'])>0 for s in group)
        for row in (r for r in stamps if r['run']==name):
            got=Counter(json.loads(row['received']))
            got.subtract(json.loads(row['materials']))
            recipe=json.loads(row['inputs'])
            assert all(got[k]>=v for k,v in recipe.items())
            assert all(got[k]*v==got[j]*recipe[k] for k in recipe for j,v in recipe.items())
for seed in PLAN['seeds']:
    a,b,c,d=[runs[arm+str(seed)] for arm in PLAN['arms']]
    assert a['dlls']==b['dlls']==c['dlls']==d['dlls']
    for f in ('commands.jsonl','events.jsonl','opening.json','ledger.jsonl'):
        assert a['hashes'][f]==b['hashes'][f]
for arm in PLAN['arms']:
    pair=[w for w in worlds if w['run'][0]==arm]
    def avg(field):
        return mean(int(w[field]) for w in pair)
    print(arm,'продажи, поток, капитал, капитал за вычетом помощи, импорт',
          [avg(k)/100 for k in ('sales','operating','capital','lessSupport','imports')],
          'питание, %',round(100*avg('foodConsumed')/avg('foodRequested'),2))
for goal in sorted({r['goal'] for r in decisions}):
    print(goal,dict(counters(r for r in decisions if r['goal']==goal and r['run'][0]!='B')))
for key in ('legacy7','replay8'):
    for field in ('ticks','controller','state','sha256'):
        assert replays[key]['original'][field]==replays[key]['repeat'][field]
assert sum(replays['ticks'].values())==replays['total']==63200
assert read(data/'parallel.json')['ticks']==replays['ticks']['labPair']
assert read(data/'eta.json')['recorded']['all']['observations']==115
assert sum(len(row['checks']) for row in read(data/'maps.json'))==30
print('Сверка пройдена')

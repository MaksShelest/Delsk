"""Длительность стадий, денежный и физический след, бюджет запусков и каналы для всего справочника."""
from pathlib import Path
from statistics import mean
from collections import Counter
import csv
import json
import sys
from city import DOC,run
from measure import table

root=Path(sys.argv[1]).resolve()
dest=DOC/'data'
worlds=run.read(dest/'runs.json')['worlds']
costs={p.parent.name:run.read(p)['ticks'] for p in root.glob('*/cost.json')}
assert sum(costs.values())==120000 and max(costs.values())==6000
run.save(dest/'budget.json',dict(ticks=sum(costs.values()),runs=costs))
phases=[]
examples=[]
for key in worlds:
    p=root/key/'run'
    profile=run.read(p/'host-profile.json')
    window=profile['windows']
    assert window[-1]['to']==6000
    values={r['phase']:r for r in profile['phases']}
    stages=('state-hash','hash-prepare','hash-serialize','hash-sha256','field-graph-City','field-write-City',
            'field-graph-CityDemand','field-write-CityDemand','inspect-sample','economy-observation','invariant-flows-and-wip')
    phases.append(dict(run=key,**{'ms.'+s:values[s]['milliseconds']/6000 for s in stages if s in values},
        **{'bytes.'+s:values[s]['allocatedBytes']/6000 for s in stages if s in values},
        **{'ms.to'+str(end):sum(w['milliseconds'] for w in window if end-1000<w['to']<=end)/1000 for end in range(1000,6001,1000)}))
    if key in ('A120011','D42','C73129','D73129','D120011'):
        seen=set()
        with (p/'events.jsonl').open() as stream:
            for e in map(json.loads,stream):
                item=e.get('itemId')
                if e['type']=='ResidentPurchase' and (item,e['reasonCode']) not in seen:
                    seen.add((item,e['reasonCode']))
                    examples.append(dict(run=key,tick=e['tick'],reason=e['reasonCode'],seller=e['actorId']['value'],
                        item=item,units=e['quantity'],paid=e['amountMinor'],shop=e['entityId']))
table(dest/'profile.csv',phases)
table(dest/'examples.csv',examples)
p=run.read(root/'profiles/real-v1-12.json')['world']
recipes=p['recipes']
traded={x['itemId'] for x in p['rules']['productionContent']['imports']}
from research_households import GROUPS,ITEMS,CATEGORIES
eligible={item:GROUPS[k] for item,k in zip(ITEMS,CATEGORIES)}
source={r['outputItem']:r['id'] for r in reversed(recipes)}
inputs=Counter()
for r in recipes:
    for m in r.get('inputs') or []:inputs[m['itemId']]+=1
    if r.get('inputItem'):inputs[r['inputItem']]+=1
rows=[]
for item in p['items']:
    k=item['id']
    city='еда' if k in ITEMS[:5] else 'оснащение' if k in ('furniture','electronics') else 'материалы' if k in ('plank','gravel','steel','glass','concrete') else ''
    use='вход рецепта' if inputs[k] else 'готовая продукция или оснащение'
    if k in ('spare','lubricant','plank','steel'):use+=' и обслуживание'
    if k=='box':use='упаковка'
    rows.append(dict(item=k,base=item['basePriceMinor'],volume=item['unitVolume'],origin=source.get(k,'ресурс или терминал'),
        household=eligible.get(k,''),municipal=city,enterprise='лавка или договор',use=use,
        capitalImport=k in traded,capitalOutput=k in source))
table(dest/'catalog.csv',rows)
if len(sys.argv)>2:
    path=Path(sys.argv[2])
    table(dest/'probability.csv',[dict(premium=d,goalPct=g,lots=100000,higher=int((path/f'{d}.txt').read_text()))
        for d,g in zip((0,3,5,10,15,20,30,50,100,900),(50,40,34,22,15,10,4,1,0,0))])

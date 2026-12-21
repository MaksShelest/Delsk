"""Сверка экономических контрольных сумм, чеков, потребления, пауз и бюджета."""
from collections import Counter
from pathlib import Path
import json
import sys
from run import DOC, read, save
from measure import sha, table

root=Path(sys.argv[1])
follow='--followup' in sys.argv
data=DOC/'data'/('final' if follow else '')
worlds=read(data/'runs.json')
receipts=[]
operations=[]
owners=[]
samples=[]
timings=[]
requests=[]
for key,metadata in worlds.items():
    base=root/'second' if follow and key[0] in 'CD' else root
    folder=base/key/'run'
    checks={}
    funded=set()
    counts=Counter()
    rejected=Counter()
    live={}
    for line in (folder/'events.jsonl').open():
        e=json.loads(line)
        kind=e['type']
        ref=e['entityId']
        if kind in ('DemandFunded','DemandExpired','DemandCancelled','DemandPurchased'):
            actor=e['actorId']['value']
            if kind=='DemandFunded':
                assert actor not in live
                row=dict(run=key,actor=actor,item=e['itemId'],units=e['quantity'],hold=e['amountMinor'],
                         tick=e['tick'],end=None,result='Active',receipt=None)
                requests.append(row)
                live[actor]=row
            else:
                row=live.pop(actor)
                assert row['item']==e['itemId']
                row.update(end=e['tick'],result=kind,receipt=ref if kind=='DemandPurchased' else None)
        if kind=='CommandRejected':
            rejected[e['reasonCode']]+=1
        if kind=='DemandPurchased':
            funded.add(ref)
        elif kind=='ShopPurchase':
            assert ref not in checks
            checks[ref]=dict(run=key,id=ref,buyer=e['actorId']['value'],shop=e['reasonCode'],item=e['itemId'],
                quantity=e['quantity'],paid=e['amountMinor'],tick=e['tick'],collected=0)
        elif kind=='ShopRevenue':
            row=checks[ref]
            assert e['itemId']==row['item'] and e['amountMinor']==row['paid']
            row['seller']=e['actorId']['value']
        elif kind=='GoodsCollected':
            row=checks[ref]
            row['collected']+=e['quantity']
            row['delay']=e['tick']-row['tick']
            assert e['itemId']==row['item'] and e['actorId']['value']==row['buyer']
        elif kind in ('MaintenanceUsed','ConstructionMaterialConsumed'):
            counts[kind+'.'+e['itemId']]+=e['quantity']
    for row in checks.values():
        assert row['collected']==row['quantity'] and row['seller']!=row['buyer']
        receipts.append(dict(row,funded=row['id'] in funded))
    diag=read(folder/'economy-diagnostics.json')
    for line in (folder/'economy-samples.jsonl').open():
        s=json.loads(line)
        if not s['tick'] or s['tick']%1500: continue
        r=s['trading']
        paid=[x for x in checks.values() if x['tick']<=s['tick']]
        assert r['purchases']==len(paid) and r['turnover']==sum(x['paid'] for x in paid)
        assert r['units']==sum(x['quantity'] for x in paid) and r['collected']<=r['units']
        samples.append(dict(run=key,tick=s['tick'],**r))
    progress=[json.loads(line) for line in (folder/'performance.jsonl').open()]
    rates={}
    for label,lo,hi in [('early',0,1500),('late',4500,6000)]:
        a=min(progress,key=lambda x:abs(x['tick']-lo))
        b=min(progress,key=lambda x:abs(x['tick']-hi))
        rates[label+'Start']=a['tick']
        rates[label+'End']=b['tick']
        for field in ('activeSeconds','cpuSeconds'):
            rates[label+'Ms'+field[:-7]]=round((b[field]-a[field])*1000/(b['tick']-a['tick']),4)
    timings.append(dict(run=key,**rates,rejections=dict(rejected)))
    for shop in diag['shops']:
        a=shop['actor']
        values=Counter()
        for w in diag['industrial']['windows']:
            values.update({k:v for k,v in w['actors'][str(a)].items() if k.startswith('owner') and k.endswith('Ticks')})
        sold=[x for x in checks.values() if x['seller']==a]
        owners.append(dict(run=key,actor=a,**dict(values),open=sum(l['shelf']['open'] for l in shop['shelves']),
            stocked=sum(l['units']>0 for l in shop['shelves']),units=sum(l['units'] for l in shop['shelves']),
            b2bBuyers=len({x['buyer'] for x in sold}),b2bUnits=sum(x['quantity'] for x in sold),
            b2bDelay=sum(x['delay'] for x in sold)))
    opening=read(folder/'opening.json')
    assert opening['local']['completed']==len(checks)
    road=sum(r['minor'] for r in diag['payments'] if r['reason'].startswith('RoadPrincipal:') and r['from'].startswith('actor-'))
    sample=Counter()
    for c in diag['market']['counts']:
        if c['goal']=='ShelfSample':
            sample[c['stage']]+=c['count']
    goods=sum(l['units'] for s in diag['shops'] for l in s['shelves'])
    operations.append(dict(run=key,road=road,stockSamples=sample['Stock'],emptySamples=sample['Empty'],
        remainingOnShelf=goods,consumed=dict(counts)))
table('checks.csv',receipts)
table('owners.csv',owners)
table('slices.csv',samples)
table('timings.csv',timings)
table('requests.csv',requests)
table('service.csv',operations)
# Готовый архив E6.4 нужен только для дополнительной побайтовой проверки.
if len(sys.argv)>2 and not follow:
    control=Path(sys.argv[2])
    same={}
    for name in ('scenario.json','commands.jsonl','events.jsonl','ledger.jsonl'):
        same[name]=sha(root/'replay8/run'/name)
        assert same[name]==sha(control/name)
    save(data/'historical.json',dict(same=same,original='E6.4 C42',ticks=6000))
charges={p.parent.name:read(p)['ticks'] for p in sorted(root.glob('*/cost.json'))}
for i,path in enumerate(sorted((root/'lab').glob('*/runs/*/*/summary.json')),start=1):
    charges['lab'+str(i)]=read(path)['tick']
if follow:
    charges.update({'final-'+p.parent.name:read(p)['ticks'] for p in (root/'second').glob('*/cost.json')
                    if p.parent.name[0] in 'CD'})
assert max(charges.values())<=7000 and sum(charges.values())<=120000
save(data/'budget.json',dict(total=sum(charges.values()),charges=charges))
print('Тики',sum(charges.values()),'оплаченные и закрытые чеки',len(receipts))

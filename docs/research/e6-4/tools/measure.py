"""Сверка итогов с проводками и журналами Core. Метрики отраслей общие с лабораторией."""
from collections import Counter, defaultdict
from pathlib import Path
from statistics import median
import csv
import hashlib
import json
import sys
from run import DOC, PLAN, read, save

sys.path.insert(0,'scripts')
from research_city_report import report
from research_run_detail import SALES
from research_catalog import INDUSTRIES

OUT = DOC/'data'


def table(name, rows):
    with (OUT/name).open('w', encoding='utf-8', newline='') as f:
        out=csv.DictWriter(f, fieldnames=list(rows[0]), lineterminator='\n')
        out.writeheader()
        for row in rows:
            out.writerow({k:json.dumps(v,ensure_ascii=False,sort_keys=True,separators=(',',':')) if isinstance(v,dict) else v
                          for k,v in row.items()})


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def series(root):
    totals, sectors, metadata, markets, items, stamps=[],[],{},[],[],[]
    for seed in PLAN['seeds']:
        for arm in PLAN['arms']:
            key=arm+str(seed)
            run=root/key/'run'
            def rows(name):
                return (json.loads(line) for line in (run/(name+'.jsonl')).open())
            def get(name):
                return read(run/(name+'.json'))
            stats=report(run)['sectors']
            diag, world, settings=get('economy-diagnostics'),get('final-state'),get('resolved-settings')
            scenario, opening, cost=get('scenario'), get('opening'), read(run.parent/'cost.json')
            progress, summary=get('run-progress'),get('summary')
            assert summary['status']=='succeeded' and summary['tick']==PLAN['horizon']==progress['tick']==stats['tick']
            assert diag['observedTicks']==diag['tick'] and not diag['market']['omitted'] and not stats['otherSales']
            assert len(settings['controllers'])==8 and all(c['kind']=='entrepreneur-v2-recovery-6311' for c in settings['controllers'])
            assert all(c['state']['settings']['cashReserveMinor']==6000 for c in settings['controllers'])
            assert all(0<=x['reserved']<=x['quantity'] for i in world['inventories'] for x in i['stock'])
            assert sum(a['balanceMinor'] for a in world['accounts'])==world['initialMoneyMinor']+world['externalMoneyInMinor']-world['externalMoneyOutMinor']
            assert all(c['city']['error']==0 for c in diag['community'])
            account={p['accountId']['value']:p['id']['value'] for p in world['participants']}
            paid=Counter()
            for e in rows('ledger'):
                if e['creditAccount']['value'] in account and e['reason'].split(':')[0] in SALES:
                    paid[e['reason']]+=e['amountMinor']
            def total(k):
                return sum(s[k] for s in stats['rows'])
            assert total('salesMinor')==sum(paid.values()),(key,total('salesMinor'),paid)
            assert total('cashSupportMinor')==sum(a['grantCashMinor'] for a in opening['people'])
            assert len(stats['rows'])==8
            for s in stats['rows']:
                sectors.append(dict(run=key, **s))
            signals=defaultdict(Counter)
            for x in diag['market']['counts']:
                signals[x['goal'],x['item']][x['stage']]+=x['count']
            for (goal,item),counts in sorted(signals.items()):
                markets.append(dict(run=key,goal=goal,item=item,counts=dict(counts)))
            commands=Counter(x['command']['action']['kind'] for x in rows('commands'))
            events=Counter()
            on_shelf=Counter()
            food_units=0
            by_item=defaultdict(Counter)
            for e in rows('events'):
                k=e['type']
                events[k]+=1
                if k=='ShelfChanged':
                    on_shelf[e['itemId']]+=1
                if k in ('ResidentPurchase','MunicipalFood') and e['itemId'] in ('bread','cheese','cream','curd','pastry'):
                    food_units+=e['quantity']
                if k in ('ProductionCompleted','CapitalSaleSettled','ResidentPurchase','ImportPurchased','ShopPurchase','GoodsCollected','MunicipalFood','ProvincialOutputPurchased'):
                    by_item[e['itemId']][k]+=e['quantity']
                    by_item[e['itemId']][k+'Minor']+=e['amountMinor']
            for item,counts in sorted(by_item.items()):
                items.append(dict(run=key,item=item,counts=dict(counts)))
            city=diag['community'][-1]['city']
            food_need=food_units+sum(city['data']['unmet'][:3])+sum(city['data']['demand'][:3])
            assert sum(city['data']['wallet'])+city['data']['expired']+city['paid']==city['funded']
            cap=sorted(o['capitalMinor'] for o in stats['owners'])
            idle=Counter()
            for r in stats['rows']:
                idle.update(r['idle'])
            assert sum(idle.values())+total('advanced')==total('lineTicks')
            shops=diag['shops']
            receipts=Counter()
            for s in stats['rows']:
                receipts.update(s['channels'])
            assert sum(receipts.values())==sum(paid.values())
            totals.append(dict(run=key,open=opening['unique'],built=total('plants'),staffed=total('active'),jobs=total('jobs'),
                output=total('units'),sales=total('salesMinor'),external=receipts['capitalSales'],local=receipts['local'],
                residents=receipts['residents'],municipal=receipts['municipal'],imports=total('importMinor'),
                operating=total('operatingMinor'),investment=total('investmentMinor'),capital=sum(cap),median=median(cap),
                cash=total('cashSupportMinor'),goods=total('goodsSupportMinor'),lessSupport=total('lessSupportMinor'),
                topTwoPct=round(sum(cap[-2:])*100/sum(cap),2),mechanized=total('machineUnits'),
                utilizationPct=round(total('advanced')*100/total('lineTicks'),2),noInputPct=round(idle['NoInputs']*100/total('lineTicks'),2),
                lineTicks=total('lineTicks'),idle=dict(idle),shops=len(shops),configured=sum(bool(s['shelves']) for s in shops),
                stocked=sum(any(l['units'] for l in s['shelves']) for s in shops),opened=events['ShelfChanged'],
                setShelf=commands['SetShelf'],publish=commands['PublishNeed'],buy=commands['BuyGoods'],collected=events['GoodsCollected'],
                shelves=dict(on_shelf),foodConsumed=food_units,foodRequested=food_need,
                importOrders=commands['BuyImport'],importPaid=events['ImportPurchased'],changedNeeds=events['DemandChanged'],
                population=city['residents'],treasury=city['treasury'],funded=city['funded'],spend=city['paid'],expired=city['data']['expired'],
                speed=round(progress['ticksPerSecond'],2),activeSeconds=round(progress['activeSeconds'],3),cpu=round(progress['cpuSeconds'],2),
                rssMiB=round(cost['peakKiB']/1024,1),allocatedMiB=round(progress['allocatedBytes']/2**20,1),commands=sum(commands.values()),
                rejects=summary['controllerRejections'],recovery=round(progress['checkpointSeconds'],3),export=round(progress['exportSeconds'],3)))
            hashes={name:sha(run/name) for name in ['scenario.json','economy-profile.json','commands.jsonl','events.jsonl','ledger.jsonl','opening.json','performance.jsonl']}
            metadata[key]=dict(cost,hashes=hashes,state=summary['stateHash'],controller=summary['controllerStateHash'],
                               roster=[x['industryId'] for x in opening['people']])
            if arm=='B':
                for f in ('commands.jsonl','events.jsonl','ledger.jsonl','opening.json'):
                    assert hashes[f]==metadata['A'+str(seed)]['hashes'][f],f
            if arm=='D':
                assert all(x['firstOutput'] and x['firstPaid'] for x in stats['rows'])
                for entry in INDUSTRIES:
                    sector=entry['industryId']
                    a=next(x for x in opening['people'] if x['industryId']==sector)
                    r=next(r for r in scenario['recipes'] if r['id']==entry['recipeId'])
                    level=next(t for t in scenario['buildingTypes'] if t['id']==sector)['levels'][0]
                    assert level['level']==1 and r['id'] in [level['recipeId'], *level['additionalRecipeIds']]
                    parts={i['itemId']:i['quantity'] for i in r['inputs']}
                    supplied=Counter()
                    for e in rows('events'):
                        if e['type']=='ProvincialSupplyDelivered' and e['actorId']['value']==a['actorId']:
                            supplied[e['itemId']]+=e['quantity']
                    stamps.append(dict(run=key,industry=sector,actor=a['actorId'],recipe=r['id'],inputs=parts,
                        output=r['outputItem'],units=r['outputQuantity'],staff=r['minimumStaff'],full=r['requiredStaff'],
                        materials={v['itemId']:v['quantity'] for v in level['materials']},received=dict(supplied),
                        cost=a['decision']['batchCost'],value=a['decision']['batchValue'],distance=a['decision'].get('distance'),
                        cash=a['grantCashMinor'],goods=a['grantGoodsMinor']))
    for name,records in [('worlds',totals),('sectors',sectors),('decisions',markets),('items',items),('chains',stamps)]:
        table(name+'.csv',records)
    save(OUT/'runs.json',metadata)


if __name__=='__main__':
    series(Path(sys.argv[1]))

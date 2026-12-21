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


FOLLOW = '--followup' in sys.argv
OUT = DOC/'data'/('final' if FOLLOW else '')
OUT.mkdir(exist_ok=True)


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
    totals, sectors, metadata, markets, items=[],[],{},[],[]
    pairs, actors, traders, history, demand, snapshots=[],[],[],[],[],[]
    for seed in (PLAN['seeds'][:2] if FOLLOW else PLAN['seeds']):
        for arm in ('ABCD' if FOLLOW else PLAN['arms']):
            key=arm+str(seed)
            if arm=='F' and seed!=42: continue
            folder=root/'second' if FOLLOW and arm in 'CD' else root
            run=folder/key/'run'
            if not (run/'summary.json').exists() and '--partial' in sys.argv: continue
            print(key,flush=True)
            def rows(name):
                return (json.loads(line) for line in (run/(name+'.jsonl')).open())
            def get(name):
                return read(run/(name+'.json'))
            result=report(run)
            stats=result['sectors']
            snap=result['trading']
            snapshots.append(dict(run=key,**snap))
            diag, world, settings=get('economy-diagnostics'),get('final-state'),get('resolved-settings')
            scenario, opening, cost=get('scenario'), get('opening'), read(run.parent/'cost.json')
            progress, summary=get('run-progress'),get('summary')
            assert summary['status']=='succeeded' and summary['tick']==PLAN['horizon']==progress['tick']==stats['tick']
            assert diag['observedTicks']==diag['tick'] and not diag['market']['omitted'] and not stats['otherSales']
            expected='entrepreneur-v2-recovery-6311' if arm in 'AB' else 'entrepreneur-v5-adaptive-65'
            assert len(settings['controllers'])==PLAN['players'] and all(c['kind']==expected for c in settings['controllers'])
            assert all(c['state']['settings']['cashReserveMinor']==6000 for c in settings['controllers'])
            assert all(0<=x['reserved']<=x['quantity'] for i in world['inventories'] for x in i['stock'])
            assert sum(a['balanceMinor'] for a in world['accounts'])==world['initialMoneyMinor']+world['externalMoneyInMinor']-world['externalMoneyOutMinor']
            assert all(c['city']['error']==0 for c in diag['community'])
            account={p['accountId']['value']:p['id']['value'] for p in world['participants']}
            paid=Counter()
            finances=defaultdict(Counter)
            payments=defaultdict(Counter)
            for e in rows('ledger'):
                for side in ['debitAccount','creditAccount']:
                    if a:=account.get(e[side]['value']):
                        payments[a][('in.' if side=='creditAccount' else 'out.')+e['reason']]+=e['amountMinor']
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
            assert commands['SetSupplyPolicy']==0
            events=Counter()
            on_shelf=Counter()
            food_units=0
            by_item=defaultdict(Counter)
            active=set()
            for e in rows('events'):
                k=e['type']
                events[k]+=1
                if e.get('actorId'):
                    a=e['actorId']['value']
                    if k=='DemandFunded':
                        assert a not in active
                        active.add(a)
                    if k in ('DemandExpired','DemandCancelled','DemandPurchased'):
                        active.remove(a)
                    if k in ('ShopPurchase','ShopRevenue','ResidentPurchase','ImportPurchased','CapitalSaleSettled'):
                        finances[a][k]+=e['amountMinor']
                    if k=='ProductionCompleted':
                        finances[a]['output']+=e['quantity']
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
            stats_trade=stats['receipts']
            price={p['itemId']:p['unitPriceMinor'] for p in scenario['economy']['productionContent']['imports']}
            for row in stats_trade['links']:
                assert row['seller']!=row['buyer'] and row['collected']<=row['units']
                pairs.append(dict(run=key,**row,listPriceImport=price.get(row['item'])))
            assert sum(r['minor'] for r in stats_trade['links'])==receipts['local']==snap['turnover']
            assert snap['purchases']==events['ShopPurchase'] and snap['imports']==total('importMinor')
            assert snap['collected']==sum(r['collected'] for r in stats_trade['links'])
            assert snap['exports']==receipts['capitalSales']
            assert not any(commands[k] for k in ('SetRoadWork','AcceptRoadOrder','StartRoadCell'))
            assert snap['funded']==snap['expired']+snap['cancelled']+events['DemandPurchased']+len(active)
            free={account[a['id']['value']]:a['availableMinor'] for a in world['accounts'] if a['id']['value'] in account}
            rich=[o['actor'] for o in sorted(stats['owners'],key=lambda x:x['capitalMinor'])[-2:]]
            for person in stats['owners']:
                a=person['actor']
                units=[x for x in diag['units'] if x['kind']=='workshop' and x['actor']==a]
                actors.append(dict(run=key,**person,free=free[a],output=finances[a]['output'],
                    worked=sum(x['advancedTicks'] for x in units),noInput=sum(x['ticksByReason'].get('NoInputs',0) for x in units),
                    sales=finances[a]['ShopRevenue'],purchases=finances[a]['ShopPurchase'],export=finances[a]['CapitalSaleSettled'],
                    residents=finances[a]['ResidentPurchase'],ledger=dict(payments[a])))
            counts=Counter()
            for row in diag['market']['traders']:
                counts.update(row['stats'])
                traders.append(dict(run=key,actor=row['actor'],style=row['style'],**row['stats']))
                for trial in row['history']:
                    history.append(dict(run=key,actor=row['actor'],**trial))
            for i,label in enumerate(['bread','dairy','pastry','furniture','electronics']):
                demand.append(dict(run=key,category=label,unmet=city['data']['unmet'][i],left=city['data']['demand'][i],
                    paid=city['data']['spend'][i],wallet=city['data']['wallet'][i]))
            def phase(name):
                return round(progress['phases'][name]['milliseconds']/progress['tick'],4)
            assert counts['success']==snap['success'] and counts['completed']==snap['completed']
            totals.append(dict(run=key,upgrades=events['BuildingUpgraded'],placed=events['EquipmentPlaced'],free=sum(free.values()),bottom8=sum(cap[:-2]),
                operating8=sum(o['operatingMinor'] for o in stats['owners'] if o['actor'] not in rich),
                pairs=stats_trade['pairs'],repeat=sum(x['purchases']>1 for x in stats_trade['links']),
                buyers=stats_trade['buyers'],sellers=stats_trade['sellers'],orders=snap['purchases'],sold=snap['units'],handed=snap['collected'],
                between=sum(x['purchases'] for x in stats_trade['links'] if x['source']!=x['destination']),
                interUnits=sum(x['units'] for x in stats_trade['links'] if x['source']!=x['destination']),
                interMinor=sum(x['minor'] for x in stats_trade['links'] if x['source']!=x['destination']),
                openOffers=stats_trade['offers'],fundedPaid=events['DemandPurchased'],
                noInput=idle['NoInputs'],startTrial=snap['started'],endTrial=snap['completed'],success=snap['success'],effect=snap['result'],
                policyMs=phase('policy'),observationMs=phase('observations'),coreMs=phase('core-step'),
                checkpoint=(run/'world-checkpoints/t6000.checkpoint.json').stat().st_size,
                diagnostics=(run/'economy-diagnostics.json').stat().st_size,samples=(run/'economy-samples.jsonl').stat().st_size,open=opening['unique'],built=total('plants'),staffed=total('active'),jobs=total('jobs'),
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
    for seed in PLAN['seeds']:
        compare=[metadata[a+str(seed)] for a in 'BCD' if a+str(seed) in metadata]
        if compare:
            assert len({c['hashes']['scenario.json'] for c in compare})==1
    for name,records in [('worlds',totals),('sectors',sectors),('decisions',markets),('items',items),
                         ('actors',actors),('pairs',pairs),('traders',traders),('batches',history),('demand',demand),('snapshots',snapshots)]:
        if records:
            table(name+'.csv',records)
    save(OUT/'runs.json',metadata)


if __name__=='__main__':
    series(Path(sys.argv[1]))

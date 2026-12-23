"""Матрица E6.7.5. Разбор вне измерения времени Runner. Суммы в сотых монеты."""
from collections import Counter, defaultdict
from pathlib import Path
import json
import sys
from verify import table,read,DOC

sys.path.insert(0,str(DOC.parents[2]/'scripts'))
from research_consumer import TradeReceipts,ident
from research_households import describe,ratio


def cases():
    for version in (12,13):
        for seed in (42,100,101):
            yield f'market-{version}-fast-{seed}'
    yield 'market-13-fast-42-110'
    yield 'market-13-fast-42-v7'


def cost_rows(settings):
    world=settings['economy']['world']
    rules=world['rules']
    industry=rules['industry']
    nominal=settings['controllers'][0]['state']['settings']['baseWageMinor']
    cycle=rules['workshops']['cyclePercent']
    rate=(nominal*10000+cycle//2)//cycle
    markup=industry['logisticsPercent']
    prices={i['id']:i['basePriceMinor'] for i in world['items']}
    imports={i['itemId']:i['unitPriceMinor'] for i in rules['productionContent']['imports']}
    basket={g['item'] for g in industry['city']['consumer']['basket']}
    for r in world['recipes']:
        item=r['outputItem']
        if r['id'].endswith(('_v2','_v3')):
            continue
        wage=(r['fullStaffTicks']*r['requiredStaff']*rate+99)//100
        cost=sum(i['quantity']*prices[i['itemId']] for i in r['inputs'])
        energy=r['energyPerBatchMinor']
        qty=r['outputQuantity']
        unit=round((wage+cost+energy)/qty,2)
        terminal=imports[item]
        door=(terminal*(100+markup)+99)//100 if item in basket else None
        yield dict(recipe=r['id'],output=item,units=qty,base=prices[item],terminal=terminal,
                   inputs='+'.join(f"{i['quantity']} {i['itemId']}" for i in r['inputs']),inputBase=cost,
                   staff=r['requiredStaff'],ticks=r['fullStaffTicks'],rate100=rate,wage=wage,energy=energy,
                   unitCost=unit,door=door,netMarginAtDoor=round(door*.95-unit,2) if door else None)


def measure(path):
    d=read(path/'economy-diagnostics.json')
    settings=read(path/'resolved-settings.json')
    state=read(path/'final-state.json')
    with (path/'economy-samples.jsonl').open() as f:
        first=json.loads(next(f))
        for line in f:
            last=json.loads(line)
    assert first['tick']==0 and last['tick']==d['tick']==state['tick']
    receipts=TradeReceipts(state)
    sellers={a['id']:ident(a['seller']) for a in state['marketAllocations']}
    cash=Counter()
    for line in (path/'events.jsonl').open():
        e=json.loads(line)
        actor=sellers.get(e['entityId']) if e['type']=='PurchaseCollected' else ident(e['actorId'])
        receipts.observe(e,actor)
        if e['type'] in ('ConsumerImport','ResidentPurchase'):
            cash[e['type']]+=e['amountMinor']
    model=describe(settings,last,d,receipts=receipts,initial=first)
    c=d['community'][-1]['city']
    row=model['income']
    f=model['flows']
    people=model['businesses']
    assert cash['ConsumerImport']==row['imports']==f['consumerImports']
    assert cash['ResidentPurchase']==row['local']==f['localResidents']==sum(p['residents'] for p in people)
    assert row['net']==row['spent']+last['wagesSinkMinor']
    assert f['error']==0 and f['initial']+f['netExternal']==f['money']==sum(a['balanceMinor'] for a in state['accounts'])
    assert f['treasuryReceipts']-f['treasuryOutlays']==c['treasury']-first['treasuryBalanceMinor']
    assert f['exports']==sum(p['capitalSales'] for p in people) and f['businessImports']==sum(p['imports'] for p in people)
    assert f['npcTurnover']==sum(p['npc'] for p in people)
    goods=model.get('consumerMarket')
    if goods:
        assert sum(g['paidMinor'] for g in goods)==row['spent']
        assert all(g['localUnits']+g['importUnits']+g['unmet']==g['demand'] for g in goods)
    else:
        goods=[dict(item=g['item'],localUnits=g['units'],localDeals=g['purchases'],localMinor=g['cost'],
                    importUnits=0,importDeals=0,importMinor=0,paidMinor=g['cost'],meanLocal=g['paidMean'],
                    sellers=len(receipts.sellers[g['item']])) for g in model['items']]
    for g in goods:
        g['stocked']=next(t['stocked'] for t in model['items'] if t['item']==g['item'])
    extra={k:sum(g[k] for g in goods) for k in ('demand','demandMinor','noMoney','noStock','tooDear','noLocalStock','localTooDear',
           'localUnits','localDeals','importUnits','importDeals') if k in goods[0]}
    combines=('initialCapital','capital','change','cash','lineTicks','advancedTicks','batches','outputUnits','starvedTicks',
              'productSalesMinor','storeTransfers','routeUnloads','storeUnits','freeShopUnits','built','upgraded','outfitted',
              'equipmentUpgrades','investmentMinor','processingEstimate')
    def aggregate(group):
        result={k:sum(p[k] for p in group) if all(p[k] is not None for p in group) else None for k in combines}
        return dict(**result,busy=ratio(result['advancedTicks'],result['lineTicks']),actors=len(group),
                    active=sum(p['productSalesMinor']>0 for p in group),sellers=sum(p['residents']>0 for p in group))
    grouped=defaultdict(list)
    for p in people:
        grouped[p['sector']].append(p)
    sectors=[dict(sector=k,**aggregate(g),**{n:sum(p[n] for p in g) for n in ('residents','npc','capitalSales','imports')}) for k,g in grouped.items()]
    result=dict(tick=d['tick'],seed=settings['seed'],initialPopulation=first['population'],**row,**extra,**f,**aggregate(people),
                taxes=c['tax'],treasury=c['treasury'],treasuryStart=first['treasuryBalanceMinor'],
                variety=sum(g['paidMinor']>0 for g in goods),cheese=next(g['paidMinor'] for g in goods if g['item']=='cheese'))
    return dict(economy=[result],goods=goods,owners=people,sectors=sectors,categories=model['categories'],sales=model['receipts'])


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    all_rows=defaultdict(list)
    for case in sys.argv[2:] or cases():
        path=root/case/'run'
        for name,rows in measure(path).items():
            all_rows[name].extend(dict(run=case,**row) for row in rows)
        print(case,all_rows['economy'][-1]['spentShare'],all_rows['economy'][-1]['processingEstimate'],flush=True)
    if not sys.argv[2:]:
        for name,rows in all_rows.items():
            table(name+'.csv',rows)
        table('costs.csv',list(cost_rows(read(root/'market-13-fast-42/run/resolved-settings.json'))))

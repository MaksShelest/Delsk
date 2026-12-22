"""Аудит расчётов, товарных потоков и парных назначений. Читает журналы, симуляцию не запускает."""
from collections import defaultdict, Counter
from pathlib import Path
import json
import sys
from city import DOC,run
from measure_enterprise import diagnose,TYPES
from measure import inspect,table,read,sha
from research_windows import snapshot_detail
from research_households import describe,ITEMS

DATA=DOC/'data'
BASE={'ShopPurchase','CapitalSettlement','ResidentPurchase','ProvincialOutputPurchase','DeliveryPayment','PickupPayment'}
ADDED={'MunicipalFood','RoadOrderReward','ServicePayment','RoadRevenue'}


def audit(folder,out):
    key=folder.name
    path=folder/'run'
    cfg=read(path/'resolved-settings.json')
    scenario=read(path/'scenario.json')
    rules=scenario['economy']
    new=key[0] in 'CD'
    speed=(rules['movement'].get('movementPercent') or 100)/100
    assert speed==run.PLAN['movement'][key[0]] and bool(rules['industry'].get('city'))==new
    assert rules['industry']['salesTax']==(0 if new else 3)
    assert all(x['cashMinor']==30000 for x in scenario['participants'])
    w=read(path/'final-state.json')
    d=read(path/'economy-diagnostics.json')
    actors={x['accountId']['value']:x['id']['value'] for x in w['participants']}
    balances={x['id']['value']:0 for x in w['accounts']}
    wage,treasury=[next(x['id']['value'] for x in w['accounts'] if x['kind']==kind) for kind in ('WagesSink','Treasury')]
    for account in actors:balances[account]=30000
    balances[treasury]=scenario['startingTreasuryMinor']
    taxable,tax=Counter(),Counter()
    channels=defaultdict(Counter)
    gross=withheld=0
    with (path/'ledger.jsonl').open() as stream:
        for x in map(json.loads,stream):
            k=x['reason'].split(':')[0]
            debit,credit=x['debitAccount']['value'],x['creditAccount']['value']
            n=x['amountMinor']
            assert n>0 and debit!=credit
            if debit:
                balances[debit]-=n
                assert balances[debit]>=0
            if credit:balances[credit]+=n
            if credit==wage:gross+=n
            if credit in actors and (k in BASE or new and k in ADDED):
                actor=actors[credit]
                taxable[actor]+=n
                channels[actor][k]+=n
            if k in ('EnterpriseIncomeTax','SalesTax'):
                assert credit==treasury and new==(k=='EnterpriseIncomeTax')
                tax[actors[debit]]+=n
            if k=='ResidentIncomeTax':
                assert new and debit==wage and credit==treasury
                withheld+=n
    assert all(x['balanceMinor']==balances[x['id']['value']] for x in w['accounts'])
    assert withheld==(gross//20 if new else 0)
    assert all(tax[i]==v*(5 if new else 3)//100 for i,v in taxable.items())
    t=d['community'][-1]['city']
    model=describe(cfg,{},d,speed=speed)
    assert t['tax']==tax.total()+withheld and gross==t['income'] and balances[wage]==gross-withheld-t['paid']
    if new:assert t['funded']==(gross-withheld)*65//100
    flow=snapshot_detail(d,scenario['startingTreasuryMinor'])['treasury']
    assert flow['residual']==0
    out['municipal'].append(dict(run=key,**flow,enterprise=tax.total(),withheld=withheld,closing=t['treasury'],
                                 **model['taxBySource']))
    bought,spent,transactions=Counter(),Counter(),Counter()
    production=Counter()
    listed=Counter()
    with (path/'events.jsonl').open() as stream:
        for e in map(json.loads,stream):
            item=e['itemId']
            if e['type']=='ResidentPurchase':
                bought[item]+=e['quantity']
                spent[item]+=e['amountMinor']
                transactions[item]+=1
            if e['type']=='ProductionCompleted':production[item]+=e['quantity']
            if e['type']=='ShelfChanged' and e['reasonCode']=='Open':listed[item]+=1
    assert spent.total()==t['paid']
    a=t['data'].get('living')
    food=sum(bought[k] for k in ITEMS[:5])
    if a:
        assert all((bought[k],spent[k],transactions[k])==(a['units'][i],a['cost'][i],a['purchases'][i])
                   for i,k in enumerate(ITEMS))
        assert t['paid']+a['reserve']+a['savings']+sum(t['data']['wallet'])==gross-withheld
        covered=sum(a['covered'][:3])+sum(a['public'][:3])
        required=a['foodNeed']
        assert covered+sum(t['data']['unmet'][:3])+sum(t['data']['demand'][:3])==required
        out['groups'].extend(dict(run=key,**r) for r in model['categories'])
        out['offers'].extend(dict(run=key,**r) for r in model['items'])
        out['price'].append(dict(run=key,**model['competition'],pairs=a['pairs'],dear=a['dear']))
    else:
        covered=out['worlds'][-1]['food']
        required=out['worlds'][-1]['requested']
    out['consumption'].append(dict(run=key,**model['income'],units=bought.total(),transactions=transactions.total(),
        variety=len(bought),food=food,covered=covered,required=required,coverage=100*covered/required,
        substituted=sum(a['substituted']) if a else 0,cheese=spent['cheese'],cheesePct=100*spent['cheese']/max(1,t['paid']),
        breadProduced=production['bread'],breadOpened=listed['bread'],bread=bought['bread'],cheeseUnits=bought['cheese'],
        goods=dict(bought),cost=dict(spent)))
    haul=d['ownerHaul']
    cycles=[r for r in d['routeCycles'] if r['status']=='completed']
    z=Counter()
    sector=defaultdict(Counter)
    roster=run.PLAN['roster']
    for i,name in enumerate(roster,1):
        m=sector[name]
        m.update(channels[i])
        m['tax']+=tax[i]
        m['routes']+=sum(r['owner']==i for r in d['routes'])
        m['cycles']+=sum(c['actor']==i for c in cycles)
        m['driver']+=sum(c['wages'] for c in cycles if c['actor']==i)
    prices={x['id']:x['basePriceMinor'] for x in scenario['items']}
    for window in d['industrial']['windows']:
        for row in window['production'].values():
            m=sector[roster[row['actor']-1]]
            m['inputValue']+=sum(v['consumed']*prices[k] for k,v in row['inputs'].items())
            m['missingMaterialTicks']+=sum(v['missingTicks'] for v in row['inputs'].values())
        living=window['living']
        z.update({k:v for k,v in living.items() if type(v) is int})
        for actor,r in window['actors'].items():
            m=sector[roster[int(actor)-1]]
            for k in ('payrollMinor','energyMinor','ownerTravelTicks','equipmentTicks','equipmentWorkTicks',
                      'manualUnits','ownerIdleTicks','ownerHarvestTicks','ownerHandlingTicks'):
                m[k]+=r[k]
    for r in out['sectors'][-8:]:
        m=sector[r['id']]
        r.update({k:m[k] for k in ('tax','routes','cycles','driver','ShopPurchase','ResidentPurchase','DeliveryPayment',
            'CapitalSettlement','MunicipalFood','payrollMinor','energyMinor','ownerTravelTicks','equipmentTicks',
            'equipmentWorkTicks','manualUnits','ownerIdleTicks','ownerHarvestTicks','ownerHandlingTicks','inputValue','missingMaterialTicks')})
    out['transport'].append(dict(run=key,speed=speed,routes=len(d['routes']),cycles=len(cycles),
        delivered=sum(r['delivered'] for r in cycles),cycleTicks=sum(r['end']-r['start']+1 for r in cycles),
        drivers=sum(r['wages'] for r in cycles),automaticActors=sorted(set(r['actor'] for r in cycles)),
        routeNames=sorted(set(r['plan']['name'].split()[0] for r in d['routes'])),
        **{k:haul[k] for k in ('moves','trips','distance','empty','work','potential','volume','capacity','combined','backhauls','noPath')},
        **{k:z[k] for k in ('deliveryTicks','fulfilled','volumeTicks','capacityTicks','comparablePurchases','localSavingMinor','importStockoutTicks')}))


def main(root,keys):
    out,runs,builds=defaultdict(list),{},{}
    for key in keys:
        folder=root/key
        meta=inspect(folder,out,kind=TYPES['V8'],participants=out['participants'])
        assert meta['roster']==run.PLAN['roster'] and meta['seed']==int(key[1:])
        assert meta['profile']=='real-economy-v1-'+('12' if key[0] in 'CD' else '11')
        dlls=read(folder/'cost.json')['dlls']
        label='control' if key[0] in 'AB' else 'city'
        assert builds.setdefault(label,dlls)==dlls
        meta['build']=label
        runs[key]=meta
        diagnose(folder,out)
        audit(folder,out)
        assert meta['inputs']['controllers']==runs[keys[0]]['inputs']['controllers']
        cfg=read(folder/'game.json')
        assert cfg.pop('movementSpeedMultiplier')==run.PLAN['movement'][key[0]]
        base=read(root/('A'+key[1:])/'game.json')
        base.pop('movementSpeedMultiplier')
        assert cfg==base
    for name in ('worlds','sectors','consumption','price','municipal','transport','offers','groups',
                 'commerce','logistics','performance','participants'):
        if out[name]:table(DATA/(name+'.csv'),out[name])
    run.save(DATA/'runs.json',dict(builds=builds,worlds=runs))


if __name__=='__main__':
    root=Path(sys.argv[1])
    main(root,sys.argv[2:] or [a+str(s) for s in run.PLAN['seeds'] for a in ('AD' if s==120011 else 'ABCD')])

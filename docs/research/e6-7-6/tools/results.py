"""Матрица E6.7.6. Сверка итогов с чеками, профилем, балансами и оценкой предприятия."""
from collections import Counter, defaultdict
from pathlib import Path
import csv
import json
import sys

DOC=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(DOC.parents[2]/'scripts'))
from research_consumer import TradeReceipts,ident
from research_households import describe
from research_windows import treasury
from research_operating import operating_rows


def read(path):
    return json.loads(path.read_bytes())


def table(name,rows):
    if not rows:
        return
    with (DOC/'data'/f'{name}.csv').open('w',newline='') as f:
        out=csv.DictWriter(f,fieldnames=list(dict.fromkeys(k for r in rows for k in r)),lineterminator='\n')
        out.writeheader()
        for row in rows:
            out.writerow({k:json.dumps(v,ensure_ascii=False,separators=(',',':')) if isinstance(v,(dict,list)) else v
                          for k,v in row.items()})


def pct(n,d):
    return round(100*n/d,4) if d else None


def goods_balance(state):
    stock=Counter()
    for store in state['inventories']:
        for row in store['stock']:
            assert 0<=row['reserved']<=row['quantity']
            stock[row['itemId']]+=row['quantity']
    for g in state['flows']:
        inputs=sum(g.get(k,0) for k in ('initial','imported','provincialSupplied','harvested','produced','constructionRecovered'))
        used=sum(g.get(k,0) for k in ('recipeInput','finalUse','exported','constructionInput','lost'))
        assert inputs-used==stock.pop(g['itemId'],0),g
    assert not stock


def measure(path):
    d=read(path/'economy-diagnostics.json')
    settings=read(path/'resolved-settings.json')
    state=read(path/'final-state.json')
    with (path/'economy-samples.jsonl').open() as f:
        first=json.loads(next(f))
        for line in f:
            last=json.loads(line)
    assert first['tick']==0 and last['tick']==d['tick']==state['tick']==6000
    assert len(settings['controllers'])==10
    for a in settings['controllers']:
        policy=a['state']['settings']
        assert policy['decisionIntervalTicks']==5 and policy['cashReserveMinor']==6000
    assert [r['industryId'] for r in settings['startingSpecializationRoster']]==read(DOC/'plans/A.json')['opening']['frozen']
    goods_balance(state)
    receipts=TradeReceipts(state)
    sellers={a['id']:ident(a['seller']) for a in state['marketAllocations']}
    cash=Counter()
    with (path/'events.jsonl').open() as f:
        for line in f:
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
    goods=model['consumerMarket']
    assert sum(g['paidMinor'] for g in goods)==row['spent']
    assert all(g['localUnits']+g['importUnits']+g['unmet']+g['pending']==g['demand'] for g in goods)
    audit=model['audit']
    assert sum(r['local'] for r in audit['orders'])<=sum(g['localUnits'] for g in goods)
    assert sum(r['pending'] for r in audit['orders'])==sum(g['pending'] for g in goods)
    assert audit['exchange']['turnover']==f['npcTurnover']
    assert sum(r['units'] for r in audit['chains'])==sum(p['outputUnits'] for p in people)
    assert sum(p['tax'] for p in people)==model['enterprisePaid']
    assert sum(p['support'] for p in people)==f['provincial']
    assert all(r['seller']!=r['buyer'] for r in audit['links'])
    operating=defaultdict(Counter)
    for r in operating_rows(d['industrial']['windows'],d['payments'],receipts.units,settings):
        charge=sum(r[k] for k in ('inputsBase','suppliesBase','payroll','energy','freightExWages'))
        operating[r['actor']].update(processCost=charge,outputBase=r['productionBase'],soldBase=r['soldBase'])
    for p in people:
        p.update(operating[p['actor']])
        p['processingReturnPct']=pct(p['processingEstimate'],p['processCost']) if p['processingEstimate'] is not None else None
    return settings,d,model,first


def totals(people):
    fields='processCost outputBase soldBase change changeExSupport cashChangeExGrants inventory workInProgress support residents npc shop direct capitalSales imports tax taxRelief lineTicks advancedTicks starvedTicks batches outputUnits investmentMinor ownerTravelTicks ownerHandlingTicks equipmentWorkTicks machineUnits successfulTrials unsuccessfulTrials'
    counts={k:sum(p[k] for p in people) for k in fields.split()}
    for key in ('idleCauses','idleReasons'):
        counts[key]=dict(sum((Counter(p[key]) for p in people),Counter()))
    estimates=[p['processingEstimate'] for p in people]
    counts.update(processingEstimate=sum(estimates) if None not in estimates else None,
                  processingReturnPct=pct(sum(estimates),counts['processCost']) if None not in estimates else None,
                  validEstimates=sum(v is not None for v in estimates),
                  utilization=pct(counts['advancedTicks'],counts['lineTicks']),
                  shortage=pct(counts['starvedTicks'],counts['lineTicks']),
                  ownExpansion=sum(p['built']+p['upgraded']+p['outfitted']+p['equipmentUpgrades'] for p in people))
    return counts


def one(case,folder,tables):
    settings,d,model,first=measure(folder)
    _,arm,seed,*variant=case.split('-')
    assert settings['seed']==int(seed)
    assert settings['movementSpeedMultiplier']==(1.1 if '110' in variant else 1)
    assert settings['researchMode']==('scientific' if 'science' in variant else 'fast')
    for actor in settings['controllers']:
        assert actor['kind']==('entrepreneur-v9-market' if arm in 'CD' else 'entrepreneur-v8-enterprise')
        if arm in 'CD':
            forecast=actor['state']['memory']['forecast']['settings']
            assert forecast==dict(horizonPeriods=3,confidencePercent=55,capAtBase='cap' in variant)
    a=model['audit']
    people=model['businesses']
    row=model['income']
    def add(key,**values):
        tables[key].append(dict(run=case,**values))
    for k in ('orders','links'):
        for r in a[k]:
            add(k,**r)
    for k in ('consumerMarket','businesses'):
        for r in model[k]:
            add(k,**r)
    for sector in sorted(set(p['sector'] for p in people)):
        add('sectors',sector=sector,**totals([p for p in people if p['sector']==sector]))
    for r in a['chains']:
        if r['units']:
            add('production',**r)
    for r in model['receipts']:
        add('receipts',**r)
    counter=Counter()
    for r in d['market']['counts']:
        goal=r['goal']
        if goal.startswith('Decision.') or goal in ('Guard','Demand','Outlet','OpenShelf','BuyLocal'):
            counter[goal,r['stage']]+=r['count']
    for (goal,reason),count in sorted(counter.items()):
        total=sum(v for (k,_),v in counter.items() if k==goal)
        add('decisions',goal=goal,reason=reason,count=count,ofGoal=pct(count,total))
    samples={}
    for e in a['opportunities']:
        samples.setdefault((e['candidateAction'],e['rejectionReason']),e)
    for key,e in sorted(samples.items()):
        add('examples',**e)
    all_orders=Counter()
    for r in a['orders']:
        all_orders.update({k:v for k,v in r.items() if type(v)==int})
    goods=Counter()
    for r in model['consumerMarket']:
        goods.update({k:v for k,v in r.items() if type(v)==int})
    negotiators=read(folder/'negotiations.json')
    channels=Counter()
    for r in a['links']:
        for k in ('minor','deals','payments','units','vsTerminal','vsExport'):
            channels[r['channel']+k.capitalize()]+=r[k] or 0
    vendors=Counter()
    for p in d['market']['traders']:
        vendors.update(p['stats'])
    terms=model['settings']['policy']
    if arm in 'BD':
        rate=0 if 'tax0' in variant else 5 if 'tax5' in variant else 1
        windows=[0]*5 if 'now' in variant else [5,5,10,10,10] if 'short' in variant else [20,25,50,75,100]
        assert terms['businessTax']==rate
        assert [terms['consumer']['windows'][k] for k in ('staples','fresh','household','building','durable')]==windows
    haul=d['ownerHaul']
    add('haul',**{k:v for k,v in haul.items() if isinstance(v,int)})
    tax=Counter()
    for entry in d['payments']:
        if entry['to']=='Treasury' and 'Tax' in entry['reason']:
            tax[entry['reason']]+=entry['minor']
    assert sum(tax.values())==model['taxTotal']
    fiscal=list(treasury(d['payments'],d['community'],first['treasuryBalanceMinor']))
    assert not sum(abs(x['residual']) for x in fiscal)
    add('fiscal',**tax,**{k:sum(r[k] for r in fiscal)
        for k in ('tax','regularExTax','assets','support','otherIn','salary','social','provincial','otherOut',
                  'orders','net','structural','residual')})
    add('matrix',profile=settings['economy']['id'],seed=settings['seed'],tick=d['tick'],
        generation=settings['controllers'][0]['kind'],speed=settings['movementSpeedMultiplier'],mode=settings['researchMode'],
        rate=terms.get('businessTax',terms['enterpriseTax']),windows=terms['consumer'].get('windows'),
        cap=(settings['controllers'][0]['state']['memory'].get('forecast') or {}).get('settings',{}).get('capAtBase'),
        **model['flows'],**totals(people),**a['exchange'],**channels,
        consumption=goods['localUnits']+goods['importUnits'],localUnits=goods['localUnits'],importUnits=goods['importUnits'],
        localDeals=goods['localDeals'],demand=goods['demand'],unmet=goods['unmet'],pending=goods['pending'],
        localTypes=sum(g['localUnits']>0 for g in model['consumerMarket']),
        consumedTypes=sum(g['localUnits']+g['importUnits']>0 for g in model['consumerMarket']),
        importShare=pct(row['imports'],row['spent']),coverage=pct(goods['localUnits'],goods['demand']),
        grossIncome=row['gross'],incomeTax=row['withheld'],netIncome=row['net'],spent=row['spent'],
        savings=row['savings'],wallet=row['wallet'],reserve=row['reserve'],treasury=model['treasury'],taxTotal=model['taxTotal'],
        structural=sum(r['structural'] for r in fiscal),orders=all_orders['opened'],orderDemand=all_orders['demand'],
        payable=all_orders['payable'],lateLocal=all_orders['local'],latePaid=all_orders['localMinor'],
        closed=all_orders['closed'],partial=all_orders['partialLocal'],fullyLocal=all_orders['fullyLocal'],
        expired=all_orders['expired'],wait=all_orders['waitTicks'],orderImported=all_orders['imported'],
        negotiations=len(negotiators),accepted=sum(t['status']=='Accepted' for t in negotiators),
        negotiationOutcomes=dict(Counter(t.get('reason') or t['status'] for t in negotiators)),
        mixedBatches=sum(r['batches'] for r in a['chains'] if '+' in INPUTS[r['recipe']]),
        upgrades=len(d['industrial']['upgrades']),observedRecipes=len({r['recipe'] for r in a['chains'] if r['units']}),
        ownerTrips=d['ownerHaul']['trips'],combined=d['ownerHaul']['combined'],empty=d['ownerHaul']['emptyReturns'],
        trials=vendors['started'],restocks=vendors['restocked'],localBetter=vendors['localBetter'],compared=vendors['compared'],
        industryPairs=len({(r['source'],r['destination']) for r in a['links'] if r['source']!=r['destination']}),
        repeating=sum(v>=2 for v in sum((Counter({(r['seller'],r['buyer']):r['deals']}) for r in a['links']),Counter()).values()))
    print(case,goods['localUnits'],model['flows']['npcTurnover'],round(tables['matrix'][-1]['utilization'],1),flush=True)


def cases():
    for arm in 'ABCD':
        for seed in [42,100,101]:
            yield ('first' if arm in 'AB' else 'run')+f'-{arm}-{seed}'
    for name in ['tax0','tax5','now','short','cap','110','science']:
        yield 'run-D-42-'+name
    yield 'proto-D-42'
    yield 'proto-C-42'


with (DOC/'data/14/standard.csv').open() as f:
    INPUTS={r['recipe']:r['inputs'] for r in csv.DictReader(f)}


if __name__=='__main__':
    root=Path(sys.argv[1])
    tables=defaultdict(list)
    for case in cases():
        folder=root/case/'run'
        if '--partial' in sys.argv and not (folder/'summary.json').exists():
            continue
        one(case,folder,tables)
    for title,rows in tables.items():
        table(title,rows)

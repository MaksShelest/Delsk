"""Проверка журналов Runner и пересчёт компактных таблиц без новых тиков."""
from collections import Counter, defaultdict
from pathlib import Path
from statistics import median
import csv
import hashlib
import json
import sys

from study import DOC, run
sys.path.insert(0, 'scripts')
from research_city_report import report
from research_commerce import project, summarize
from research_run_detail import SALES

FOOD = ('bread','cheese','cream','curd','pastry')
read = run.read


def table(path, rows):
    with path.open('w', encoding='utf-8', newline='') as stream:
        writer = csv.DictWriter(stream, list(dict.fromkeys(k for row in rows for k in row)), lineterminator='\n')
        writer.writeheader()
        for row in rows:
            writer.writerow({k:json.dumps(v, sort_keys=True, separators=(',',':')) if isinstance(v,(dict,list)) else
                             round(v,5) if isinstance(v,float) else v for k,v in row.items()})


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def inspect(folder, out, *, kind=None, participants=None):
    key, path = folder.name, folder/'run'
    get = lambda name: read(path/(name+'.json'))
    def logs(name):
        with (path/(name+'.jsonl')).open() as stream:
            yield from map(json.loads, stream)
    def add(name, /, **values):
        out[name].append(dict(run=key, **values))

    meta, s, w, d = read(folder/'cost.json'), get('scenario'), get('final-state'), get('economy-diagnostics')
    summary, progress, opening = get('summary'), get('run-progress'), get('opening')
    data = report(path)
    stats, trade, snap = data['sectors'], data['sectors']['receipts'], data['trading']
    owners, sectors = stats['owners'], stats['rows']
    assert meta['exit']==0 and summary['status']=='succeeded' and not d['market']['omitted']
    assert meta['ticks']==summary['tick']==w['tick']==d['observedTicks']==stats['tick']==progress['tick']==6000
    assert len(owners)==10 and len(sectors)==8
    if participants is not None:
        participants.extend(dict(run=key, **owner) for owner in owners)
    if kind is None:
        kind='entrepreneur-v5-adaptive-65' if key[0] in 'AB' else 'entrepreneur-v6-negotiator-67'
    controllers = get('resolved-settings')['controllers']
    assert len(controllers)==10 and all(c['kind']==kind and
        c['state']['settings']['cashReserveMinor']==6000 and c['state']['settings']['decisionIntervalTicks']==5 for c in controllers)
    assert sum(a['balanceMinor'] for a in w['accounts'])==w['initialMoneyMinor']+w['externalMoneyInMinor']-w['externalMoneyOutMinor']
    stock = Counter()
    for inv in w['inventories']:
        for row in inv['stock']:
            assert 0<=row['reserved']<=row['quantity']
            stock[row['itemId']] += row['quantity']
    for f in w['flows']:
        total = sum(f.get(k,0) for k in ('initial','harvested','produced','imported','provincialSupplied','constructionRecovered'))
        used = sum(f.get(k,0) for k in ('recipeInput','exported','constructionInput','lost','finalUse'))
        assert total-used==stock[f['itemId']], (key, f, stock[f['itemId']])
    accounts = {p['accountId']['value']:p['id']['value'] for p in w['participants']}
    treasury = next(a['id']['value'] for a in w['accounts'] if a['kind']=='Treasury')
    city, payments, paid = Counter(), Counter(), Counter()
    for e in logs('ledger'):
        k, amount = e['reason'].split(':')[0], e['amountMinor']
        debit, credit = e['debitAccount']['value'], e['creditAccount']['value']
        if credit in accounts and k in SALES:
            paid[k] += amount
        if debit in accounts:
            payments[k] += amount
        if treasury in (debit, credit):
            city[k] += amount if treasury==credit else -amount
    assert sum(city.values())+s['startingTreasuryMinor']==d['community'][-1]['city']['treasury']
    assert all(c['city']['error']==0 for c in d['community'])
    t = d['community'][-1]['city']
    wallet = t['data']
    assert sum(wallet['wallet'])+wallet['expired']+t['paid']+wallet.get('living',{}).get('reserve',0)==t['funded']
    assert city['SalesTax']+city['ResidentIncomeTax']+city['EnterpriseIncomeTax']==t['tax']
    assert paid.total()==sum(x['salesMinor'] for x in sectors)+sum(stats['otherSales'].values())
    assert snap['imports']==payments['ImportPurchase'] and snap['turnover']==paid['ShopPurchase']
    assert snap['collected']==sum(x['collected'] for x in trade['links'])
    tape=path/'commerce.jsonl'
    report6=summarize(map(project,logs('commerce')) if tape.exists() else (),trading=snap,sectors=stats)
    counts=report6['summary']
    talks=report6['talks']
    if tape.exists():
        assert counts==data['commerce']
        assert counts['shopHanded']==snap['collected'] and counts['shopPaidMinor']==snap['turnover']
    else:
        counts.update(shopOrders=snap['purchases'],shopHanded=snap['collected'],shopPaidMinor=snap['turnover'],
                      preorderPct=0,shelfPct=100,buyerLocalMinor=snap['turnover'],sourcingMinor=snap['turnover']+snap['imports'])
    assert len(talks)==len(get('negotiations'))
    contracts={c['negotiationId']:c for c in w['deliveryContracts']}
    assert counts['contracts']==len(contracts)
    assert counts['paidMinor']==paid['DeliveryPayment']==sum(c['paidMinor'] for c in contracts.values())
    assert counts['delivered']==sum(c['deliveredQuantity'] for c in contracts.values())
    assert counts['breached']==sum(c['status']=='Expired' for c in contracts.values())
    quotes={q['itemId']:q['unitPriceMinor'] for q in s['economy']['productionContent']['imports']}
    tagged=listGross=listCost=0
    for v in talks:
        if v['contract']:
            c=contracts[v['id']]
            assert c['id']==v['contract'] and c['deliveredQuantity']==v['delivered']
            assert c['paidMinor']==v['paidMinor']==v['price']*v['delivered']
            assert c['refundedMinor']==v.get('refundMinor',0) and c['fineMinor']==v['fineMinor']
            assert c['deadlineTick']==v['deadline']
            if v['item'] in quotes:
                tagged+=v['delivered']
                listGross+=v['paidMinor']
                listCost+=v['delivered']*quotes[v['item']]
        add('talks',accepted=v.get('accepted'),deadline=v.get('deadline'),refund=v.get('refundMinor',0),**{k:v[k] for k in ('id','buyer','seller','item','start','end','shelf','status','reason','contract',
            'units','price','delivered','paidMinor','taxMinor','fineMinor','response','repeat')},revisions=len(v['versions']))
    add('commerce',**counts,quotedUnits=tagged,onQuoted=listGross,importList=listCost)
    counters, refusals, units = Counter(), Counter(), defaultdict(Counter)
    for e in logs('events'):
        k=e['type']
        counters[k]+=1
        if k=='CommandRejected':
            refusals[e['reasonCode']]+=1
        if k in ('CapitalSaleSettled','ResidentPurchase','ImportPurchased','MunicipalFood','DeliveryReceived'):
            units[e['itemId']][k]+=e['quantity']
    assert sum(x['DeliveryReceived'] for x in units.values())==counts['delivered']
    def total(field):
        return sum(x[field] for x in sectors)
    def duration(field):
        return sum(a[field] for window in d['industrial']['windows'] for a in window['actors'].values())
    def goods(kind):
        return {k:x[kind] for k,x in units.items() if x[kind]}
    harvested={f['itemId']:f['harvested'] for f in w['flows'] if f.get('harvested')}
    for row in sectors:
        add('sectors',**{k:row[k] for k in ('id','starters','plants','units','salesMinor','operatingMinor','capitalMinor',
            'investmentMinor','importMinor','machineUnits','lineTicks','advanced')},noInput=row['idle'].get('NoInputs',0))
    links=defaultdict(Counter)
    for x in trade['links']:
        links[x['seller'],x['buyer'],x['item']].update(shops=x['purchases'],shelfHanded=x['collected'],
            shopComplete=x['fulfilled'],shopMinor=x['minor'])
    for x in report6['links']:
        links[x['seller'],x['buyer'],x['item']].update(contracts=x['contracts'],fulfilled=x['fulfilled'],
            delivered=x['units'],deliveryMinor=x['minor'],repeat=x['repeats'])
    group={o['actor']:o['start'] for o in owners}
    pairs=Counter()
    inter=volume=0
    items=set()
    for (a,b,item),x in sorted(links.items()):
        handed=x['shelfHanded']+x['delivered']
        assert a!=b
        add('pairs',seller=a,buyer=b,source=group[a],destination=group[b],item=item,
            **{k:x[k] for k in ('shops','shopComplete','shelfHanded','shopMinor','contracts','fulfilled',
                                 'delivered','deliveryMinor','repeat')})
        if group[a]!=group[b]:
            inter+=x['shopMinor']+x['deliveryMinor']
            volume+=handed
            if handed:
                items.add(item)
                pairs[a,b]+=x['shopComplete']+x['fulfilled']
    idle = sum((Counter(x['idle']) for x in sectors),Counter())
    assert total('advanced')+idle.total()==total('lineTicks')
    caps=sorted(owners,key=lambda x:x['capitalMinor'])
    food=sum(units[k][z] for k in FOOD for z in ('ResidentPurchase','MunicipalFood'))
    flow=total('operatingMinor')
    shelf=stats['marketSummary']
    add('worlds',operating=flow,after=flow-total('investmentMinor'),capital=total('capitalMinor'),
        cash=sum(a['availableMinor'] for a in w['accounts'] if a['kind']=='Participant'),
        median=median(x['capitalMinor'] for x in owners),operating8=sum(x['operatingMinor'] for x in caps[:-2]),
        bottom8=sum(x['capitalMinor'] for x in caps[:-2]),paid=paid.total(),unassigned=stats['otherSales'],
        investment=total('investmentMinor'),production=total('units'),exportUnits=sum(goods('CapitalSaleSettled').values()),
        exports=snap['exports'],imports=snap['imports'],importUnits=sum(goods('ImportPurchased').values()),
        imported=goods('ImportPurchased'),harvest=sum(harvested.values()),harvested=harvested,sourcing=counts['sourcingMinor'],
        machines=counters['EquipmentPlaced'],machineUnits=total('machineUnits'),manual=duration('manualUnits'),
        ownerIdle=duration('ownerIdleTicks'),travel=duration('ownerTravelTicks'),gather=duration('ownerHarvestTicks'),
        handling=duration('ownerHandlingTicks'),lineTicks=total('lineTicks'),advanced=total('advanced'),noInput=idle['NoInputs'],
        local=counts['buyerLocalMinor'],units=snap['collected']+counts['delivered'],shelfOrders=snap['purchases'],
        shelfUnits=snap['collected'],opened=shelf['opened'],stocked=shelf['stocked'],emptyPct=shelf.get('emptyPct'),
        between=pairs.total(),interMinor=inter,interUnits=volume,interPairs=len(pairs),repeated=sum(v>1 for v in pairs.values()),
        items=sorted(items),food=food,requested=food+wallet.get('living',{}).get('extraPortions',0)+sum(wallet['unmet'][:3])+sum(wallet['demand'][:3]),
        residents=t['paid'],private=goods('ResidentPurchase'),treasury=t['treasury'],rejections=summary['controllerRejections'],rejected=refusals)
    def ms(phase):
        return progress['phases'][phase]['milliseconds']/progress['tick']
    add('performance',tickMs=1000*progress['activeSeconds']/progress['tick'],seconds=meta['seconds'],
        policyMs=ms('policy'),observationMs=ms('observations'),coreMs=ms('core-step'),hashMs=ms('state-hash'),
        cpu=progress['cpuSeconds'],allocMiB=progress['allocatedBytes']/2**20,peakMiB=meta['peakKiB']/1024,
        checkpoint=(path/'world-checkpoints/t6000.checkpoint.json').stat().st_size,state=(path/'final-state.json').stat().st_size,
        events=(path/'events.jsonl').stat().st_size,commerce=tape.stat().st_size if tape.exists() else 0,
        exportSeconds=progress['exportSeconds'],samplingMs=ms('sampling-including-hash'))
    print(key,flow,total('capitalMinor'),counts['requests'],counts['fulfilled'],counts['breached'],volume,flush=True)
    s['economy'].pop('commerceVersion',None)
    return dict(revision=meta['revision'],seed=s['seed'],ticks=w['tick'],profile=s['economyProfileId'],
        roster=list(group.values()),state=summary['stateHash'],controller=summary['controllerStateHash'],
        scenarioWithoutVersion=hashlib.sha256(json.dumps(s,sort_keys=True).encode()).hexdigest(),
        inputs={name:sha(folder/(name+'.json')) for name in ('controllers','game')},
        hashes={f:sha(path/f) for f in ('commands.jsonl','ledger.jsonl','events.jsonl','commerce.jsonl',
            'scenario.json','economy-profile.json','opening.json') if (path/f).exists()})


if __name__=='__main__':
    root=Path(sys.argv[1])
    out, runs = defaultdict(list), {}
    dlls=read(root/'A42/cost.json')['dlls']
    for letter in 'ABCDE':
        for seed in run.PLAN['seeds'][:2 if letter=='E' else 4]:
            key=letter+str(seed)
            folder=root/key
            assert read(folder/'cost.json')['dlls']==dlls
            runs[key]=inspect(folder,out)
            control=runs[('A' if letter in 'AC' else 'B')+str(seed)]
            for field in ('scenarioWithoutVersion','profile','roster'):
                assert control[field]==runs[key][field], (key,field)
            assert control['hashes']['economy-profile.json']==runs[key]['hashes']['economy-profile.json']
    for name,rows in out.items():
        table(DOC/'data'/(name+'.csv'),rows)
    run.save(DOC/'data/runs.json',dict(dlls=dlls,worlds=runs))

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
from research_run_detail import SALES

FOOD = ('bread','cheese','cream','curd','pastry')
RECURRING = ('SalesTax','Energy','RoadRevenue','HandlingService','OfficePay','UtilityPay','SocialPay','MunicipalFood')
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


def inspect(folder, out):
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
    assert not stats['otherSales'] and len(owners)==10 and len(sectors)==8
    controllers = get('resolved-settings')['controllers']
    assert len(controllers)==10 and all(c['kind']=='entrepreneur-v5-adaptive-65' and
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
    assert sum(wallet['wallet'])+wallet['expired']+t['paid']==t['funded']
    assert city['SalesTax']==t['tax'] and sum(paid.values())==sum(x['salesMinor'] for x in sectors)
    recipes = {r['id']:r for r in s['recipes']}
    cycle = s['economy']['workshops']['cyclePercent']
    batches, current, carry = {}, {}, Counter()
    counters, units, road, produced = Counter(), defaultdict(Counter), Counter(), Counter()
    for e in logs('events'):
        k, entity, item, q, amount = e['type'],e['entityId'],e['itemId'],e['quantity'],e['amountMinor']
        counters[k] += 1
        if k=='WorkshopBatchStarted':
            line = int(e['reasonCode'])
            batches[entity] = dict(line=line,recipe=item,rate=(amount*10000+cycle//2)//cycle,energy=0,parts=Counter())
            current[line] = batches[entity]
        elif k=='ProductionBatchStarted':
            batches[entity]['parts'][item] += q
        elif k=='WagesPaid':
            if q>0:
                expected, carry[entity] = divmod(current[entity]['rate']*q+carry[entity],100)
                assert amount==expected, (key,e,expected)
            counters['wage'] += amount
        elif k=='EnergyPaid':
            current[entity]['energy'] += amount
            counters['power'] += amount
        elif k=='ProductionCompleted':
            batch = batches.pop(entity)
            r = recipes[batch['recipe']]
            assert batch['parts']=={x['itemId']:x['quantity'] for x in r['inputs']}
            assert (item,q,batch['energy'])==(r['outputItem'],r['outputQuantity'],r['energyPerBatchMinor'])
            produced[r['id']] += 1
        elif k=='BillingDistance':
            road[e['reasonCode']] += q
        if k in ('ProductionCompleted','CapitalSaleSettled','ImportPurchased','ShopPurchase','GoodsCollected',
                 'ResidentPurchase','MunicipalFood','ProvincialOutputPurchased','ShelfChanged','MaintenanceUsed','BoxesUsed'):
            units[item][k] += q
            units[item][k+'Minor'] += amount
    assert counters['wage']==payments['Wages'] and counters['power']==payments['Energy']
    assert sum(x['cashSupportMinor'] for x in owners)==sum(p['grantCashMinor'] for p in opening['people'])
    assert snap['purchases']==counters['ShopPurchase'] and snap['imports']==payments['ImportPurchase']
    assert snap['collected']==sum(x['collected'] for x in trade['links'])
    assert sum(x['minor'] for x in trade['links'])==snap['turnover']==paid['ShopPurchase']
    assert all(0<=x['collected']<=x['units'] and x['buyer']!=x['seller'] for x in trade['links'])
    for link in trade['links']:
        add('pairs',**link)
    for row in sectors:
        add('sectors',**row)
    periods = get('capital-demand')['periods']
    quotes = defaultdict(list)
    for period in periods:
        for x in period['goods']:
            quotes[x['itemId']].append((x['demandQuantity'],x['unitPriceMinor']))
    for item, observations in quotes.items():
        prices = [v for n,v in observations if n]
        add('markets',item=item,orders=len(prices),requested=sum(n for n,v in observations),
            low=min(prices,default=None),high=max(prices,default=None),stock=stock[item],**units[item])
    windows = d['industrial']['windows']
    citychecks = [c for window in windows for c in window['migration']['checks']]
    add('city',residents=t['residents'],private=t['privateJobs'],free=t['unemployed'],income=t['income'],
        funded=t['funded'],spend=t['paid'],expired=wallet['expired'],wallet=wallet['wallet'],paid=wallet['spend'],
        unmet=wallet['unmet'],demand=wallet['demand'],shortfall=wallet['shortfall'],regular=sum(city[k] for k in RECURRING),
        other=sum(n for k,n in city.items() if k not in RECURRING),treasury=t['treasury'],ledger=city,
        migration=Counter(c['reason'] for c in citychecks),maxFunded=max(c['funded'] for c in citychecks),
        maxSustained=max(c['demand'] for c in citychecks),maxEmployed=max(c['employed'] for c in citychecks),
        vacancyTicks=sum(x['openVacancyTicks'] for x in windows),fundedVacancyTicks=sum(x['fundedVacancyTicks'] for x in windows),
        roadCells=sum(road.values())/800,peakCell=road.most_common(1)[0][0] if road else '',peakPasses=max(road.values(),default=0)/800)
    for person in owners:
        actor = person['actor']
        stats = [x['actors'][str(actor)] for x in windows if str(actor) in x['actors']]
        def counts(field):
            return sum((Counter(x[field]) for x in stats),Counter())
        def duration(field):
            return sum(x[field] for x in stats)
        signals = [v for v in d['availability'] if v['actor']==actor and v['item'] in counts('missingItems') and not v['input']]
        add('actors',**person,**{f:duration(f) for f in ('lineTicks','advancedTicks','workPoints','ownerIdleTicks',
            'ownerTravelTicks','ownerHarvestTicks','ownerSaleTicks','ownerHandlingTicks','fullStaffTicks','productionWorkingTicks',
            'retainedTicks','outputUnits','batches','manualUnits','productSalesUnits','productionPayrollMinor','energyMinor')},
            reasons=counts('idleReasons'),causes=counts('idleCauses'),missing=counts('missingItems'),samples=len(signals),
            **{f:sum(v[f]>0 for v in signals) for f in ('machines','inTransit','waiting','orderable','importUnits','ownFree')})
    contexts = defaultdict(Counter)
    for v in d['availability']:
        c = v.get('context')
        if not c or v['input']>=c['required']:
            continue
        z = contexts[v['actor'],v['item']]
        z['samples'] += 1
        z['outOfRoom'] += c['inputRoom'] < (c['required']-v['input'])*next(i['unitVolume'] for i in s['items'] if i['id']==v['item'])
        z['enoughFunds'] += (c['required']-v['input'])*c['price']<=c['funds']
        for field in ('inHand','inVehicle','reserved','harvestable','busy','idleVehicles','demand'):
            z[field] += c[field]>0
        for field in ('waiting','inTransit','ownFree','orderable','importUnits','machines'):
            z[field] += v[field]>0
    for (actor,item),z in contexts.items():
        add('gaps',actor=actor,item=item,**z)
    for trader in d['market']['traders']:
        add('trials',actor=trader['actor'],style=trader['style'],**trader['stats'])
    def total(field):
        return sum(x[field] for x in sectors)
    idle = sum((Counter(x['idle']) for x in sectors),Counter())
    assert total('advanced')+sum(idle.values())==total('lineTicks')
    caps = sorted(owners,key=lambda x:x['capitalMinor'])
    food = sum(units[k][z] for k in FOOD for z in ('ResidentPurchase','MunicipalFood'))
    between = [x for x in trade['links'] if x['source']!=x['destination']]
    frequency = Counter()
    for x in between:
        frequency[x['seller'],x['buyer']] += x['purchases']
    flow = total('operatingMinor')
    add('worlds',operating=flow,after=flow-total('investmentMinor'),capital=total('capitalMinor'),
        median=median(x['capitalMinor'] for x in owners),lessSupport=total('lessSupportMinor'),
        operating8=sum(x['operatingMinor'] for x in caps[:-2]),bottom8=sum(x['capitalMinor'] for x in caps[:-2]),
        topTwoPct=100*sum(x['capitalMinor'] for x in caps[-2:])/total('capitalMinor'),paid=total('salesMinor'),
        investment=total('investmentMinor'),production=total('units'),exportUnits=sum(x['CapitalSaleSettled'] for x in units.values()),
        exports=snap['exports'],imports=snap['imports'],plants=total('plants'),active=total('active'),machines=counters['EquipmentPlaced'],
        machineUnits=total('machineUnits'),upgrades=counters['BuildingUpgraded'],jobs=total('jobs'),lineTicks=total('lineTicks'),
        noInput=idle['NoInputs'],idlePct=100*idle['NoInputs']/total('lineTicks'),workPct=100*total('advanced')/total('lineTicks'),
        local=snap['turnover'],checks=snap['purchases'],collected=snap['collected'],between=sum(frequency.values()),
        interMinor=sum(x['minor'] for x in between),interUnits=sum(x['collected'] for x in between),pairs=len(frequency),
        repeated=sum(v>1 for v in frequency.values()),items=sorted(set(x['item'] for x in between)),
        food=food,requested=food+sum(wallet['unmet'][:3])+sum(wallet['demand'][:3]),
        residents=t['paid'],regular=sum(city[k] for k in RECURRING),treasury=t['treasury'],
        rejections=summary['controllerRejections'],completed=sum(produced.values()),batches=produced)
    def ms(phase):
        return progress['phases'][phase]['milliseconds']/progress['tick']
    add('performance',tickMs=1000*progress['activeSeconds']/progress['tick'],policyMs=ms('policy'),observationMs=ms('observations'),
        coreMs=ms('core-step'),cpu=progress['cpuSeconds'],allocMiB=progress['allocatedBytes']/2**20,peakMiB=meta['peakKiB']/1024,
        checkpoint=(path/'world-checkpoints/t6000.checkpoint.json').stat().st_size,state=(path/'final-state.json').stat().st_size,
        diagnostics=(path/'economy-diagnostics.json').stat().st_size,samples=(path/'economy-samples.jsonl').stat().st_size,
        exportSeconds=progress['exportSeconds'],economyMs=ms('economy-observation'),
        samplingMs=ms('sampling-including-hash'),snapshotMs=ms('economy-snapshot'))
    print(key,flow,total('capitalMinor'),out['worlds'][-1]['median'],total('units'),snap['purchases'],food,
          round(out['worlds'][-1]['idlePct'],1),flush=True)
    return dict(revision=meta['revision'],seed=s['seed'],ticks=w['tick'],profile=s['economyProfileId'],
        roster=[p['industryId'] for p in opening['people']],state=summary['stateHash'],controller=summary['controllerStateHash'],
        dlls=meta['dlls'],hashes={f:sha(path/f) for f in ('commands.jsonl','ledger.jsonl','events.jsonl','scenario.json','economy-profile.json','opening.json')})


if __name__=='__main__':
    folders = [p for root in sys.argv[1:] for p in sorted(Path(root).glob('*/cost.json'))]
    out, runs = defaultdict(list), {}
    for p in folders:
        if read(p).get('exit')==0 and read(p)['ticks']==6000:
            assert p.parent.name not in runs
            runs[p.parent.name] = inspect(p.parent,out)
    for key, row in runs.items():
        if key[0] in run.PLAN['packages'] or key[0] in 'CSE':
            control = runs['D'+str(row['seed'])]
            assert row['roster']==control['roster'] and row['dlls']==control['dlls']
        if key[0] in 'GHJX':
            other = 'R42' if key[0]=='H' else 'H42' if key[0]=='X' else 'A'+str(row['seed'])
            assert row['dlls']==runs[other]['dlls']
            if key[0]!='G':
                assert row['roster']==runs[other]['roster']
    for name, rows in out.items():
        table(DOC/'data'/(name+'.csv'),rows)
    run.save(DOC/'data/runs.json',runs)

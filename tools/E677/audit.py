"""Пересчёт D и вариантов из проводок, физического состояния и оплаченных событий."""
from collections import Counter, defaultdict
from pathlib import Path
import csv
import hashlib
import json
import sys
from terminal import Terminal

ROOT = Path(__file__).resolve().parents[2]
OLD = ROOT/'docs/research/e6-7-6'
sys.path.insert(0, str(OLD/'tools'))
import results

SEEDS = (42, 100, 101)
ASSETS = 'Construction BuildingUpgrade HandcartPurchase VehiclePurchase ParcelPurchase ResourcePurchase WorkshopOutfit'.split()
GRANTS = 'ProvincialParcelGrant ProvincialConstructionGrant ProvincialOperatingReserve'.split()


def read(path):
    return json.loads(path.read_bytes())


def rows(path):
    with path.open() as stream:
        return list(csv.DictReader(stream))


def write(path, data):
    if not data:
        raise ValueError(path)
    with path.open('w') as stream:
        out = csv.DictWriter(stream, list(dict.fromkeys(k for r in data for k in r)), lineterminator='\n')
        out.writeheader()
        for row in data:
            out.writerow({k: json.dumps(v, sort_keys=True, separators=(',', ':')) if isinstance(v, (dict,list)) else v
                          for k, v in row.items()})


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def ident(x):
    return (x or {}).get('value', 0)


def verify_d(series, dest):
    tables = defaultdict(list)
    evidence = read(OLD/'data/evidence.json')['runs']
    prior = {r['run']:r for r in rows(OLD/'data/matrix.csv')}
    checks = []
    for seed in SEEDS:
        case = f'run-D-{seed}'
        run = series/case/'run'
        summary = read(run/'summary.json')
        assert summary['status']=='succeeded' and read(run.parent/'cost.json')['exit']==0
        assert summary['stateHash']==evidence[case]['world']
        assert summary['controllerStateHash']==evidence[case]['controller']
        results.one(case,run,tables)
        a = tables['matrix'][-1]
        for k, v in a.items():
            ref = prior[case].get(k)
            assert (json.loads(ref)==v if isinstance(v,dict) else str(v)==ref), (k,ref,v)
        checks.append(dict(seed=seed,world=summary['stateHash'],controller=summary['controllerStateHash'],
                           fields=len(a), commands=sha(run/'commands.jsonl'), ledger=sha(run/'ledger.jsonl'),
                           events=sha(run/'events.jsonl'), state=sha(run/'final-state.json'),
                           settings=sha(run/'resolved-settings.json'), runner=read(run.parent/'cost.json')['dlls']['Research.Runner.dll']))
    write(dest/'replication.csv',checks)
    output=Counter()
    for r in tables['production']:
        output[r['item']]+=r['units']
    sellers={(r['run'],r['actor']):r['sector'] for r in tables['businesses']}
    basket=Counter()
    for r in tables['receipts']:
        if r['channel']=='ResidentPurchase':
            basket[r['item']]+=r['units']
            if sellers[r['run'],r['actor']]=='dairy' and r['item']=='milk':
                basket['dairyMilk']+=r['units']
    total = sum((Counter({k:v for k,v in x.items() if isinstance(v,int)}) for x in tables['matrix']),Counter())
    haul = tables['haul']
    sectors=Counter()
    for r in rows(OLD/'data/businesses.csv'):
        arm=r['run'].rsplit('-',1)[0]
        if arm in ('first-A','run-D') and int(r['run'].split('-')[-1]) in SEEDS:
            sectors[r['sector']]+=int(r['changeExSupport'])*(1 if arm=='run-D' else -1)
    assert sum(sectors.values())==total['changeExSupport']-sum(int(prior[f'first-A-{s}']['changeExSupport']) for s in SEEDS)
    findings=dict(produced=dict(output),local=dict(basket),changeDminusA=dict(sectors),
                  meanMinor={k:round(total[k]/3,4) for k in 'exports localResidents npcTurnover spent netIncome savings businessImports consumerImports investmentMinor cashChangeExGrants changeExSupport'.split()},
                  pct=dict(dairyGrowth=100*sectors['dairy']/sum(sectors.values()),
                           b2b=100*total['npcTurnover']/(total['npcTurnover']+total['localResidents']+total['exports']),
                           coverage=100*total['localUnits']/total['demand'],
                           imported=100*total['consumerImports']/total['spent'],
                           active=100*total['advancedTicks']/total['lineTicks'],
                           shortage=100*total['starvedTicks']/total['lineTicks'],
                           travel=100*total['ownerTravelTicks']/180000,
                           loading=100*sum(r['volume'] for r in haul)/sum(r['capacity'] for r in haul)),
                  routeToShop=sum(p['routeUnloads'] for p in tables['businesses']))
    (dest/'observed.json').write_text(json.dumps(findings,indent=2)+'\n')
    return tables


def markets(case, state, events, out):
    """Только опубликованные заявки. Метрика условна на подачу, открытые заявки цензурированы."""
    offers=defaultdict(list)
    requests=defaultdict(list)
    for x in state['capitalOffers']:
        offers[x['itemId']].append(x)
    for e in events:
        if e['type']=='CapitalSaleRequested':
            requests[e['entityId'],ident(e['actorId'])].append(e['tick'])
    for item, bids in sorted(offers.items()):
        settlements=[x for x in state['settlements'] if x['itemId']==item]
        waits=[]
        for x in settlements:
            key=(x['offerId'],ident(x['seller']))
            submitted=requests[key].pop(0)
            if x['paidMinor']>0:
                waits.append(x['tick']-submitted)
        volume=sum(x['originalQuantity'] for x in bids)
        gross_ceiling=sum(x['originalQuantity']*x['unitPriceMinor'] for x in bids)
        gaps=[y['createdTick']-x['createdTick'] for x,y in zip(bids,bids[1:])]
        filled=sum(x['accepted'] for x in settlements)
        out['market'].append(dict(run=case,item=item,orders=len(bids),offered=volume,
            grossCeiling=gross_ceiling,maxGap=max(gaps,default=None),released=sum(x['releasedQuantity'] for x in bids),open=sum(x['remainingQuantity'] for x in bids),
            meanBid=round(sum(x['unitPriceMinor']*x['originalQuantity'] for x in bids)/volume,3),
            low=min(x['unitPriceMinor'] for x in bids), high=max(x['unitPriceMinor'] for x in bids),
            decisions=len(settlements), paid=len(waits), requested=sum(x['requested'] for x in settlements),
            sold=filled, gross=sum(x['paidMinor'] for x in settlements),
            delay=sum(waits), maxDelay=max(waits,default=None)))


def reconcile(case, state, events, ledger, out, city, multi, d, meta=None, control=None):
    results.goods_balance(state)
    seed=int(case.split('-')[-1])
    accounts={ident(p['accountId']):ident(p['id']) for p in state['participants']}
    opening={i+1:c['moneyMinor'] for i,c in enumerate(meta['opening'])} if meta else dict.fromkeys(accounts.values(),30000)
    balance=opening.copy()
    lowest=balance.copy()
    no_aid=balance.copy()
    floor=balance.copy()
    flows=defaultdict(Counter)
    totals=Counter()
    intervals=defaultdict(Counter)
    last_negative=Counter()
    cash_ticks=Counter({a:v*state['tick'] for a,v in opening.items()})
    invested_ticks=Counter()
    for row in ledger:
        amount=row['amountMinor']
        key=row['reason'].split(':')[0]
        totals[key]+=amount
        for sign,col in ((-1,'debitAccount'),(1,'creditAccount')):
            acct=ident(row[col])
            if acct in accounts:
                a=accounts[acct]
                balance[a]+=sign*amount
                exposure=sign*amount*(state['tick']-row['tick'])
                cash_ticks[a]+=exposure
                if key in ASSETS:
                    invested_ticks[a]-=exposure
                if balance[a]<opening[a]:
                    last_negative[a]=row['tick']
                if key not in GRANTS:
                    no_aid[a]+=sign*amount
                    floor[a]=min(floor[a],no_aid[a])
                lowest[a]=min(lowest[a],balance[a])
                flows[a][key]+=sign*amount
                intervals[(max(0,row['tick']-1)//1000,a)]['delta']+=sign*amount
    assert sum(x['balanceMinor'] for x in state['accounts'])==state['initialMoneyMinor']+state['externalMoneyInMinor']-state['externalMoneyOutMinor']
    for account in state['accounts']:
        if ident(account['id']) in accounts:
            assert account['balanceMinor']==balance[accounts[ident(account['id'])]]
    shops={ident(b['inputId']) for b in state['buildings'] if b['kind']=='Shop'}
    contracts={x['id']:x for x in state['deliveryContracts']}
    links=defaultdict(list)
    actor_goods=defaultdict(Counter)
    output=Counter()
    sales=Counter()
    auto=Counter()
    terminal=Terminal(d,case,out['terminal'])
    for x in events:
        terminal.observe(x)
        kind=x['type']
        item=x['itemId']
        a=ident(x['actorId'])
        q=x['quantity']
        window=intervals[(max(0,x['tick']-1)//1000,a)]
        if kind in ('HarvestCompleted','ProductionCompleted','CapitalSaleSettled','ResidentPurchase','ImportPurchased','EquipmentCycleCompleted'):
            actor_goods[a,kind][item]+=q
        if kind=='ProductionCompleted':
            output[item]+=q
            window['output']+=q
        if kind=='ResidentPurchase':
            sales[item]+=q
            window['local']+=x['amountMinor']
        if kind=='CapitalSaleSettled':
            window['exports']+=x['amountMinor']
        if kind=='RouteUnloaded' and int(x['reasonCode']) in shops:
            auto[item]+=q
        if kind=='ShopPurchase':
            links[int(x['reasonCode']),a,item,'shop',x['entityId']].append(x)
        if kind=='DeliveryReceived':
            trade=contracts[x['entityId']]
            if trade['buyer']:
                links[ident(trade['supplier']),ident(trade['buyer']),item,'delivery',x['entityId']].append(x)
    counts=Counter()
    for (seller,buyer,item,channel,ref),parts in links.items():
        amount=sum(x['amountMinor'] for x in parts)
        counts[seller,buyer,item]+=1
        out['trades'].append(dict(run=case,seller=seller,buyer=buyer,item=item,channel=channel,ref=ref,
            first=parts[0]['tick'],last=parts[-1]['tick'],units=sum(x['quantity'] for x in parts),gross=amount))
    grants=sum(totals[k] for k in GRANTS)
    assert grants+totals['ProvincialMaterialSupply']==totals['ProvincialSupportAppropriation']
    if not meta:
        markets(case,state,events,out)
    consumption=city['data']['consumers']['totals']
    assert sum(x['localUnits'] for x in consumption)==sum(sales.values())
    assert sum(x['importMinor'] for x in consumption)==totals['ConsumerImport']
    assert sum(x['localMinor'] for x in consumption)==totals['ResidentPurchase']
    for entry in consumption:
        out['consumers'].append(dict(run=case,**entry))
    cap=0
    for a in sorted(balance):
        c=flows[a]
        cash=balance[a]-opening[a]
        aid=sum(c[k] for k in GRANTS)
        if meta:
            start=meta['opening'][a-1]
            end=meta['capital'][a-1]
            mat=meta['programs'][a-1]
            support=aid+(mat['supplyValueMinor'] if mat['supplyCollected'] else 0)
            change=end['totalMinor']-start['totalMinor']-support
            stock=end['stockMinor']
            t=Counter(meta['time'][str(a)])
            travel=t['travel']
            line_ticks=sum(v for k,v in t.items() if k.startswith('line/'))
            active=t['line/Working']
            noinputs=t['line/NoInputs']
            handling=t['otherBusy']
            free=t['free']
            harvest=t['harvest']
            assert free+travel+handling+harvest==state['tick']
        else:
            r=control[seed,a]
            assert cash-aid==r['cashChangeExGrants'] and r['cash']==balance[a]
            support=r['support']
            change=r['changeExSupport']
            stock=r['inventory']
            travel,active,noinputs,handling=r['ownerTravelTicks'],r['advancedTicks'],r['starvedTicks'],r['ownerHandlingTicks']
            line_ticks=r['lineTicks']
            free=harvest=None
        cap+=change
        invest=-sum(c[k] for k in ASSETS)
        if meta and not case.startswith('City') and not cash and not travel:
            continue
        fixed=start['totalMinor']-opening[a] if meta else r['initialCapital']-opening[a]
        tick_base=fixed*state['tick']+invested_ticks[a]
        # Чувствительность к цене капитала 1% за тысячу тиков.
        fee=(cash_ticks[a]+tick_base)/100000
        idle=round(tick_base*(line_ticks-active)/line_ticks/100000,3) if line_ticks else None
        out['exposure'].append(dict(run=case,actor=a,cashTicks=cash_ticks[a],fixedTicks=tick_base,
            idleProxy=idle,capitalCharge=round(fee,3),travelCharge=2*travel,
            zeroResidual=round(cash-support-fee-2*travel,3),
            halfResidual=round(cash-support+invest/2-fee-2*travel,3),
            fullResidual=round(cash-support+invest-fee-2*travel,3)))
        out['firms'].append(dict(run=case,actor=a,initialCash=opening[a],finalCash=balance[a],minimumCash=lowest[a],minimumWithoutGrants=floor[a],
            openingAssets=fixed,
            lastBelowInitial=last_negative.get(a),cash=cash,grants=aid,support=support,afterGrants=cash-aid,afterAllAid=cash-support,
            investment=invest,beforeInvestment=cash-support+invest,capitalExSupport=change,stock=stock,
            exports=c['CapitalSettlement'],local=c['ResidentPurchase'],businessNet=c['ShopPurchase']+c['DeliveryPayment']+c['DeliveryRefund']+c['DeliveryFunding'],
            imports=-c['ImportPurchase'],tax=-c['EnterpriseIncomeTax'],wages=-c['Wages'],energy=-c['Energy'],
            road=-c['RoadPrincipal'],drivers=-c['LogisticsWages'],travel=travel,free=free,harvest=harvest,
            busyOtherOrHandling=handling,active=active,starved=noinputs,
            made=dict(actor_goods[a,'ProductionCompleted']),sold=dict(actor_goods[a,'ResidentPurchase']),
            gathered=dict(actor_goods[a,'HarvestCompleted']),mechanized=dict(actor_goods[a,'EquipmentCycleCompleted']),
            purchasedImports=dict(actor_goods[a,'ImportPurchased']),exported=dict(actor_goods[a,'CapitalSaleSettled'])))
    if case.startswith(('City','D-')):
        for (window,actor),v in sorted(intervals.items()):
            if actor in (7,10):
                out['windows'].append(dict(run=case,actor=actor,end=(window+1)*1000,**v))
    cash=sum(balance.values())-sum(opening.values())
    b2b=totals['ShopPurchase']+totals['DeliveryPayment']
    assert b2b==sum(x['gross'] for x in out['trades'] if x['run']==case)
    out['worlds'].append(dict(run=case,ticks=state['tick'],
        status='censored' if case.startswith('R4-') else 'complete',cash=cash,cashExGrants=cash-grants,
        capitalExSupport=cap,cashExSupport=cash-totals['ProvincialSupportAppropriation'],
        investment=sum(totals[k] for k in ASSETS),exports=totals['CapitalSettlement'],imports=totals['ImportPurchase'],
        residentImports=totals['ConsumerImport'],residents=totals['ResidentPurchase'],b2b=b2b,
        transactions=len(links),links=len(counts),repeats=sum(n-1 for n in counts.values()),
        demand=sum(x['demand'] for x in consumption),localUnits=sum(sales.values()),
        importedUnits=sum(x['importUnits'] for x in consumption),privateJobs=city['privateJobs'],
        sales=dict(sales),output=dict(output),multi={k:v for k,v in output.items() if k in multi},routeToShop=dict(auto),
        raw={r['itemId']:r['recipeInput'] for r in state['flows'] if r['recipeInput']},
        finalUse={r['itemId']:r['finalUse'] for r in state['flows'] if r.get('finalUse')},
        moneyIn=state['externalMoneyInMinor'],moneyOut=state['externalMoneyOutMinor']))
    out['ledger'].append(dict(run=case,**totals))


def lines(file):
    with file.open() as stream:
        yield from map(json.loads,stream)


def action_audit(series, experiments, out):
    for seed in SEEDS:
        case=f'City5-{seed}'
        first=read(experiments/(case+'.json'))['trace'][0]
        for name,path in [(f'D-{seed}',series/f'run-D-{seed}/run/commands.jsonl'),(case,experiments/(case+'.tape'))]:
            kinds=Counter()
            bread=Counter()
            proof=False
            for entry in lines(path):
                actor=ident(entry['authenticatedActor'])
                tick=entry['submittedAtTick']
                action=entry['command']['action']
                kind=action['kind']
                kinds[kind]+=1
                if action['itemId']=='bread' or action['recipeId']=='bake_bread':
                    bread[kind]+=1
                if actor!=first['actor'] or not first['tick']<=tick<=first['tick']+180:
                    continue
                if tick==first['tick']:
                    if name.startswith('D-'):
                        assert action==first['shadow']['actions'][0]
                    else:
                        assert kind=='SetShelf' and action['itemId']=='bread'
                    proof=True
                out['divergence'].append(dict(run=name,tick=tick,actor=actor,kind=kind,
                    item=action['itemId'],units=action['quantity'],recipe=action['recipeId'],
                    enabled=action['enabled'],price=action['unitPriceMinor']))
            assert proof
            out['actions'].append(dict(run=name,total=sum(kinds.values()),itinerary=kinds['SetItinerary'],
                propose=kinds['ProposeTrade'],shelves=kinds['SetShelf'],bread=dict(bread)))


def main(series, experiments, dest):
    dest.mkdir(parents=True,exist_ok=True)
    tables=verify_d(series,dest)
    control={(int(r['run'].split('-')[-1]),r['actor']):r for r in tables['businesses']}
    out=defaultdict(list)
    d=read(experiments/'catalog.json')
    multi={r['outputItem'] for r in d['recipes'] if len(r.get('inputs',[]))>1 and '_v' not in r['id']}
    for seed in SEEDS:
        folder=series/f'run-D-{seed}/run'
        diag=read(folder/'economy-diagnostics.json')
        for x in diag['market']['opportunities']:
            if x['candidateAction']=='SelectRecipe' and x['item'] in ('bread','flour'):
                out['cases'].append(dict(seed=seed,**x))
        for x in diag['market']['counts']:
            if x['item']=='bread':
                out['counts'].append(dict(seed=seed,**x))
        reconcile(f'D-{seed}',read(folder/'final-state.json'),list(lines(folder/'events.jsonl')),
                  lines(folder/'ledger.jsonl'),out,diag['community'][-1]['city'],multi,d,control=control)
    for path in sorted(experiments.glob('*-*.json')):
        record=read(path)
        assert not record['failure'], path
        state=read(path.with_suffix('.state'))
        assert record['tick']==state['tick']
        case=path.stem
        reconcile(case,state,lines(path.with_suffix('.events')),lines(path.with_suffix('.ledger')),out,record['community'],multi,d,record)
        out['runs'].append(dict(run=case,config=record['config'],world=record['world'],commands=record['commands'],
             count=record['count'],rejections=record['rejections'],events=sha(path.with_suffix('.events')),
             ledger=sha(path.with_suffix('.ledger'))))
        for snap in record['slices']:
            if not case.startswith('City'):
                continue
            for actor in (7,10):
                values=Counter(snap['time'][str(actor)])
                previous=Counter(record['slices'][snap['tick']//1000-2]['time'][str(actor)]) if snap['tick']>1000 else Counter()
                values.subtract(previous)
                out['owner'].append(dict(run=case,actor=actor,tick=snap['tick'],travel=values['travel'],
                    other=values['otherBusy'],harvest=values['harvest'],free=values['free'],
                    working=values['line/Working'],noInputs=values['line/NoInputs']))
        for x in record['trace']:
            if 'task' in x:
                out['milestones'].append(dict(run=case,tick=x['tick'],stage=x['task'],hash=x['hash'],
                  delta=[a['moneyMinor']-b['moneyMinor'] for a,b in zip(x['capital'],record['opening'])]))
            if 'shadow' in x:
                out['forks'].append(dict(run=case,tick=x['tick'],actor=x['actor'],world=x['hash'],memory=x['memory'],
                    cash=x['availableMinor'],decision=x['shadow']['goal'],action=x['shadow']['actions'][0]['kind'],
                    reason=x['shadow']['reason'],step=x['shadow']['planStep'],batch=x['line']['batchId'],stock=[s for inv in x['inventories'] for s in inv['stock']],
                    bread=x['signal']['sales'],first=record['trace'][-1]['fork'],prefix=record['trace'][-1]['prefix']))
            if 'id' in x and 'batches' in x:
                out['batches'].append(dict(run=case,**x))
            if 'remaining' in x:
                out['exports'].append(dict(run=case,**x))
            if 'best' in x:
                out['schedules'].append(dict(run=case,**{k:v for k,v in x.items() if k!='best'},**x['best']))
    action_audit(series,experiments,out)
    for name,data in out.items():
        write(dest/(name+'.csv'),data)


if __name__=='__main__':
    main(*map(Path,sys.argv[1:]))

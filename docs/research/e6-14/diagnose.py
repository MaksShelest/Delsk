"""Протоколы V16, оплата по номеру предложения и позиции производства."""
from collections import Counter, defaultdict
from pathlib import Path
import json
import re
import sys
from statistics import median

from derive import HERE, save, load, read
from research_diary import describe

DATA=HERE/'data'
SALES=('ResidentPurchase','DurablePurchase','InstitutionPurchase','MunicipalFood',
       'CapitalSaleSettled','ProvincialOutputPurchased','KitSale')
MATCH=re.compile(b'"type":"(Kit[^"]*|Wholesale[^"]*|ProductionCompleted|CommandRejected|DeliveryContractCreated|'+
                 b'|'.join(t.encode()for t in SALES)+b')"')


def history(path,regex=None):
    with path.open('rb') as f:
        for line in f:
            if regex is None or regex.search(line):
                yield json.loads(line)


def inspect(path,out):
    run=path/'run'
    world=path.name
    cfg=read(run/'scenario.json')
    current=cfg['economyProfileId']=='real-economy-v1-19'
    d=read(run/'economy-diagnostics.json')
    base={i['id']:i['basePriceMinor']for i in cfg['items']}
    summary=Counter()
    terms={}
    reviews=defaultdict(list)
    milestones=[]
    forecasts=[]
    if current:
        for row in history(run/'decision-journal.jsonl'):
            y=row['data']
            a=row['actor']
            k=y['action']
            reason=y['reason']
            v=y.get('details',{})
            if k not in ('OrderTerms','VehicleChoice','Technology','EntryReview','Departure','BulkPrice','TechnologyReview'):continue
            describe(row)
            t=row['firstTick']
            if k=='OrderTerms':
                summary['terms'+reason]+=1
                if v.get('wholesale'):
                    terms[a,t,y['item'],v['unitPriceMinor'],v['quantity']]=reason
                if (f:=v.get('target')):
                    forecasts.append((f['batches'],f['reorder'],f['until']-t))
            elif k=='Technology':
                r=v['project']
                milestones.append(dict(world=world,actor=a,tick=t,sector=r['sector'],status=y['status'],
                    reason=reason,plant=r['plant'],item=y['item'],spentPlan=r['capital']/100,paid=r['paid']/100,
                    firstSale=r['firstSale'],sold=r['sold']))
            elif k in ('TechnologyReview','EntryReview'):
                reviews[k,y['item'],reason].append((t,a,v))
            else:summary[k]+=1
    offered={}
    deals=defaultdict(Counter)
    made=defaultdict(Counter)
    settled=defaultdict(Counter)
    errors=Counter()
    orders=set()
    for e in history(run/'events.jsonl',MATCH):
        t,k,idx=e['tick'],e['type'],e['entityId']
        a=(e.get('actorId') or {}).get('value')
        item,q,m=e.get('itemId'),e['quantity'],e['amountMinor']
        if (k.startswith('Kit') and (t<d['tick'] or k!='KitPublished')) or k=='DeliveryContractCreated':
            summary[k]+=1
            if k=='KitSale': summary['kitPaidMinor']+=m
        if k=='CommandRejected':errors[e['reasonCode']]+=1
        if k=='ProductionCompleted':
            made[a,item]['units']+=q
            made[a,item]['cycles']+=1
        elif k in SALES:
            settled[a,item]['paid']+=m
            settled[a,item]['sold']+=q
            if item in ('drive','prochip','conveyor','electronics','controller','motor','chip','board'):
                summary['advancedSales']+=q
        elif k=='WholesaleOffered':
            # У выбранного условия должно быть подтверждение Core на следующем тике.
            term=terms.get((a,t-1,item,m,q),'other')
            offered[idx]=(a,t,item,m,q,term)
            summary['issued'+term]+=1
        elif k=='WholesaleAccepted':
            orders.add(idx)
        elif k=='WholesaleSale':
            assert idx in offered
            seller,_,good,price,limit,term=offered[idx]
            assert seller==a and good==item and m==price*q and int(e['reasonCode'])!=seller
            x=deals[idx]
            x['payments']+=1
            x['units']+=q
            x['money']+=m
            assert x['units']<=limit
    examples=[]
    for idx,(a,t,item,price,q,reason) in offered.items():
        sale=deals.get(idx,Counter())
        summary['paidWholesaleMinor']+=sale['money']
        if reason!='BulkDiscount':continue
        summary['acceptedBulk']+=int(idx in orders)
        summary['paidBulk']+=int(sale['units']>0)
        summary['bulkPayments']+=sale['payments']
        summary['bulkUnits']+=sale['units']
        summary['bulkMinor']+=sale['money']
        summary['bulkDifference']+=(base[item]-price)*sale['units']
        if sale['units']>0:
            examples.append(dict(world=world,contract=idx,actor=a,tick=t,item=item,base=base[item]/100,
                agreed=price/100,limit=q,units=sale['units'],payments=sale['payments'],paid=sale['money']/100))
    if forecasts:
        summary.update(forecasts=len(forecasts),above12=sum(b>12 for b,r,h in forecasts),
            median=median(b for b,r,h in forecasts),maximum=max(b for b,r,h in forecasts),
            separateTrigger=sum(r<b for b,r,h in forecasts))
    for k in ('KitPublished','KitAccepted','KitDeposited','KitCompleted','KitExpired','KitSale','advancedSales',
              'DeliveryContractCreated','VehicleChoice','Departure','termsBulkBid','termsBulkDiscount',
              'issuedBulkDiscount','acceptedBulk','paidBulk','bulkMinor','bulkUnits','BulkPrice'):
        summary.setdefault(k,0)
    # Отдельный контроль совпадения всех оптовых поступлений с проводками.
    payments=sum(a['amountMinor']for a in history(run/'ledger.jsonl',re.compile(b'"WholesalePayment"')))
    assert payments==summary['paidWholesaleMinor']
    out['decisions'].append(dict(world=world,**dict(sorted(summary.items())),rejected=sum(errors.values()),errors=errors))
    out['discounts'].extend(examples)
    out['projects'].extend(milestones)
    for (action,item,reason),records in sorted(reviews.items()):
        best=max(records,key=lambda r:r[2].get('capitalAvailable',0))
        v=best[2]
        t=v.get('candidate')
        detail={}
        if t:
            detail=dict(actor=best[1],tick=best[0],cash=v['capitalAvailable']/100,capital=t['capital']/100,
                reserve=t['reserve']/100,staff=v['labour'],free=v['free'],trips=v['travel'],wait=v.get('wait',0),
                personal=t['attendance'],toSale=t['ready'],net=t['profit']/100,payback=t['payback'] if t['profit']>0 else '')
        out['evaluations'].append(dict(world=world,action=action,item=item,reason=reason,count=len(records),
            actors=len({a for _,a,_ in records}),**detail))
    tables=path.parent/'tables'/world
    if not tables.exists():return
    for deal in load(tables,'b2b-by-pair'):
        sale=settled[int(deal['seller']),deal['item']]
        sale['sold']+=int(deal['units'])
        sale['paid']+=int(deal['minor'])
        sale['b2b']+=int(deal['minor'])
    portfolios=load(tables,'portfolio')
    for actor in range(1,12):
        revenue=round(sum(float(x['revenue'])for x in portfolios if int(x['actor'])==actor)*100)
        fact=sum(r['paid']for (a,i),r in settled.items()if a==actor)
        assert fact==revenue,(world,actor,fact,revenue)
    totals=defaultdict(Counter)
    for window in d['industrial']['windows']:
        assert window['living']['errorMinor']==0
        for line in window['production'].values():
            key=line['enterprise']
            r=totals[key]
            r['noInputs']+=line['stops'].get('NoInputs',0)
            r['noStaff']+=line['stops'].get('NoStaff',0)
            r['noSpace']+=line['stops'].get('NoOutputSpace',0)
            r['userPaused']+=line['stops'].get('UserPaused',0)
            r['labour']+=line['laborMinor']
            r['energy']+=line['energyMinor']
            for record in line['inputs'].values():
                r['rawIn']+=record['received']
                r['rawUsed']+=record['consumed']
    sectors={p['itemId']:ind['id']for ind in cfg['economy']['development']['industries']for p in ind['products']}
    sites=load(tables,'facilities')
    starts={}
    for e in history(run/'decision-journal.jsonl',re.compile(b'"action":"NewIndustry"')):
        y=e['data']
        model=y.get('details',{}).get('business',{}).get('review','')
        if y['status']!='selected' or not model.startswith('V12 '):continue
        model=json.loads(model[4:])
        if model['kind']=='Diversify':
            starts[e['actor'],model['sector'],model['at']]=model
    for (actor,sector,t),proposal in sorted(starts.items()):
        site=min((p for p in sites if int(p['actor'])==actor and p['sector']==sector and int(p['start'])>=t),
                 key=lambda p:int(p['start']),default={})
        earlier=[w for w in d['industrial']['windows'] if w['endTick']<=t]
        usage={}
        if earlier:
            prev=earlier[-1]
            a=prev['actors'][str(actor)]
            existing={int(p['plant'])for p in sites if p['sector']==sector}
            peers=[p for p in prev['production'].values() if p['enterprise'] in existing]
            usage=dict(travel=a['ownerTravelTicks'],idle=a['ownerIdleTicks'],priorSupply=len(peers),
                priorWork=sum(x['advanced']for x in peers),priorLine=sum(x['lineTicks']for x in peers),
                priorOutput=sum(x['output']for x in peers),labourPool=prev['unemployedTicks']/1000)
        out['entries'].append(dict(world=world,actor=actor,plan=t,sector=sector,recipe=proposal['recipe'],
            cash=proposal['startedWith']/100,capital=proposal['cost']/100,reserve=proposal['reserve']/100,
            owner=proposal['owner'],ready=proposal['ready'],demand=proposal['demand'],batches=proposal['batches'],
            increment=proposal['increment']/100,horizon=proposal['horizon'],payback=proposal['payback'],
            commissioned=site.get('start',''),plant=site.get('plant',''),load=site.get('load',''),output=site.get('units',''),**usage))
    for plant in sites:
        actor,sector,key=int(plant['actor']),plant['sector'],int(plant['plant'])
        ss=[p for p in sites if int(p['actor'])==actor and p['sector']==sector]
        group=sum((v for (a,i),v in settled.items()if a==actor and sectors.get(i)==sector),Counter())
        product={i:v['units'] for (a,i),v in made.items() if a==actor and sectors.get(i)==sector}
        group_made=sum((settled[actor,i]for i in product),Counter())
        x=totals[key]
        out['sites'].append(dict(world=world,plant=key,actor=actor,start=plant['start'],level=plant['level'],
            sector=sector,load=plant['load'],line=plant['line'],output=plant['units'],**dict(x),
            unique=len(ss)==1,assortment=product if len(ss)==1 else '',
            paidUnitsOfProducts=group_made['sold']if len(ss)==1 else '',
            paidProducts=group_made['paid']/100 if len(ss)==1 else '',
            soldByOwner=group['sold']if len(ss)==1 else '',paidByOwner=group['paid']/100 if len(ss)==1 else '',
            b2bByOwner=group['b2b']/100 if len(ss)==1 else ''))


if __name__=='__main__':
    out=defaultdict(list)
    for name in sys.argv[2:]:
        inspect(Path(name),out)
    for k,v in out.items(): save(Path(sys.argv[1]),k,v)

"""Материалы E6.12. Проверка событий и интегралов, затем сравнительные таблицы."""
from collections import Counter, defaultdict
from pathlib import Path
import csv
import json
import sys

from analyze import HERE
from portfolio import read, rows, market, window, pct
from research_city_export import CityExport
from products import periods as product_periods

BASE=HERE.parent/'e6-11/data'
HISTORICAL={'G42':'A42','O42':'O42'}


def save(folder,name,records):
    records=list(records)
    if not records:
        return
    folder.mkdir(exist_ok=True,parents=True)
    with (folder/(name+'.csv')).open('w',newline='',encoding='utf-8') as stream:
        writer=csv.DictWriter(stream,fieldnames=list(dict.fromkeys(k for r in records for k in r)),lineterminator='\n')
        writer.writeheader()
        for row in records:
            writer.writerow({k:json.dumps(v,ensure_ascii=False,separators=(',',':'),sort_keys=True)
                             if isinstance(v,(dict,list)) else v for k,v in row.items()})


def load(folder,name):
    f=folder/(name+'.csv')
    if not f.exists():
        return []
    with f.open(encoding='utf-8-sig') as stream:
        return list(csv.DictReader(stream))


def extra(path, derived):
    world=path.name
    out=derived/world
    data=path/'run'
    config=read(data/'resolved-settings.json')
    diag=read(data/'economy-diagnostics.json')
    state=read(data/'final-state.json')
    # В первых факторных вариантах паспорт сохранён до добавления
    # cityPolicy. Авторитетные настройки всегда присутствуют в самом мире.
    policy=read(data/'scenario.json')['economy']['industry']['city']['policy']
    if config.get('cityPolicy'):
        assert config['cityPolicy']['development']==policy['development']
    config['cityPolicy']=policy
    windows=diag['industrial']['windows']
    city=CityExport()
    changes=Counter()
    examples={}
    review_counts=Counter()
    purchase_records=[]
    channels={'ProductionCompleted':'units','ResidentPurchase':'resident','DurablePurchase':'resident',
              'ImportPurchased':'business','CapitalSaleSettled':'export','ProvincialOutputPurchased':'export',
              'MunicipalFood':'public','InstitutionPurchase':'public','ShelfChanged':'changes'}
    retail=defaultdict(Counter)
    for e in rows(data/'events.jsonl'):
        a=(e.get('actorId') or {}).get('value')
        city.event(e,a)
        if e['type'] in ('ResidentPurchase','DurablePurchase') and e['itemId'] in ('pastry','furniture','milk'):
            purchase_records.append(dict(world=world,actor=a,tick=e['tick'],item=e['itemId'],units=e['quantity'],
                minor=e['amountMinor'],channel=e['type'],source=e.get('reasonCode')))
        if a and (channel:=channels.get(e['type'])):
            box=retail[a,e['itemId']]
            box[channel]+=1 if channel=='changes' else e['quantity']
            if channel=='resident':
                box['residentMinor']+=e['amountMinor']
                box.setdefault('firstSale',e['tick'])
        if e['type'] in ('PopulationGrew','PopulationDeclined'):
            changes[e['tick']]+=e['quantity']*(1 if e['type']=='PopulationGrew' else -1)
    reviews=Counter()
    for r in rows(data/'decision-journal.jsonl'):
        d=r['data']
        action=d['action']
        if action in ('Trial','StockShelf','ShopReview','Capacity','FollowUp','PersonalTravel','ParallelTrial','Relist'):
            key=(action,d['reason'],d['status'])
            review_counts[window(r['firstTick']),d.get('item',''),action]+=r['repeats']
            if key not in examples or d.get('item') in ('pastry','furniture','lubricant') and examples[key]['item'] not in ('pastry','furniture','lubricant'):
                examples[key]=dict(world=world,id=r['id'],actor=r['actor'],tick=r['firstTick'],through=r['lastTick'],
                    item=d.get('item',''),action=action,status=d['status'],reason=d['reason'],details=d.get('details'))
        if d.get('item') and action in ('Trial','ShopReview','StockShelf','Relist'):
            counter=retail[r['actor'],d['item']]
            if d['reason']=='NoSlot':
                counter['noSlot']+=r['repeats']
                counter['noSlotTrial']+=int(action=='Trial')*r['repeats']
                counter['noSlotRows']+=int(action=='Trial')
            if action=='ShopReview':
                counter['reviews']+=r['repeats']
                if (d.get('details') or {}).get('currentRecipe') is False:
                    counter['otherRecipe']+=r['repeats']
        if d['reason']=='NoSlot' or action in ('ShopReview','FollowUp','Capacity','Vertical','Diversify',
            'PersonalTravel','UpgradeShop','Withdraw','ParallelTrial','Relist','Trial','StockShelf'):
            reviews[window(r['firstTick']),action,d['status'],d['reason']]+=r['repeats']
        if action in ('ShopReview','Trial','StockShelf','Relist','StockAhead','UpgradeShop'):
            city.decision(dict(actor=r['actor'],item=d.get('item'),action=action,status=d['status'],
                through=r['lastTick'],observations=r['repeats'],reason=d['reason']),d)
    save(out,'examples',examples.values())
    save(out,'purchases',purchase_records)
    save(out,'review-counts',(dict(world=world,start=t,item=i,action=k,observations=v)
        for (t,i,k),v in sorted(review_counts.items())))
    for inv in state['inventories']:
        for stock in inv['stock']+(inv.get('overflow') or []):
            box=retail[inv['ownerId']['value'],stock['itemId']]
            box['stock']+=stock['quantity']
            box['reserved']+=stock['reserved']
    save(out,'retail',(dict(world=world,actor=a,item=i,**{k:box[k] for k in (
        'units','business','resident','residentMinor','firstSale','public','export','changes',
        'stock','reserved','reviews','otherRecipe','noSlot','noSlotTrial','noSlotRows')})
        for (a,i),box in sorted(retail.items()) if box))
    save(out,'reasons',(dict(world=world,start=t,action=g,status=s,reason=r,observations=n)
        for (t,g,s,r),n in sorted(reviews.items())))
    raw={}
    city.output(lambda name,items,*_:raw.update({name:items}),diag,config,state,read(data/'fleet.json'))
    modes=any(x.get('travelModes') for w in windows for x in w['actors'].values())
    if not modes:
        for record in raw['handcart-usage']:
            for key in ('loadedTicks','emptyTicks','loadedLegs','unitsAtDeparture'):
                record[key]=None
    assert all(0<=r['occupiedTicks']<=r['slotTicks'] for r in raw['shelf-utilization'])
    assert all(r['occupied']<=r['slots'] for r in raw['shop-levels'])
    for name in ('owner-business-summary','handcart-usage','vehicle-usage','shop-levels','shelf-history',
                 'shelf-rotation','shelf-utilization','unsold-stock'):
        save(out,name,({**r,'world':world} for r in raw[name]))
    # Длинный ряд строится из завершённых интервалов. Не добавляем первый тик дважды.
    series=[]
    moves=[]
    prior=Counter()
    for period in load(out,'periods'):
        t=int(period['start'])
        end=int(period['end'])
        chunk=[w for w in windows if t<w['endTick']<=end]
        checks=[c for w in chunk for c in w['cityChecks']]
        reasons=Counter(c['reason'] for c in checks)
        assert {k:v for k,v in changes.items() if t<k<=end}=={c['tick']:c['change'] for c in checks if c['change']}
        pop=sum(w['populationTicks'] for w in chunk)
        mean=pop/(end-t)
        unemployed=sum(w['unemployedTicks'] for w in chunk)
        public=sum(w['publicStaffTicks'] for w in chunk)
        current=next(s['city'] for s in diag['community'] if s['tick']==end)
        assert current['error']==0 and current['residents']==checks[-1]['before']+checks[-1]['change']
        assert current['residents']==current['privateJobs']+current['unemployed']+sum(current['data']['jobs'])
        detail=current['data']
        gross=Counter(income=current['income'],tax=current['tax'],funded=current['funded'],
                      remote=detail['salary'][0],municipalPay=sum(detail['salary'][1:]),
                      durables=detail['facts']['durablePaid'])
        for p in detail['consumers']['totals']:
            gross.update({k:p[k] for k in ('demand','localUnits','importUnits','noMoney','noStock','tooDear')})
        support=detail['facts']['procurement']['facilities']
        for field in ('demand','local','imported'):
            gross['civic'+field.title()]=sum(x[field] for x in support)
        increment=gross.copy()
        increment.subtract(prior)
        prior=gross
        attrs=('income','tax','funded','remote','municipalPay','durables')
        assert all(w['living']['errorMinor']==0 for w in chunk)
        activity={k:sum(w['living'][k] for w in chunk) for k in (
            'vehicleTicks','activeVehicleTicks','manualLegs','delegatedLegs','emptyLegs','volumeTicks','capacityTicks')}
        activity['firstVehicleTick']=min((w['living']['firstVehicleTick'] for w in chunk if w['living'].get('firstVehicleTick')),default=None)
        activity['fundedVacancies']=round(sum(w['fundedVacancyTicks'] for w in chunk)/(end-t),3)
        arrivals=sum(max(0,c['change']) for c in checks)
        departures=sum(max(0,-c['change']) for c in checks)
        assert checks[0]['before']+arrivals-departures==current['residents']
        local=increment['localUnits']
        series.append(dict(world=world,start=t,end=end,**activity,residents=current['residents'],populationTicks=pop,
            meanPopulation=mean,arrivals=arrivals,departures=departures,maximum=checks[-1]['maximum'],
            privateJobs=current['privateJobs'],publicJobs=sum(detail['jobs']),jobless=current['unemployed'],
            unemployedMean=unemployed/(end-t),publicMean=public/(end-t),employmentPct=pct(pop-unemployed,pop),
            savings=detail['living']['savings']/100,**{k:v/100 if k in attrs else v for k,v in increment.items()},
            localPct=pct(local,increment['demand']),coveredPct=pct(local+increment['importUnits'],increment['demand']),
            treasury=current['treasury']/100,checks=len(checks),lastRate=checks[-1]['rate'],reasons=reasons,
            lastFactors=detail['facts']['factors'],error=current['error']))
        for a in range(1,int(period['owners'])+1):
            values=Counter()
            goals=Counter()
            for w in chunk:
                stats=w['actors'][str(a)]
                values.update(stats.get('travelModes',{}))
                goals.update(stats.get('travelGoals',{}))
                values.update({k:stats[k] for k in ('ownerTravelTicks','ownerDrivingTicks','ownerIdleTicks','ownerHandlingTicks',
                                                    'ownerHarvestTicks','ownerSaleTicks','cartLoads','cartUnits') if k in stats})
            if modes:
                assert sum(values[k] for k in ('WalkLoaded','WalkEmpty','CartLoaded','CartEmpty','Machine','Car'))==values['ownerTravelTicks']
            if goals:
                assert sum(goals.values())==values['ownerTravelTicks']
            moves.append(dict(world=world,start=t,end=end,actor=a,goals=goals,**values))
    save(out,'city',series)
    save(out,'travel',moves)
    items=list(product_periods(path,world))
    for r in load(out,'periods'):
        block=[x for x in items if x['start']==int(r['start'])]
        for field in ('units','resident','municipal','export','tech','households','public','business'):
            total=sum(x[field if field=='units' else field+'Minor'] for x in block)
            assert total==round(float(r[field])*(1 if field=='units' else 100)),(world,field,total,r[field])
    save(out,'products',items)
    print(world,series[-1]['residents'],len(raw['shelf-rotation']),len(items),flush=True)


def collect(dest, folders):
    tables=defaultdict(list)
    for name in ('periods','products','facilities','portfolio','speed','b2b-by-pair','runs','builds'):
        tables[name].extend(dict(r,world=HISTORICAL[r['world']]) for r in load(BASE,name) if r['world'] in HISTORICAL)
    for folder in folders:
        for name in ('periods','products','facilities','portfolio','speed','b2b-by-pair','runs','builds','city','travel',
                     'shop-levels','shelf-utilization','handcart-usage','vehicle-usage','owner-business-summary','unsold-stock','reasons','retail'):
            tables[name].extend(load(folder,name))
        if folder.name=='H42':
            for name in ('shelf-history','shelf-rotation','examples','purchases','review-counts'):
                tables[name].extend(load(folder,name))
    city={(r['world'],r['end']):float(r['meanPopulation']) for r in tables['city']}
    for r in tables['periods']:
        w,end=r['world'],int(r['end'])
        n=int(r['owners'])
        mean=220 if w in HISTORICAL.values() else city[w,r['end']]
        r.update(meanPopulation=mean,paidPerOwner=round(float(r['paid'])/n,4),
                 after=round(float(r['operating'])-float(r['investment']),2))
        for key in ('paid','resident','internal','operating','households','business','b2b','export'):
            r[key+'PerResident']=round(float(r[key])/mean,5)
        part=[p for p in tables['periods'] if p['world']==w and int(p['end'])<=end]
        total=lambda k:round(sum(float(p[k]) for p in part),2)
        box={k:total(k) for k in ('paid','internal','resident','municipal','b2b','business','households','public',
                                   'export','tech','operating','investment','units','work','line','travel','manualInput','truckInput')}
        pairs=[{**x,'minor':int(x['minor']),'payments':int(x['payments']),'units':int(x['units'])}
               for x in tables['b2b-by-pair'] if x['world']==w and int(x['end'])<=end]
        assert round(box['b2b']*100)==sum(x['minor'] for x in pairs),(w,end)
        assert abs(box['paid']-box['internal']-box['export']-box['tech'])<0.005
        basis=sum(float(x['meanPopulation']) for x in part)/len(part)
        plants=[x for x in tables['facilities'] if x['world']==w and int(x['start'])<=end]
        duplicate=Counter((x['actor'],x['sector']) for x in plants)
        goods=[x for x in tables['products'] if x['world']==w and int(x['end'])<=end]
        tables['cumulative'].append(dict(world=w,end=end,**box,**market(pairs),owners=n,
            meanPopulation=round(basis,5),paidPerResident=round(box['paid']/basis,5),
            residentPerResident=round(box['resident']/basis,5),operatingPerResident=round(box['operating']/basis,5),
            after=round(box['operating']-box['investment'],2),plants=r['plants'],extraSameSector=len(plants)-len(duplicate),
            ownersWithRepeat=len({a for (a,_),count in duplicate.items() if count>1}),never=r['never'],
            residentItems=len({x['item'] for x in goods if int(x['resident'])>0}),
            soldItems=len({x['item'] for x in goods if any(int(x[k]) for k in ('resident','municipal','export','tech'))}
                          |{x['item'] for x in pairs}),share=pct(box['internal'],box['paid']),
            load=pct(box['work'],box['line']),travelPct=pct(box['travel'],end*n),
            automaticPct=pct(box['truckInput'],box['truckInput']+box['manualInput']),
            perMinute=round(60*box['operating']/(n*end),4),treasury=r['treasury']))
    for name,records in tables.items():
        save(dest,name,records)


if __name__=='__main__':
    args=list(map(Path,sys.argv[2:]))
    if sys.argv[1]=='derive':
        for path in args[1:]:
            extra(path,args[0])
    elif sys.argv[1]=='collect':
        collect(args[0],args[1:])
    else:
        raise SystemExit('derive DERIVED RUNS/... или collect DATA DERIVED/...')

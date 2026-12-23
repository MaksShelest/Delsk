"""S6. Нецелочисленные оценки отделены от смет на целые партии и физических проб."""
from collections import defaultdict
from math import ceil
from pathlib import Path
import sys
from audit import SEEDS, read, rows, write
from research_chains import Chains

GROUPS = ('bread','milk cheese curd cream','pastry','furniture box','','plank wood cement glass window','electronics spare')


def split(amount,weights):
    cycle=sum(weights)
    counts=[0]*len(weights)
    for i in range(1,amount%cycle+1):
        counts[max(range(len(counts)), key=lambda j:i*weights[j]-counts[j]*cycle)] += 1
    return [n+amount//cycle*w for n,w in zip(counts,weights)]


def population(d,dest):
    rules=d['economy']
    p=rules['industry']
    policy=p['city']
    budget=rules['cityDemand']
    basket=policy['consumer']['basket']
    horizon=6000
    period=budget['periodTicks']
    baseline=round(read(dest/'observed.json')['meanMinor']['netIncome'])
    price={i['id']:i['basePriceMinor'] for i in d['items']}
    series=[]
    for n in (80,160,320,640):
        jobs=[(n*p[k+'Percent']+50)//100 for k in ('remote','office','utility','social')]
        demand={x['item']:ceil(n*x['unitsPerHundred']/100)*(horizon//period//x['interval']) for x in basket}
        cost=sum(price[k]*q for k,q in demand.items())
        if n==80:
            assert sum(demand.values())==3456
        for funding,income in [('fixed',baseline),('scaled',round(n*baseline/80))]:
            funded=income*budget['wagePercent']//100
            # В 1.14 в медицинской группе нет продуктов.
            all_groups=split(funded,[policy['food']+policy['health'],policy['household'],0,policy['repair'],policy['other']])
            funds=split(all_groups[0],[p['bread'],p['dairy'],p['pastry']])+all_groups[1:]
            for item,units in demand.items():
                k=next(i for i,group in enumerate(GROUPS) if item in group.split())
                recipes=[r for r in d['recipes'] if r['outputItem']==item and '_v' not in r['id']]
                paid=min(units,funds[k]//price[item])
                batch=recipes[0]['outputQuantity'] if recipes else None
                capacity=(horizon//recipes[0]['fullStaffTicks'])*batch if recipes else None
                series.append(dict(population=n,funding=funding,income=income,privatePool=n-sum(jobs),
                    publicJobs=jobs,spending=funded,baseBasket=cost,item=item,group=k,demand=units,
                    sharedWallet=funds[k],atBaseAlone=paid,batches=paid//batch if batch else None,
                    maxFullLines=round(paid/capacity,5) if capacity else None))
    write(dest/'population.csv',series)


def supply(d,geo,terms,dest):
    rows_out=[]
    for machine in d['equipmentTypes']:
        m=machine['levels'][0]
        for x in m['outputByResource']:
            item=x['itemId']
            sites=[s['rules'] for s in d['resourceNodes'] if s['itemId']==item]
            row=geo[item]
            source=next(s['rules'] for s in d['resourceNodes'] if s['itemId']==item and s['position']==row['b'])
            def possible(s):
                return s['capacity']+(1000//s['regenerationTicks'])*s['regenerationQuantity']
            top=1000//m['cycleTicks']*x['quantity']
            rows_out.append(dict(item=item,sites=len(sites),maxAll=sum(map(possible,sites)),maxOne=possible(source),
                 renewalPer1000=round(1000*source['regenerationQuantity']/source['regenerationTicks'],2),
                 handCeiling=1000//d['harvestTicksPerUnit'],machine=top,singleBound=min(top,possible(source)),
                 cells=row['cells'],walk=row['walk'],truck=row['freight'],crew=m['minimumCrew'],storage=m['storageCapacity'],
                 rig=m['priceMinor'],rights=source['purchasePriceMinor'],importMinor=terms[item],
                 wage=m['wageMinor'],wageFloor=round(m['minimumCrew']*m['wageMinor']*m['cycleTicks']/x['quantity'],3)))
    write(dest/'resources.csv',rows_out)


def production(d,geo,terms,model,dest):
    hand=d['economy']['handling']['personalVolumePerTick']
    cap=d['economy']['enterpriseSupply']['cartCapacity']
    rules=d['economy']['development']
    demand={r['item']:r['demand'] for r in rows(dest/'population.csv') if r['population']=='80' and r['funding']=='fixed'}
    raw={x['itemId'] for x in d['resourceNodes']}
    prices={x['id']:x['basePriceMinor'] for x in d['items']}
    resources={r['item']:r for r in rows(dest/'resources.csv')}
    truck=next(t for t in d['economy']['fleet']['models'] if t['id']=='sputnik20')
    truck_cap=truck['capacityVolume']
    handling=truck['handlingMax']
    items=model.volume
    pubs=defaultdict(list)
    for r in rows(dest/'market.csv'):
        pubs[r['item']].append(r)
    lines=[]
    for r in d['recipes']:
        plant,level,version=model.installation(r)
        if version['version']!=1:
            continue
        ingredient={x['itemId']:x['quantity'] for x in r['inputs']}
        item=r['outputItem']
        out=r['outputQuantity']
        duration=r['fullStaffTicks']
        count=1000//duration
        wage,energy,pack,wear=model.operations(r)
        purchase=sum(q*terms[i] for i,q in ingredient.items())
        active=ceil(.8*1000/duration)
        incoming=outgoing=trips=0
        freight=0
        for i,q in ingredient.items():
            source=geo[i] if i in raw else geo['buyer-port']
            total=q*active
            size=total*items[i]
            legs=ceil(total/(cap//items[i]))
            # Целые рейсы по одному товару, возврат порожняком, совмещения нет.
            trips+=legs
            work=total*d['harvestTicksPerUnit'] if i in raw else ceil(size/hand)
            incoming+=2*legs*source['walk']+ceil(size/hand)+work
            if source['freight'] is None:
                freight=None
            elif freight is not None:
                freight+=2*ceil(total/(truck_cap//items[i]))*source['freight']+2*ceil(size/handling)
        loads=ceil(active*out/(cap//items[item]))
        def delivery(key):
            return 2*loads*geo[key]['walk']+2*ceil(active*out*items[item]/hand)
        outgoing=delivery('buyer-port')
        retail=delivery('buyer-shop')
        if freight is not None:
            freight+=2*ceil(active*out/(truck_cap//items[item]))*geo['buyer-port']['freight']+2*ceil(active*out*items[item]/handling)
        k=level['level']
        xp=next(m['xpPerUnit'] for g in rules['industries'] for m in g['products'] if m['recipeId']==r['id'])
        bids=pubs[item]
        # При настоящем старте не суммировать эти границы по конкурирующим линиям.
        resident=int(demand.get(item,0))
        # Одинаковые с эталонным участки. Без конкуренции и времени установки.
        rigs={i:ceil(q*active/int(resources[i]['singleBound'])) for i,q in ingredient.items() if i in raw}
        machine_cost=sum(n*(int(resources[i]['rig'])+int(resources[i]['rights'])) for i,n in rigs.items())
        drivers=ceil(freight/1000) if freight else None
        # Разрешаем весь опубликованный объём одного мира, любую дату исполнения,
        # потолок цены горожан и нулевые расходы. Перепродажи внутри города исключены.
        cap_price=ceil(prices[item]*d['economy']['cityDemand']['pricePercent']/100)
        unconstrained=resident*cap_price+max((int(b['grossCeiling']) for b in bids),default=0)
        expansion=rules['expansionXp'][k-2] if k>1 else 0
        fixed=model.invest(plant['levels'][:k])+6*d['plots'][next(j for j,p in enumerate(d['plots'])
            if p['position']==geo['plant-shop']['a'])]['priceMinor']+model.cart
        lines.append(dict(recipe=r['id'],product=item,industry=plant['id'],level=k,xpGate=expansion,
            xpBatch=xp*out,fullStaff=r['requiredStaff'],minimum=r['minimumStaff'],duration=duration,
            batch=out,fullBatches=count,fullUnits=count*out,inputsPerBatch=ingredient,
            wage=wage,energy=energy,packing=pack,wear=wear,importBasket=purchase,
            openingBase=fixed,working=purchase+wage+energy+pack,inputStore=level['inputCapacity'],
            outputStore=level['outputCapacity'],targetBatches=active,inputTrips=trips,outputTrips=loads,
            inboundTicks=incoming,exportTicks=outgoing,shopTicks=retail,remaining=1000-incoming-outgoing,
            truckWork=freight,truckEstimate=drivers,
            rigs=rigs,rigAndLand=machine_cost,truckPrice=drivers*truck['priceMinor'] if drivers else None,
            cityUnits6000=resident,cityCeiling=cap_price,marketGrossBound=unconstrained,
            maxOrders6000=max([int(b['offered']) for b in bids],default=0),
            bidCeiling=max([int(b['high']) for b in bids],default=0)))
    assert len(lines)==34
    write(dest/'capacity.csv',lines)
    return lines


def band(q, outside, cost, buyer, response, local, tax=1):
    # Минимальная целая цена, сохраняющая нетто-альтернативу. Налог с нулевым остатком.
    net=max(0,outside,cost)+local
    minimum=max(1,ceil(((net-1)*100+1)/(q*(100-tax))))
    maximum=(buyer-response)//q
    return minimum,maximum


def intervals(d,geo,terms,control,capacity,dest):
    bids=defaultdict(list)
    for offer in control['capitalOffers']:
        if offer['createdTick']==0:
            bids[offer['itemId']].append(offer)
    imports={i['itemId']:i['package'] for i in d['economy']['productionContent']['imports']}
    resources={r['item']:r for r in rows(dest/'resources.csv')}
    policy=d['economy']['industry']
    volume={i['id']:i['unitVolume'] for i in d['items']}
    raw={x['itemId'] for x in d['resourceNodes']}
    costs={}
    for c in capacity:
        cost=c['working']+c['wear']
        costs[c['product']]=min(costs.get(c['product'],10**12),ceil(cost/c['batch']))
    def net(gross):
        return gross-gross*policy['city']['enterpriseTax']//100
    def ticks(item,q,route,carry=50):
        size=q*volume[item]
        return 2*ceil(q/(carry//volume[item]))*geo[route]['walk']+2*ceil(size/10)
    windows=[]
    for r in capacity:
        for i,need in r['inputsPerBatch'].items():
            offers=sorted(bids[i],key=lambda x:-x['unitPriceMinor'])
            price=offers[0]['unitPriceMinor'] if offers else 0
            limit=sum(x['originalQuantity'] for x in offers)
            def value(q):
                gross=0
                for offer in offers:
                    units=min(q,offer['originalQuantity'])
                    gross+=units*offer['unitPriceMinor']
                    q-=units
                return net(gross)
            cases=[(0,0,2,'new'),(20,0,2,'new'),(0,25,2,'new'),(0,0,10,'new'),(0,0,2,'surplus')]
            if i in raw:
                cases.append((0,0,2,'rig'))
            for extra,wait,w,mode in cases:
                valid=[]
                opening=None
                # До двух рейсов или полного комплекта. Параметр w — цена тика, не проводка.
                for q in range(1,max(need,2*(50//volume[i]))+1):
                    sell=ticks(i,q,'plant-shop')+extra
                    buy=ticks(i,q,'buyer-shop')+extra+wait
                    ship=ticks(i,q,'plant-port')+5
                    alt=value(q)-w*ship
                    make=w*(ticks(i,q,i)+2*q) if i in raw else costs.get(i,terms[i])*q
                    port=terms[i]*q+w*ticks(i,q,'buyer-port')
                    # Для сырья всегда рассматриваем ручное снабжение. Для входа своего
                    # профиля — также полную серию при свободном собственном цехе.
                    opts={'import':port}
                    if i in raw:
                        opts['hand']=make
                    for a in capacity:
                        if a['industry']==r['industry'] and a['product']==i and a['level']<=r['level']:
                            opts['integrate']=ceil(q/a['batch'])*(a['working']+a['wear'])+2*w*ceil(q*volume[i]/10)
                    ceiling=min(opts.values())
                    if mode=='surplus':
                        make=0
                    if mode=='rig':
                        # Стоимость уже установленной машины без амортизации, доставка с узла.
                        make=ceil(q*float(resources[i]['wageFloor']))+w*ticks(i,q,i)
                    low,high=band(q,alt,make,ceiling,w*buy,w*sell,policy['city']['businessTax'])
                    # Защита от убыточной переработки, реализация ВСЕГО выхода по базе условна.
                    downstream=net(r['batch']*next(x['basePriceMinor'] for x in d['items'] if x['id']==r['product']))
                    spare=downstream-(r['working']+r['wear']-need*terms[i])
                    max_use=(spare*q//need-w*buy)//q
                    high=min(high,max_use)
                    if high>=low and q>=need:
                        valid.append(q)
                    if q==need:
                        opening=dict(bid=price,available=limit,importPrice=terms[i],package=imports[i],trips=ceil(q/(50//volume[i])),bestBuy=min(opts,key=opts.get),
                            saleTicks=sell,buyTicks=buy,exportTicks=ship,exportNet=alt,sourceCost=make,
                            terminal=port,alternative=ceiling,avoidedIdleCeiling=max(0,spare),
                            low=low,high=high,width=high-low+1 if high>=low else 0,slack=(high-low)*q)
                windows.append(dict(recipe=r['recipe'],item=i,units=need,mode=mode,delay=wait,extra=extra,tickValue=w,
                    **(opening or {}),minLot=min(valid,default=None),lots=len(valid)))
    write(dest/'intervals.csv',windows)


def price_test(dest):
    firms={(r['run'],int(r['actor'])):r for r in rows(dest/'firms.csv')}
    trades=rows(dest/'trades.csv')
    result=[]
    for seed in SEEDS:
        for s in (3,5):
            run=f'City{s}-{seed}'
            deals=[x for x in trades if x['run']==run and x['item']=='flour']
            assert len({(x['seller'],x['buyer']) for x in deals})==1
            seller,buyer=int(deals[0]['seller']),int(deals[0]['buyer'])
            q=sum(int(x['units']) for x in deals)
            paid=sum(int(x['gross']) for x in deals)
            assert paid==q*158
            for key in ('afterGrants','beforeInvestment','capitalExSupport'):
                def delta(i):
                    return int(firms[run,i][key])-int(firms[f'D-{seed}',i][key])
                # Сдвиг нетто с точностью до 1 сотой из-за налогового остатка.
                # В пользу продавца оставляем запас в одну сотую.
                low=max(1,ceil((paid*99-100*delta(seller)+100)/(99*q)))
                high=(paid+delta(buyer))//q
                result.append(dict(run=run,criterion=key,seller=seller,buyer=buyer,units=q,payments=len(deals),
                    gross=paid,sellerChange=delta(seller),buyerChange=delta(buyer),low=low,high=high,
                    included=low<=158<=high,nonempty=low<=high))
    write(dest/'prices.csv',result)


def main(series, experiments, dest):
    d=read(experiments/'catalog.json')
    geo={r['item']:r for r in read(experiments/'geometry.json')}
    write(dest/'paths.csv',list(geo.values()))
    terms={r['itemId']:r['unitPriceMinor'] for r in read(experiments/'terms.json')}
    model=Chains(read(series/'profiles/real-v1-14.json'))
    population(d,dest)
    supply(d,geo,terms,dest)
    capacity=production(d,geo,terms,model,dest)
    intervals(d,geo,terms,read(series/'run-D-42/run/final-state.json'),capacity,dest)
    price_test(dest)


if __name__=='__main__':
    main(*map(Path,sys.argv[1:]))

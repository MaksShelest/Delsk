"""Ограничения рынка и сравнение вложений. На входе законченные миры, без новых тиков."""
from collections import Counter
import csv
from math import floor, inf
from pathlib import Path
import sys
from balance import Model, PRODUCTS, DOC, parts, read, table
from statistics import median


def market(path):
    scenarios = read(path/'scenario.json')
    starters = Counter(p['industryId'] for p in read(path/'opening.json')['people'])
    demand, values, fields, renewable = Counter(), Counter(), Counter(), Counter()
    for period in read(path/'capital-demand.json')['periods']:
        assert period['orderedBaseMinor']<=period['targetBaseMinor']
        if period['tick']>=6000:
            continue
        for row in period['goods']:
            demand[row['itemId']] += row['demandQuantity']
            values[row['itemId']] += row['demandQuantity']*row['unitPriceMinor']
    for node in scenarios['resourceNodes']:
        rule = node['rules']
        item = node['itemId']
        fields[item] += rule['capacity'] + (6000//rule['regenerationTicks'])*rule['regenerationQuantity']
        renewable[item] += 1000*rule['regenerationQuantity']/rule['regenerationTicks']
    return starters, demand, values, fields, renewable


def limits(model,path):
    starters, demand, price, fields, renewable = market(path)
    for k,row in model.rows.items():
        # Пять рабочих на цех. Остальные девять могут заниматься подвозом, добычей и т. п.
        staff = max((i for i,x in enumerate(row['staff']) if x['n']<=5),default=None)
        if staff is None:
            raise ValueError('Не хватает людей даже для минимального штата '+k)
        x = model.estimate(k,'manual',staff=staff,delay=5,fill=.5)
        item,n = x['product'],x['quantity']
        suppliers = max(1,starters[x['sector']])
        material = {j:q for j,q in x['inputs'].items() if j in model.resources}
        resource = min((fields[j]/q/6/suppliers for j,q in material.items()),default=inf)
        renewal = min((renewable[j]/q/suppliers for j,q in material.items()),default=inf)
        price_mean = price[item]/max(1,demand[item])
        available = model.world['startingCashMinor']-6000
        # Смета уже введённого цеха с тележкой. Все покупные входы по цене терминала.
        bounds = dict(cycle=x['capacity1000'],resources=resource*n,demand=demand[item]/6/suppliers,
                      cash=inf if x['working']<=available else 0)
        bound = min(bounds,key=bounds.get)
        ceiling = min(bounds.values())
        whole = floor(ceiling*6/n)
        rate = whole/6
        net = n*price_mean*(1-model.tax)-x['cost']
        # Постоянная часть износа за неиспользованное время.
        result = rate*net - max(0,1000-rate*x['span'])*20*model.service(k)
        rates = dict(work=x['cycle'],owner=x['ownerTicks'],imports=n*1000/x['importCap1000'] if x['importCap1000'] else 0)
        if bound=='cycle':
            bound = max(rates,key=rates.get)
        yield dict(profile=model.id,run=path.parent.name,recipe=k,sector=x['sector'],people=x['staff'],
            equipment=x['equipment'],working=x['working'],cash=available,competitors=suppliers,
            nominal=x['nominal1000'],fullStaffCart=model.estimate(k,'manual')['capacity1000'],
            extract=x['extractionTicks'],travel=x['travel'],load=x['loading'],unload=x['unloading'],
            inbound=x['inboundTicks'],cycle=x['cycle'],inputVol=x['inVolume'],outVol=x['volume'],span=x['span'],
            beforeMarket=bounds['cycle'],terminal=x['importCap1000'],orders=bounds['demand'],weightedBid=price_mean,
            stockCap=None if resource==inf else resource*n,renewCap=None if renewal==inf else renewal*n,
            limiting=bound,units1000=rate*n,replenishedOnly=min(renewal*n,ceiling),profit1000=result,
            profitable=net>0 and whole>0)


def industries(m):
    measurements = []
    for ind in PRODUCTS:
        k = ind['recipeId']
        x = m.estimate(k,'mixed')
        y = m.estimate(k,'import')
        measurements.append(dict(profile=m.id,sector=x['sector'],recipe=k,base=not ind.get('advanced',False),
            unit=x['unitCost'],local=m.estimate(k,'local')['unitCost'],importCost=y['unitCost'],price=x['price'],
            paidMargin=y['operating'],units1000=x['capacity1000'],profit1000=x['profit1000'],returnPct=x['return1000']*100,
            capital=x['capital'],time=x['ownerTicks'],payback=x['payback']))
    for k in ('profit1000','returnPct'):
        middle = median(x[k] for x in measurements if x['base'])
        for x in measurements:
            x[k+'DevPct'] = 100*(x[k]/middle-1)
    return measurements


def metrics(x, demand):
    if not x:
        return (0,)*5
    n = min(demand,x['capacity1000'],x['fieldCap'])/x['quantity']
    idle = max(0,1000-n*x['span'])*x['idleRate']
    return n*x['quantity'],n*x['operating']-idle,n*x['ownerTicks'],n*x['personTicks'],n*x['afterTaxCost']+idle


def invest(m, market_data):
    starters, orders, _, fields, _ = market_data
    vehicles = [v for v in m.rules['fleet']['models'] if not v.get('equipmentTypeId') and not v['materialsOnly']]
    supply = m.rules['enterpriseSupply']
    for ind in PRODUCTS:
        k,sector = ind['recipeId'],ind['industryId']
        b = m.buildings[sector]
        recipe = m.recipes[k]
        typical = orders[recipe['outputItem']]/6/max(1,starters[sector])
        automatic = dict(mechanized=True,vehicle=m.truck)
        def comparisons(name,asset,before,after,extra=0,other=k,share=False):
            for mode,limit,factor in [('orders',typical,1),('weak',typical/2,1),('inputs+20',typical,1.2),('capacity',inf,1)]:
                def estimate(options, key):
                    if options is None:
                        return None
                    x = m.estimate(key,'manual',raw_factor=factor,**options)
                    # При механизации куплен один источник на вид сырья, без перестановки.
                    def stock(i):
                        if options.get('mechanized'):
                            site = m.resources[i]['private']
                            return site['capacity'] + (6000//site['regenerationTicks'])*site['regenerationQuantity']
                        return fields[i]/max(1,starters[sector])
                    x['fieldCap'] = min((stock(i)*x['quantity']/q/6 for i,q in x['inputs'].items()
                                         if i in m.resources),default=inf) if mode!='capacity' else inf
                    return x
                old = estimate(before,k)
                new = estimate(after,other)
                # Второй цех может сбыть только остаток спроса после первого.
                a,p,t,l,c = metrics(old,limit)
                u,z,h,w,j = metrics(new,max(0,limit-a) if share else limit)
                if share:
                    u,z,h,w,j = u+a,z+p,h+t,w+l,j+c
                working = max(0,new['working']-(old['working'] if old and not share else 0))
                cost = asset+extra+working
                delta = round(z-p,8)
                yield dict(project=name,recipe=k,case=mode,asset=asset,other=extra,working=working,total=cost,
                    oldUnits=a,newUnits=u,added=u-a,oldProfit=p,newProfit=z,delta=delta,expenseChange=j-c,
                    ownerSaved=t-h,laborSaved=l-w,breakEven24k=cost/24,breakEven60k=cost/60,
                    minLoad24Pct=100*cost/(24*delta) if delta>0 else None,
                    payback=1000*cost/delta if delta>0 else None)
        yield from comparisons('cart',supply['cartPriceMinor'],dict(capacity=m.world['personalInventoryCapacity']),{})
        for vehicle in vehicles:
            # Для сравнения техники оставляем источник тем же. Ручная добыча из кабины запрещена.
            yield from comparisons(vehicle['id'],vehicle['priceMinor'],dict(mechanized=True),
                                   dict(mechanized=True,vehicle=vehicle,self_drive=True))
        # Собственник уже за рулём. Для обычной грузовой машины автоматический маршрут требует водителя.
        yield from comparisons('route',0,dict(**automatic,self_drive=True),automatic)
        equipment = [m.mines[i][0]['priceMinor'] for i in parts(recipe,'inputs') if i in m.mines]
        rights = sum(m.resources[i]['private']['purchasePriceMinor'] for i in parts(recipe,'inputs') if i in m.mines)
        if equipment:
            yield from comparisons('mine',sum(equipment),{},dict(mechanized=True),rights)
        yield from comparisons('level2',m.cost(b['levels'][1]),automatic,dict(**automatic,level_override=2))
        yield from comparisons('workshop',m.cost(b['workshopOutfit']),dict(**automatic,level_override=2),
                               dict(**automatic,level_override=2,lines=2))
        if k+'_v2' in m.recipes:
            version = k+'_v2'
            level = m.rows[version]['level']
            yield from comparisons('modernize',m.cost(m.content['modernizations'][0]),
                dict(**automatic,level_override=level),automatic,other=version)
        entry = m.estimate(k,'manual',**automatic)
        yield from comparisons('second',entry['start'],automatic,automatic,entry['equipment'],share=True)
        if ind.get('advanced'):
            yield from comparisons('newPlant',entry['start'],None,automatic,entry['equipment'])
    # Только реально потерянные сделки. При пустых полках полезный прирост равен нулю.
    for name in ('warehouse','shop'):
        b = m.buildings[name]
        for n in (0,1,5,20):
            item = 'plank'
            x = m.estimate('saw_planks')
            margin = m.base[item]*(1-m.tax)-x['unitCost']
            cost = m.cost(b['levels'][1])
            delta = n*margin
            yield dict(project=name,recipe='saw_planks',case='lost'+str(n),asset=cost,other=0,working=0,total=cost,
                oldUnits=0,newUnits=n,added=n,oldProfit=0,newProfit=delta,delta=delta,expenseChange=n*(m.base[item]-margin),
                ownerSaved=-x['ownerTicks']*n/x['quantity'],laborSaved=-x['personTicks']*n/x['quantity'],
                breakEven24k=cost/24,breakEven60k=cost/60,minLoad24Pct=100*cost/(24*delta) if delta else None,
                payback=1000*cost/delta if delta else None)


def roads(m):
    stage = m.rules['roads']['stages'][0]
    with (DOC/'data/city.csv').open() as city:
        peak = next(float(x['peakPasses']) for x in csv.DictReader(city) if x['run']=='G42')
    cost = m.cost(stage)+2*stage['ticks']*m.rules['roads']['wageMinor']
    for tariff in (1,1.5,2):
        for factor in (1,2,5,10):
            for aid in (0,.5):
                amount = cost*aid
                traffic = peak*factor
                gross = tariff*traffic
                take = gross*.70
                total = 250000+cost-amount
                yield dict(tariff=tariff,factor=factor,traffic6000=traffic,cost=cost,subsidy=amount,
                    builder6000=take,city6000=gross*.30-amount,cityWithPermit=gross*.30-amount+stage['priceMinor'],
                    stagePayback=(cost-amount)*6000/take,assetPayback=total*6000/take,
                    lanes60k=250000/(10*take-cost+amount) if 10*take>cost-amount else None,
                    fee50=50*tariff,feePerGravel5=10*tariff,feePerGravel50=tariff,
                    markup5Pct=1000*tariff/m.base['gravel'],markup50Pct=100*tariff/m.base['gravel'])


def changes(a,b):
    for group in ('base','vol','policy','recipes'):
        for k,old in getattr(a,group).items():
            new = getattr(b,group)[k]
            if new==old:
                continue
            if group=='recipes':
                if a.rows[k]['version']!=1:
                    continue
                old,new = [{i:r[i] for i in r if old[i]!=new[i]} for r in (old,new)]
            yield dict(group=group,key=k,before=old,after=new)
    yield dict(group='allocation',key='lotPercent',before=0,after=b.world['capitalDemand']['allocation']['lotPercent'])


if __name__=='__main__':
    root = Path(sys.argv[1])
    dest = DOC/'data'
    a,b = [Model(root/'profiles'/('real-v1-'+v+'.json'),{}) for v in ('10','11')]
    table(dest/'changes.csv',list(changes(a,b)))
    table(dest/'industries.csv',industries(a)+industries(b))
    table(dest/'limits.csv',list(limits(a,root/'R42/run'))+list(limits(b,root/'H42/run')))
    table(dest/'investments.csv',list(invest(b,market(root/'H42/run'))))
    table(dest/'roads.csv',list(roads(b)))

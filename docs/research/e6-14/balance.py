"""E6.14, этап A. python balance.py K42/run/scenario.json tables/K42 [L42/run/scenario.json]"""
from collections import Counter, defaultdict
from pathlib import Path
from math import ceil
import csv
import json
import sys

out = Path(__file__).parent/'data'
out.mkdir(exist_ok=True)
s = json.loads(Path(sys.argv[1]).read_bytes())
e = s['economy']
w = e['workshops']
city = e['industry']['city']
exchange = city['policy']['exchange']
supply = e['industry']['supply']
assert w['industrialPace']==4 and s['population']==220 and len(s['participants'])==11
items = {i['id']:i for i in s['items']}
prices = {i['itemId']:i['unitPriceMinor'] for i in e['productionContent']['imports']}
rules = {i['item']:i for i in exchange['lines']}
base = {r['id']:r for r in s['recipes']}
plants = {p['id']:p['levels'] for p in s['buildingTypes']}
products = {p['recipeId']:(i['id'],p) for i in e['development']['industries'] for p in i['products']}
porter = s['logistics']
rate = porter['wageMinor']*w['wagePercent']/100
cart = porter['cargoCapacity']
vol = {k:v['unitVolume'] for k,v in items.items()}
proposed = dict(vol,wood=6,stone=4,iron_ore=4,copper_ore=3,limestone=3,cement=4,bitumen=3,
                plank=3,steel=5,copper=3,gravel=2,wire=2,beam=7,steel_sheet=5,glass=5,concrete=7,
                asphalt=7,furniture=16,window=11,motor=11,conveyor=26,oil=3,coal=2,bauxite=4,
                plastic=2,aluminum=3,spare=2,drive=10)
test = dict(proposed,wood=8,stone=5,plank=4,gravel=3,steel=6,furniture=20)
def table(name,rows):
    with (out/(name+'.csv')).open('w',newline='') as f:
        writer=None
        for row in rows:
            if writer is None:
                writer=csv.DictWriter(f,fieldnames=row,lineterminator='\n')
                writer.writeheader()
            writer.writerow({k:round(v,4) if isinstance(v,float) else v for k,v in row.items()})

def cost(order):
    return sum(prices[k]*q for k,q in order.items())

def inputs(data):
    return Counter({i['itemId']:i['quantity'] for i in data})

def ingredients(k,variant):
    req=inputs(base[k]['inputs'])
    if k.startswith('make_electronics') and variant!='P4':
        req['controller']=req['board']=req['board']//2
    return req

def desc(data):
    return ' '.join(str(v)+'*'+k for k,v in sorted(data.items()))

def volume(order,size):
    return sum(size[k]*q for k,q in order.items())

def parameters(key,variant):
    name,_,version=key.partition('_v')
    r=base[name]
    t=r['fullStaffTicks']
    n=r['requiredStaff']
    if variant!='P4':
        scale=100 if products[name][0] in ('machinery','electronics') or t>22 else (
            170 if variant=='heavy' else 200 if t<=10 else 170 if t<=15 else 125)
        orig=t
        t=(t*scale+50)//100
        n=max(1,(orig*n+t//2)//t)
    return (t*{'':100,'2':450,'3':245}[version]+50)//100,n

def ticks(key,variant,level):
    return max(1,(parameters(key,variant)[0]*([0,100,74,55,43,33] if variant=='P4' else [0,100,77,59,45,33])[level]+50)//100)

def wages(t,n):
    return t*n*((5*10000+w['cyclePercent']//2)//w['cyclePercent'])*w['wagePercent']/10000

def recipes():
    for k,r in base.items():
        sector,p=products[k]
        row=dict(recipe=k,sector=sector,unlock=p['technologyLevel'],oldRaw=desc(inputs(r['inputs'])),raw=desc(ingredients(k,'P5')),output=r['outputItem'],
                 quantity=r['outputQuantity'],power=r['energyPerBatchMinor']/100)
        for v,size in [('P4',vol),('P5',proposed)]:
            times=[ticks(k,v,l) for l in range(1,6)]
            n=parameters(k,v)[1]
            if v=='P4': assert (times[0],n)==(r['fullStaffTicks'],r['requiredStaff'])
            inv=volume(ingredients(k,v),size)
            ov=r['outputQuantity']*size[r['outputItem']]
            b=plants[sector][p['technologyLevel']-1]
            assert inv<=b['inputCapacity'] and ov<=b['outputCapacity']
            row.update({v+'_'+key:value for key,value in dict(ticks='/'.join(map(str,times)),crew=n,
                       input=inv,output=ov,pay=wages(times[0],n)/100,
                       unit=(cost(ingredients(k,v))+r['energyPerBatchMinor']+wages(times[0],n))/100/r['outputQuantity']).items()})
        yield row

def trips(order,size,cap=cart,handling=10,road=40):
    count=duration=0
    for k,q in order.items():
        units=cap//size[k]
        if not units: return float('inf'),float('inf')
        full,last=divmod(q,units)
        count+=full+bool(last)
        duration+=full*(road+2*ceil(units*size[k]/handling))
        if last: duration+=road+2*ceil(last*size[k]/handling)
    return count,duration

def running(cap,n):
    # Как в Freight.Quote, по 20 клеток в каждом направлении.
    # Чувствительность к дороге с одним вкладом на клетку по всей длине.
    if cap==cart or not n: return 0,0
    rules=e['industry']
    pair=items['lubricant']['basePriceMinor']+items['spare']['basePriceMinor']
    wear=ceil(20*rules['vehicleUse']*pair/(100*rules['truckDistance']))
    fees=ceil(20*e['billing']['lightIncrementMinor']*(.8 if cap==36 else 1))
    return n*2*wear,n*2*fees

def vehicles():
    for k,q in [('milk',8),('wood',6),('wood',16),('stone',25),('plank',60),('conveyor',3)]:
        for v,size in [('P4',vol),('heavy',test),('P5',proposed)]:
            for cap,buy in [(cart,5),(36,190),(100,350),(180,1100)]:
                n,t=trips({k:q},size,cap,10 if cap==cart else 25,54 if cap==180 else 40)
                possible=n<float('inf')
                wear,fees=running(cap,n)
                paid=t*rate+wear+fees
                saved=(trips({k:q},size)[1]*rate-paid)/100 if possible else 0
                yield dict(variant=v,item=k,units=q,volume=q*size[k],cap=cap,buy=buy,crew=1,
                           trips=n if possible else '',ticks=t if possible else '',pay=t*rate/100 if possible else '',
                           wear=wear/100,road=fees/100,cost=paid/100 if possible else '',unit=paid/100/q if possible else '',
                           ordersToRecover=ceil((buy-5)/saved) if 0<saved<float('inf') else '')

market=defaultdict(Counter)
for fn in ['products','b2b-by-pair']:
    for a in csv.DictReader((Path(sys.argv[2])/(fn+'.csv')).open()):
        z=market[a['item']]
        for ch in (['resident','municipal','export','tech'] if fn=='products' else ['b2b']):
            z[ch]+=int(a['units' if ch=='b2b' else ch])
            z['money']+=int(a['minor' if ch=='b2b' else ch+'Minor'])
for k,z in market.items():
    z['sold']=sum(z.values())-z['money']
table('market', (dict(item=k,**{a:z[a] for a in ['resident','municipal','export','tech','b2b','sold','money']}) for k,z in sorted(market.items())))

def plans():
    for k in ['saw_planks','smelt_steel','crush_stone','mill_flour','bake_bread','make_cheese','make_lubricant','make_coke','assemble_motor','make_chip']:
        for l in [1,3,5]: yield l,{k:1}
    for l in [3,5]:
        yield l,dict(assemble_motor=1,assemble_conveyor=1)
        yield l,dict(make_chip=2,make_board=3,make_controller=12)
        yield l,dict(make_prochip=1)
        yield l,dict(make_spare=1,assemble_drive=3)
    for l in [4,5]:yield l,dict(make_chip=2,make_board=3,make_electronics=6)

population=Counter(x['sector'] for x in csv.DictReader((Path(sys.argv[2])/'facilities.csv').open()))
training={'machinery':[('assemble_motor',3),('assemble_conveyor',2)],
          'electronics':[('make_chip',5),('make_board',3),('make_controller',5)]}

def capital_cost(ls,sector,variant,size):
    fixed=6*e['industrialParcels']['researchCellMinor']+porter['purchasePriceMinor']
    attendance=practice=work=0
    stock=Counter()
    for b in ls:
        level=b['level']
        price=b['priceMinor']
        if variant!='P4' and level==1:
            price={'machinery':30000,'electronics':70000}.get(sector,price)
        order=inputs(b['materials'])
        duration=trips(order,size)[1]
        attendance+=duration
        work+=b['constructionTicks']
        fixed+=price+cost(order)+rate*duration
        if variant=='P4' or level>=len(ls) or level>len(training.get(sector,[])): continue
        key,n=training[sector][level-1]
        recipe=base[key]
        raw=Counter()
        for item,qty in ingredients(key,variant).items():
            owned=min(stock[item],qty*n)
            stock[item]-=owned
            if owned: attendance+=2*ceil(owned*size[item]/10)
            if owned<n*qty: raw[item]=n*qty-owned
        stock[recipe['outputItem']]+=recipe['outputQuantity']*n
        dt=ticks(key,variant,level)*n
        duration=trips(raw,size)[1]
        attendance+=duration
        work+=dt
        practice+=cost(raw)+rate*duration+wages(dt,parameters(key,variant)[1])+n*recipe['energyPerBatchMinor']
    return fixed,practice,attendance,work

def models():
    for variant,size in [('P4',vol),('heavy',test),('P5',proposed)]:
        previous={}
        for level,plan in plans():
            if variant!='P4' and 'make_electronics' in plan:
                plan=dict(make_chip=2,make_board=3,make_controller=6,make_electronics=6)
            sector=products[next(iter(plan))][0]
            ls=plants[sector][:level]
            setup,practice,attendance,work=capital_cost(ls,sector,variant,size)
            wear={k:level-i for i,k in enumerate(['plank','steel','lubricant','spare'][:level])}
            raw=Counter()
            made=Counter()
            time=pay=power=transfer=staff=0
            for k,n in plan.items():
                r=base[k]
                assert k in [ls[-1]['recipeId'],*ls[-1]['additionalRecipeIds']]
                dt=ticks(k,variant,level)*n
                time+=dt
                crew=parameters(k,variant)[1]
                staff=max(staff,crew)
                pay+=wages(dt,crew)
                power+=r['energyPerBatchMinor']*n
                for item,q in ingredients(k,variant).items():
                    if item in made:
                        made[item]-=n*q
                        transfer+=2*ceil(n*q*size[item]/10)
                    else:raw[item]+=n*q
                product=r['outputItem']
                made[product]+=n*r['outputQuantity']
            units=made[product]
            assert sum(made.values())==units
            row=rules[product]
            z=market[product]
            actual=z['money']/max(1,z['sold'])
            channels=[('K42',actual,z['sold']/70)]
            if population[sector]>1:
                channels.append(('K42site',actual,z['sold']/70/population[sector]))
            if sector in ['electronics','machinery']:
                changed=variant!='P4'
                if product in ['prochip','drive']:
                    chip=product=='prochip'
                    q=2 if chip or not changed else 3
                    channels.extend([('kit',(110000 if chip else 70000) if changed else (88000 if chip else 62000),q),
                                     ('part',(87500 if chip else 57500) if changed else (70000 if chip else 50000),q if changed else .5)])
                else:
                    price=((18500 if changed and product=='electronics' else items[product]['basePriceMinor'])*row['special']+50)//100
                    channels.append(('quota',price,row['limit']*11//10))
            for ch,price,quota in channels:
                for load in [30,50,60]:
                    potential=10*load/time*units
                    sold=min(quota,potential)
                    runs=sold/units
                    service=(1000+199*runs*time)/(200*supply['serviceTicks'])
                    parts=cost(wear)*service
                    # Консолидация до остатка периода, без смешивания артикулов.
                    def freight(order,runs,cap=cart):
                        order={k:ceil(runs*q) for k,q in order.items()}
                        return trips(order,size,cap,10 if cap==cart else 25)
                    ins,ti=freight(raw,runs)
                    outs,to=freight({product:1},sold,100 if size[product]>cart else cart)
                    serv,ts=trips(wear,size)
                    truck=size[product]>cart
                    dep,fees=running(100 if truck else cart,outs)
                    transport=rate*(ti+to+ts*service)+dep+fees
                    expenses=(cost(raw)+pay+power)*runs+parts+transport
                    tax=price*sold*city['enterpriseTax']/100
                    net=(price*sold-tax-expenses)*.0006
                    carriers=ceil((ti+ts*service+(0 if truck else to))/1000)
                    capital=setup+practice+(35000 if truck else 0)+porter['purchasePriceMinor']*max(0,carriers-1)
                    prior=previous.get((product,ch,load))
                    previous[product,ch,load]=(capital,net)
                    yield dict(variant=variant,sector=sector,level=level,item=product,channel=ch,load=load,lot=units,
                               ticks=time,raw=desc(raw),inVol=volume(raw,size),outVol=size[product]*units,crew=staff,
                               materials=cost(raw)/100,wages=pay/100,energy=power/100,maintenance=parts/100,
                               freight=transport/100,porterCount=carriers,inTrips=ins,outTrips=outs,
                               inStore=ls[-1]['inputCapacity'],outStore=ls[-1]['outputCapacity'],
                               feasible=carriers<=supply['living']['maxPorters'] and (not truck or to<=1000),
                               inTicks=ti,outTicks=to,serviceTicks=ts*service,transfer=transfer*runs,
                               potential=potential,cap=quota,sold=sold,price=price/100,tax=tax/100,capital=capital/100,
                               practice=practice/100,preparation=work+attendance,operatingReserve=expenses/100,
                               actualLoad=time*runs/10,netMin=net,paybackMin=capital/100/net if net>0 else '',
                               elapsedMin=(work+attendance)/60+capital/100/net if net>0 else '',
                               upgradeMin=(capital-prior[0])/100/(net-prior[1]) if prior and net>prior[1] else '')
table('volumes',(dict(item=k,old=v,heavy=test[k],new=proposed[k],**{'cap'+str(c):c//proposed[k] for c in [16,20,36,50,100,180,240,1000]})for k,v in vol.items()))
table('vehicles',vehicles())
table('recipes',recipes())
table('economics',models())
if len(sys.argv)>3:
    a=json.loads(Path(sys.argv[3]).read_bytes())
    assert {i['id']:i['unitVolume'] for i in a['items']}==proposed
    for b in a['buildingTypes']:
        if b['id'] in training:
            assert b['levels'][0]['priceMinor']=={'machinery':30000,'electronics':70000}[b['id']]
    for r in a['recipes']:
        k=r['id']
        assert parameters(k,'P5')==(r['fullStaffTicks'],r['requiredStaff']),k
        assert inputs(r['inputs'])==ingredients(k,'P5'),k

"""Смета последовательной работы одной линии P4. Расчёт в сотых монеты."""
from collections import Counter
import csv
import json
from math import ceil
from pathlib import Path
import sys

# Целые циклы без потери промежуточного изделия.
PLANS = [
    ('electronics',4,dict(make_chip=2,make_board=3,make_electronics=6)),
    ('electronics',3,dict(make_chip=2,make_board=3,make_controller=12)),
    ('electronics',3,dict(make_prochip=1)),
    ('machinery',1,dict(assemble_motor=1)),
    ('machinery',2,dict(assemble_motor=1,assemble_conveyor=1)),
    ('machinery',3,dict(make_spare=1,assemble_drive=3)),
]

def calculate(scenario):
    e=scenario['economy']
    w=e['workshops']
    city=e['industry']['city']
    policy=city['policy']
    exchange=policy['exchange']
    supply=e['industry']['supply']
    work=supply['living']
    porter=scenario['logistics']
    staff=porter['wageMinor']*w['wagePercent']/100
    cap=porter['cargoCapacity']
    handle=e['handling']['workerVolumePerTick']
    assert (w['industrialPace'],scenario['population'],len(scenario['participants']))==(4,220,11)
    assert policy['referencePopulation']==200 and exchange['referenceOwners']==10
    assert exchange['period']==1000 and not e['industry']['packaging']
    prices={x['itemId']:x['unitPriceMinor'] for x in e['productionContent']['imports']}
    items={x['id']:x for x in scenario['items']}
    recipes={x['id']:x for x in scenario['recipes']}
    kits={x['item']:x for x in exchange['parts']}
    def amount(basket):
        return sum(prices[k]*q for k,q in basket.items())
    def materials(data):
        return {x['itemId']:x['quantity'] for x in data}
    def freight(item,q):
        # Оценка с консолидацией по одному артикулу. Путь до терминала в тиках.
        vol=items[item]['unitVolume']
        batch=cap//vol
        full,part=divmod(q,batch)
        return full*(40+2*ceil(batch*vol/handle))+(40+2*ceil(part*vol/handle) if part else 0)
    def route(load):
        return sum(freight(k,q) for k,q in load.items())
    for sector,level,plan in PLANS:
        levels=next(b['levels'] for b in scenario['buildingTypes'] if b['id']==sector)[:level]
        plant=levels[-1]
        setup=6*e['industrialParcels']['researchCellMinor']+porter['purchasePriceMinor']
        construction=sum(x['constructionTicks'] for x in levels)
        for x in levels:
            order=materials(x['materials'])
            setup+=x['priceMinor']+amount(order)+staff*route(order)
        wear={k:level-i for i,k in enumerate(['plank','steel','lubricant','spare'][:level])}
        base=(plant['wageMinor']*10000+w['cyclePercent']//2)//w['cyclePercent']
        raw=Counter()
        made=Counter()
        ticks=pay=power=transfer=0
        for key,n in plan.items():
            r=recipes[key]
            assert key in [plant['recipeId'],*plant['additionalRecipeIds']]
            duration=n*max(1,(r['fullStaffTicks']*[0,100,74,55,43][level]+50)//100)
            ticks+=duration
            pay+=r['requiredStaff']*duration*base*w['wagePercent']/10000
            power+=r['energyPerBatchMinor']*n
            for k,q in materials(r['inputs']).items():
                if k in made:
                    made[k]-=n*q
                    assert made[k]>=0
                    transfer+=2*ceil(n*q*items[k]['unitVolume']/e['handling']['personalVolumePerTick'])
                else:
                    raw[k]+=q*n
            product=r['outputItem']
            made[product]+=r['outputQuantity']*n
        count=made[product]
        assert sum(made.values())==count
        line=next(x for x in exchange['lines'] if x['item']==product)
        if product in kits:
            channels=[('kit',kits[product]['price'],kits[product]['quantity']),
                      ('part',work[product+'Minor'],.5)]
        else:
            price=(items[product]['basePriceMinor']*line['special']+50)//100
            channels=[('export',price,line['limit']*11//10)]
            if product=='electronics':
                channels.append(('withResidents',price,channels[0][2]+180/70))
        for market,price,quota in channels:
            for load in (30,50,60):
                want=1000*load/100/ticks*count
                delivered=min(quota,want)
                def estimate(units):
                    lots=units/count
                    # Один компонент обслуживания на 500 тиков, с учётом холостого хода.
                    maintenance=(1000+199*lots*ticks)/(200*supply['serviceTicks'])
                    wage=staff*(route(raw)*lots+route(wear)*maintenance)
                    service=amount(wear)*maintenance
                    expense=(amount(raw)+pay+power)*lots+service+wage
                    income=price*units*(100-city['enterpriseTax'])/100
                    # Выход везёт владелец, по заказу на единицу, даже если доступен выгоднее рейс.
                    owner=transfer*lots+units*(40+2*ceil(items[product]['unitVolume']/e['handling']['personalVolumePerTick']))
                    return (income-expense)*.0006,service,wage,owner,expense
                net,service,wage,owner,total=estimate(delivered)
                full=estimate(want)[0]
                working=amount(raw)+pay+power+amount(wear)+staff*(route(raw)+route(wear))
                yield dict(product=product,level=level,channel=market,load=load,lot=count,ticks=ticks,
                           construction=construction,capital=setup/100,reserve=working/100,
                           grossUnit=price/100,rawLot=amount(raw)/100,wageLot=pay/100,energyLot=power/100,
                           potential=want,cap=quota,units=delivered,actualLoad=delivered*ticks/count/10,
                           service1000=service/100,freight1000=wage/100,porterTicks=wage/staff,ownerTicks=owner,
                           fullPerMinute=full,netPerMinute=net,atTen=net-owner*.01,
                           paybackMinutes=setup/100/net if net>0 else '',
                           breakeven=total/delivered/(100-city['enterpriseTax']))

if __name__=='__main__':
    data=calculate(json.loads(Path(sys.argv[1]).read_bytes()))
    with Path(sys.argv[2]).open('w',newline='') as f:
        writer=None
        for row in data:
            if writer is None:
                writer=csv.DictWriter(f,fieldnames=row,lineterminator='\n')
                writer.writeheader()
            writer.writerow({k:round(v,3) if isinstance(v,float) else v for k,v in row.items()})

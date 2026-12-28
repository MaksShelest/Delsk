"""Приближённый стационарный расчёт. Денежные столбцы приведены к монетам."""
from collections import Counter
import csv
import json
from math import ceil, floor
from pathlib import Path
import sys

DATA=Path(__file__).parent/'data'


def table(name, rows):
    rows=list(rows)
    with (DATA/(name+'.csv')).open('w',newline='') as f:
        writer=csv.DictWriter(f,list(rows[0]),lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def run(s):
    e=s['economy']
    assert e['workshops']['industrialPace']==4
    industry=e['industry']
    workshop=e['workshops']
    supply=industry['supply']
    porter=s['logistics']
    catalog={i['id']:i for i in s['items']}
    price={x['itemId']:x['unitPriceMinor']/100 for x in e['productionContent']['imports']}
    plant=next(b['levels'][0] for b in s['buildingTypes'] if b['id']=='machinery')
    assert plant['level']==1  # Обязательная упаковка начинается со второго уровня.
    recipe=next(r for r in s['recipes'] if r['id']=='make_spare')
    assert recipe['inputs']==[{'itemId':'steel','quantity':1}]
    cycle=recipe['fullStaffTicks']
    lot=recipe['outputQuantity']
    unit=catalog['spare']['basePriceMinor']/100
    tax=industry['city']['businessTax']/100
    time=e['enterpriseSupply']['investmentHorizonTicks']
    cycle_percent=workshop['cyclePercent']
    pay=((plant['wageMinor']*10000+cycle_percent//2)//cycle_percent)*workshop['wagePercent']/1_000_000
    driver=porter['wageMinor']*workshop['wagePercent']/10000
    fixed=(plant['priceMinor']+6*e['industrialParcels']['researchCellMinor']+porter['purchasePriceMinor'])/100
    fixed+=sum(i['quantity']*price[i['itemId']] for i in plant['materials'])

    def trip(item,n):
        v=catalog[item]['unitVolume']
        capacity=porter['cargoCapacity']//v
        return sum(40+2*ceil(min(capacity,n-i)*v/10) for i in range(0,n,capacity))

    def account(n,sales,steel,risk=0):
        active=n*cycle
        wages=pay*recipe['requiredStaff']*active
        energy=n*recipe['energyPerBatchMinor']/100
        use=(1000+199*active)/(200*supply['serviceTicks'])
        repairs=use*price['plank']
        travel=trip('steel',n)+trip('plank',1)*use
        delivery=driver*travel
        cost=steel*n+wages+energy+repairs+delivery
        net=sales*unit*(1-tax)-cost
        return dict(activePct=round(active/10,2),batches=n,produced=n*lot,sold=sales,
            price=unit,steel=steel,materials=round(steel*n,3),wages=round(wages,3),energy=round(energy,3),
            repairs=round(repairs,3),inboundTicks=round(travel,2),freight=round(delivery,3),tax=round(sales*unit*tax,3),
            reserve=round(cost,3),fixed=round(fixed,2),net1000=round(net,3),perMinute=round(net*.06,3),
            risk=risk,paybackTicks=ceil(1000*fixed/(net*(1-risk/100))) if net>0 else '',
            horizon=time,within=time*net*(1-risk/100)>=fixed*1000,
            delegatedInputFits=steel*n<=supply['living']['purchasingMinor']/100)

    def options():
        for steel in [price['steel'],catalog['steel']['basePriceMinor']/100]:
            for load in (30,50,60):
                n=floor(10*load/cycle)
                yield dict(case='capacity',target=load,**account(n,n*lot,steel))
            for demand in (2,4,8,12,16,20,30):
                yield dict(case='sales',target=demand,**account(ceil(demand/lot),demand,steel))
            for risk in (0,55):
                for n in range(1,1000//cycle+1):
                    r=account(n,n*lot,steel,risk)
                    if r['within']:
                        yield dict(case='threshold',target=risk,**r)
                        break
    table('spares',options())
    # Остаток не портится. На горизонте проекта сначала продаём раннюю
    # партию, затем пополняем склад только до очередной потребности.
    def ongoing():
        for steel in [price['steel'],catalog['steel']['basePriceMinor']/100]:
            for demand in (2,4,8,12,16,20,24,30):
                stock=0
                total=Counter()
                for _ in range(time//1000):
                    n=ceil((demand-stock)/lot)
                    stock+=n*lot-demand
                    r=account(n,demand,steel)
                    for k in ('net1000','freight','materials','produced'):
                        total[k]+=r[k]
                yield dict(steel=steel,per1000=demand,horizon=time,units=total['produced'],left=stock,
                    inbound=round(total['freight'],2),fixed=round(fixed,2),
                    net=round(total['net1000'],2),after=round(total['net1000']-fixed,2),
                    riskAfter=round(.45*total['net1000']-fixed,2))
    table('repeat-sales',ongoing())

    def burden():
        for r in csv.DictReader((DATA.parent.parent/'e6-14/data/recipes.csv').open()):
            if r['recipe'] not in ('mill_flour','saw_planks','make_spare','make_spare_v2','make_spare_v3',
                                    'make_lubricant','smelt_steel','bake_bread','crush_stone','mix_concrete'): continue
            for level,t in enumerate(map(int,r['P4_ticks'].split('/')),1):
                if level<int(r['unlock']):
                    continue
                q=int(r['quantity'])
                parts={item:max(0,level-i)*t/supply['serviceTicks']/q
                       for i,item in enumerate(['plank','steel','lubricant','spare'])}
                yield dict(recipe=r['recipe'],level=level,cycle=t,output=q,
                           **{k:round(v,5) for k,v in parts.items()},
                           coins=round(sum(price[k]*v for k,v in parts.items()),4))
    table('burden',burden())


def demand():
    debt=Counter()
    for r in csv.DictReader((DATA/'debt.csv').open()):
        if r['item']=='spare':
            for field in ('issued','due'):
                debt[r['world'],field]+=int(r[field])
    counts={}
    for r in csv.DictReader((DATA/'service.csv').open()):
        key=r['world'],int(r['start'])
        counts.setdefault(key,Counter()).update({k:int(v) for k,v in r.items() if k not in ('world','start','actor')})
    for (w,start),x in counts.items():
        n=x['plantSpare']+x['vehicleSpare']+x['machineSpare']
        known=(w,'issued') in debt
        if start==0 and known:
            late=counts[w,60000]
            assert n-sum(late[k+'Spare'] for k in ('plant','vehicle','machine'))==debt[w,'issued']
        yield dict(world=w,start=start,end=70000,issued=n,plant=x['plantSpare'],vehicle=x['vehicleSpare'],
            machine=x['machineSpare'],per1000=round(1000*n/(70000-start),3),adEvents=x['ads'],
            imported=x['spareImports'],cost=x['spareMinor']/100,lubricant=x['plantLubricant']+x['machineLubricant']+x['vehicleLubricant'],
            oilImports=x['lubricantImports'],oilCost=x['lubricantMinor']/100,
            dueAt60=debt[w,'due'] if known and not start else '',
            accruedAt60=debt[w,'issued']+debt[w,'due'] if known and not start else '')


if __name__=='__main__':
    run(json.loads(Path(sys.argv[1]).read_bytes()))
    table('demand',demand())

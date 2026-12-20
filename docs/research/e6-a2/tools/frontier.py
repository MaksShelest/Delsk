"""Условные темпы и затраты. Core не вызывается, прошлые заявки используются только для анализа."""
import csv
import json
from pathlib import Path
import sys
import math

def index(rows,key='id'):
    return {r[key]:r for r in rows}

def productivity(n,full):
    # Вызов только для штата от минимума до номинала.
    share=n*100
    if n>=full: return 100
    if share<=20*full: return max(1,share//(2*full))
    if share<=40*full: return share//full-10
    if share<=80*full: return 5*share//(4*full)-20
    return share//full

def write(path,rows):
    with path.open('w') as stream:
        writer=csv.DictWriter(stream,rows[0],lineterminator='\n')
        writer.writeheader()
        writer.writerows([{k:round(v,3) if type(v)==float else v for k,v in x.items()} for x in rows])

def study(root,out):
    base=root/'TB/run'
    s=json.loads((base/'scenario.json').read_bytes())
    ec=s['economy']
    items=index(s['items'])
    raw=lambda i:items[i]['basePriceMinor']
    volume=lambda i:items[i]['unitVolume']
    prices={x['itemId']:x['unitPriceMinor'] for x in ec['productionContent']['imports']}
    rec=index(s['recipes'])
    world=json.loads((base/'final-state.json').read_bytes())
    t=world['tick']
    assert t==6000 and s['economyProfileId']=='real-economy-v1-8'
    rules=ec['industry']
    assert (rules['salesTax'],rules['plantUse'],rules['mineUse'])==(3,100,100)
    assert ec['workshops']['cyclePercent']==150
    rate=(5*10000+75)//150
    cart=ec['enterpriseSupply']['cartCapacity']
    handle=1+math.ceil(cart/ec['handling']['personalVolumePerTick'])
    results=[]
    for recipe in ('saw_planks','mill_flour','crush_stone','make_cheese','make_curd','bake_bread','make_box','assemble_motor'):
        r=rec[recipe]
        y=r['outputItem']
        qty=r['outputQuantity']
        n=r['requiredStaff']
        ticks=r['fullStaffTicks']
        parts={x['itemId']:x['quantity'] for x in r['inputs']}
        cost=lambda fn:sum(fn(i)*q for i,q in parts.items())
        basis=cost(raw)
        imp=cost(prices.get)
        level=2 if recipe in ('make_box','make_curd') else 1
        wages=rate*n*ticks/100
        maintenance=(level*raw('plank')+(level-1)*raw('steel'))*ticks*180*rules['plantUse']/10000000
        packing=qty*raw('box')/20 if y=='curd' else 0
        fixed=wages+r['energyPerBatchMinor']+maintenance+packing
        orders=[x for x in world['capitalOffers'] if x['createdTick']<t and x['itemId']==y]
        units=sum(x['originalQuantity'] for x in orders)
        bills=sum(x['originalQuantity']*x['unitPriceMinor'] for x in orders)
        filled=sum(x['originalQuantity']-x['releasedQuantity']-x['remainingQuantity'] for x in orders)
        net=raw(y)*qty*.97
        margin=net-fixed
        row=dict(recipe=recipe,item=y,level=level,qty=qty,ticks=ticks,staff=n,energy=r['energyPerBatchMinor'],payroll=wages,
             upkeep=maintenance,box=packing,tax=raw(y)*qty*.03,materials=basis,imports=imp,processing=margin,
             marginBase=margin-basis,marginImport=margin-imp,breakImport=(fixed+imp)/(.97*qty),
             nominal=t//ticks*qty,bids=units,bidMoney=bills,bidAvg=bills/units if units else None,filled=filled,
             marketUpper=min(units,t//ticks*qty),importAtBids=(bills/units*qty*.97-fixed-imp) if units else None)
        short=math.ceil(100*ticks/productivity(n-1,n))
        row.update(shortCycle=short,shortPay=rate*(n-1)*short/100,extraWorkerNominal=(t//ticks-t//short)*qty)
        results.append(row)
    write(out/'cycles.csv',results)
    rows=[]
    for d in (5,10,20):
        for result in results[:4]:
            r=rec[result['recipe']]
            part=r['inputs'][0]
            x,y=part['itemId'],result['item']
            a,b=part['quantity'],result['qty']
            site=next(z['rules'] for z in s['resourceNodes'] if z['itemId']==x and not z['rules']['public'])
            machine=next(z['levels'][0] for z in s['equipmentTypes'] if z['itemId']==x)
            cycle=machine['cycleTicks']
            units=index(machine['outputByResource'],'itemId')[x]['quantity']
            def source(h):
                return min(h//cycle*units,site['capacity']+(h//site['regenerationTicks'])*site['regenerationQuantity'])//a
            capex=machine['priceMinor']+site['purchasePriceMinor']
            mineCost=(machine['crewCapacity']*machine['wageMinor']+(raw('spare')+raw('lubricant'))/rules['machineTicks'])*cycle*a/units
            pickup=(2*d+2*handle)*a/(cart//volume(x))
            manual=(2*d+handle)*a/(cart//volume(x))+a*s['harvestTicksPerUnit']
            sale=(2*d+handle+s['tradeWindowTicks'])*b/(cart//volume(y))
            demand=result['bids']//b
            for name,load,limit,variable,fixed in [
              ('hand',manual,source(t),0,0),
              ('machine',pickup,source(t),mineCost,capex),
              ('import',pickup,t,result['imports'],0)]:
                # Покупка одного и того же участка для сопоставимости. На ничейной
                # клетке ручной сбор возможен и без покупки, но с конкуренцией.
                if name=='hand':
                    limit=(site['capacity']+t//site['regenerationTicks']*site['regenerationQuantity'])//a
                    fixed=site['purchasePriceMinor']
                ceiling=lambda ticks:min(t//ticks,int(t/(load+sale)),limit,demand)
                n=ceiling(r['fullStaffTicks'])
                fewer=ceiling(result['shortCycle'])
                bill=result['processing']-variable
                rows.append(dict(input=x,d=d,mode=name,sourceBatches=limit if name!='import' else None,interestBatches=demand,ownerIn=load,ownerOut=sale,
                    machineOrBuy=variable,capex=fixed,batches=n,units=n*b,extraWorker=(n-fewer)*b,
                    extraLine=(min(2*(t//r['fullStaffTicks']),int(t/(load+sale)),limit,demand)-n)*b,
                    net0=bill*n-fixed,net5=(bill-5*(load+sale))*n-fixed,
                    maxOwnerRate=(bill-fixed/n)/(load+sale) if n else None))
    write(out/'flows.csv',rows)
if __name__=='__main__':
    study(Path(sys.argv[1]),Path(sys.argv[2]))

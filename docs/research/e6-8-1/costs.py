"""Сопоставление одной и той же партии с разными длительностями и ставками."""
from fractions import Fraction
from pathlib import Path
import sys
from worlds import TRIALS
from collect import read, write, DATA

def coins(n):
    return round(float(n/100),6)

def compare(source,dest=DATA):
    data=read(source)
    e=data['economy']
    w=e['workshops']
    industry=e['industry']
    component=e['productionContent']
    imported={r['itemId']:r['unitPriceMinor'] for r in component['imports']}
    versions={v['recipeId']:v['version'] for v in component['versions']}
    base={row['id']:row['basePriceMinor'] for row in data['items']}
    recipes={r['id']:r for r in data['recipes']}
    result=[]
    assert len(recipes)==110
    for factory in data['buildingTypes']:
        if factory['kind']!='Production':continue
        for line in factory['levels']:
            level=line['level']
            nominal=line['wageMinor']
            assert line['workRateMultiplier']==1
            baseRate=(nominal*10000+w['cyclePercent']//2)//w['cyclePercent']
            parts=['plank','steel','lubricant','spare']
            rate=sum(max(0,level-i)*base[item] for i,item in enumerate(parts))
            for recipe in [line['recipeId']]+(line.get('additionalRecipeIds') or []):
                r=recipes[recipe]
                gross=base[r['outputItem']]*r['outputQuantity']
                tax=Fraction(gross*industry['city']['enterpriseTax'],100)
                def buy(quotes):
                    return sum(i['quantity']*quotes[i['itemId']] for i in r['inputs'])
                for arm,(scale,bp) in {'C':(100,10000),**TRIALS}.items():
                    ticks=Fraction(r['fullStaffTicks']*scale,100)
                    wage=Fraction(baseRate*w['wagePercent']*bp,100000000)*ticks*r['requiredStaff']
                    service=ticks*rate/industry['supply']['serviceTicks']
                    cost=buy(base)+wage+r['energyPerBatchMinor']+service
                    if arm=='C':standard=cost
                    margin=gross-tax-cost
                    alt=margin+buy(base)-buy(imported)
                    result.append(dict(arm=arm,sector=factory['id'],level=level,recipe=recipe,version=versions[recipe],
                        item=r['outputItem'],output=r['outputQuantity'],duration=scale,wageBp=bp,staff=r['requiredStaff'],
                        nominalMinor=nominal,ticks=float(ticks),material=coins(buy(base)),importCost=coins(buy(imported)),
                        wages=coins(wage),energy=coins(r['energyPerBatchMinor']),upkeep=coins(service),cost=coins(cost),
                        change=coins(cost-standard),changePct=round(float(100*(cost-standard)/standard),4),
                        baseRevenue=coins(gross),tax=coins(tax),margin=coins(margin),importMargin=coins(alt),
                        perMinute=coins(margin*60/ticks),importPerMinute=coins(alt*60/ticks)))
    assert {r['recipe'] for r in result}==set(recipes)
    write(dest/'recipe_cost.csv',result)

if __name__=='__main__':compare(*map(Path,sys.argv[1:]))

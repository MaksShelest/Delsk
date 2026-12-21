"""Экспорт физических рёбер из разрешённого мира. Смета является анализом чувствительности."""
from collections import defaultdict
from pathlib import Path
import sys
from measure import read, table

scenario=read(Path(sys.argv[1])/'B42/run/scenario.json')
economy=scenario['economy']
content=economy['productionContent']
development=economy['development']
products={p['recipeId']:(i['id'],p) for i in development['industries'] for p in i['products']}
buildings={b['id']:b for b in scenario['buildingTypes']}
recipes={r['id']:r for r in scenario['recipes']}
prices={i['id']:i['basePriceMinor'] for i in scenario['items']}
imports={i['itemId']:i['unitPriceMinor'] for i in content['imports']}
sources={p['itemId']:sector for sector,p in products.values()}
links=defaultdict(list)
variants=[]


def parts(row,field='materials'):
    return {i['itemId']:i['quantity'] for i in row.get(field) or []}


for variant in content['versions']:
    name=variant['recipeId']
    industry,p=products[name]
    r=recipes[name]
    amount=parts(r,'inputs')
    if not amount:
        amount={r['inputItem']:r['inputQuantity']}
    ticks=r['fullStaffTicks']
    for item,q in amount.items():
        links[item].append(f"{industry}/{name} × {q} / {ticks}t")
    variants.append(dict(industry=industry,recipe=name,version=variant['version'],tech=p['technologyLevel'],
                         inputs=amount,output=r['outputItem'],units=r['outputQuantity'],cycle=ticks,
                         minStaff=r['minimumStaff'],fullStaff=r['requiredStaff'],energy=r['energyPerBatchMinor']))
table('recipes.csv',variants)
for b in buildings.values():
    for level in b['levels']:
        for item,qty in parts(level).items():
            links[item].append(f"{b['id']} L{level['level']} × {qty}")
    for item,q in parts(b.get('workshopOutfit') or {}).items():
        links[item].append(f"{b['id']} workshop × {q}")
for item,q in parts(scenario['logistics']['upgrade']).items():
    links[item].append(f"logistics × {q}")
for section,rows in [('upgrade',content['modernizations']),('kit',economy['fleet']['kits']),
                     ('platform',economy['fleet']['platforms']),('road',economy['roads']['stages'])]:
    for row in rows:
        for item,q in parts(row).items():
            links[item].append(f"{section} L{row.get('level',row.get('version'))} × {q}")
# Дополнительные каналы по IndustrialRules.PerBox, Maintenance и Community.
for level,item in enumerate(['plank','steel','lubricant','spare'],1):
    links[item].append(f"service L≥{level}")
for item in ['lubricant','spare']:
    links[item].append('fleet/mine')
for item in ['bread','cheese','cream','curd','pastry','furniture','electronics']:
    links[item].append('resident demand and municipal order / 100t')
for item in ['plank','gravel','steel','glass','concrete']:
    links[item].append('municipal order / 100t')
links['box'].append('packaging L≥2, 5–50 units per box')
table('links.csv',[dict(item=item,sector=sources.get(item,'resource'),base=prices[item],importMinor=imports.get(item),
                        consumers=' | '.join(links[item])) for item in sorted(links.keys()|sources.keys())])

costs=[]
for sector in ('machinery','electronics'):
    level=buildings[sector]['levels'][0]
    recipe=recipes[level['recipeId']]
    wage100=round(level['wageMinor']*10000/economy['workshops']['cyclePercent'])
    ticks=recipe['fullStaffTicks']
    payroll=(recipe['requiredStaff']*ticks*wage100+99)//100
    inputs=sum(imports[k]*v for k,v in parts(recipe,'inputs').items())
    materials=sum(imports[k]*v for k,v in parts(level).items())
    batch=payroll+inputs+recipe['energyPerBatchMinor']
    for price in [level['priceMinor'],200000,300000,400000]:
        launch=price+6000+3000+materials+3*batch
        for pct in (90,100,110):
            gross=prices[recipe['outputItem']]*recipe['outputQuantity']*pct//100
            contribution=gross-gross*economy['industry']['salesTax']//100-batch
            for load in (100,20,3):
                # Сценарий издержек, без изменения тарифов игры. Все денежные величины в сотых.
                margin=contribution-100-round(ticks*180*economy['industry']['plantUse']*imports['plank']/10000000)
                costs.append(dict(industry=sector,building=price,materials=materials,inputs=inputs,payroll=payroll,
                    batch=batch,launch=launch,stress=launch+7*batch,pricePct=pct,utilizationPct=load,gross=gross,
                    contribution=contribution,margin=margin,recoveryTicks=round(launch*ticks*100/(margin*load)) if margin>0 else None))
table('sensitivity.csv',costs)

"""Матрица удельных затрат по разрешённому профилю. Все суммы в сотых монеты."""
import csv
import json
import math
import sys
from pathlib import Path


def save(path, rows):
    with path.open('w', encoding='utf-8', newline='') as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def calculate(world, output):
    output.mkdir(exist_ok=True, parents=True)
    rules = world['rules']
    cfg = rules['industry']
    prices = {i['id']: i['basePriceMinor'] for i in world['items']}
    ask = {i['itemId']: i['unitPriceMinor'] for i in rules['productionContent']['imports']}
    # Группы соответствуют IndustrialRules.Terms.
    groups = dict(raw='wood milk grain beet stone sand iron_ore copper_ore bauxite quartz coal oil limestone',
                  building='plank gravel glass concrete asphalt window cement bitumen',
                  food='bread curd cheese cream pastry sugar flour', metal='copper wire steel steel_sheet beam aluminum',
                  tech='chip board controller electronics')
    bid = {k: prices[k]*cfg[next((g for g,v in groups.items() if k in v.split()), 'parts')+'Buy']//100 for k in prices}
    changed = {'bitumen':60, 'beam':470, 'steel_sheet':460, 'cheese':700, 'window':2400, 'controller':6500, 'conveyor':21500}
    save(output/'prices.csv', [dict(item=k, original=changed.get(k,v), accepted=v, export_reference=bid[k],
                                    import_price=ask[k], reason='input_cost' if k in changed else 'unchanged')
                               for k,v in sorted(prices.items())])
    boxes = dict(bread=50, cheese=20, curd=20, cream=20, pastry=20, glass=20, spare=10, chip=10,
                 board=5, controller=5, electronics=5)
    products = {p['recipeId']:(i['id'],p['technologyLevel']) for i in rules['development']['industries'] for p in i['products']}
    rows = []
    for r in world['recipes']:
        item, qty, full = r['outputItem'], r['outputQuantity'], r['requiredStaff']
        plant, level = products[r['id']]
        wage = next(b for b in world['buildingTypes'] if b['id']==plant)['levels'][level-1]['wageMinor']
        cycle = rules['workshops']['cyclePercent']
        rate = (wage*10000+cycle//2)//cycle
        for crew in [full, max(r['minimumStaff'], (full+1)//2)]:
            speed = crew*100//full if crew*100>80*full else 125*crew//full-20
            ticks = math.ceil(r['fullStaffTicks']*100/speed)
            wages = math.ceil(crew*ticks*rate/100)
            energy = r['energyPerBatchMinor']
            for source, cost in [('own',bid), ('local',prices), ('import',ask)]:
                raw = sum(cost[a['itemId']]*a['quantity'] for a in r['inputs'])
                packing = qty*cost['box']/boxes[item] if level>1 and item in boxes and cfg['packaging'] else 0
                service = sum(max(0,level-i)*cost[k] for i,k in enumerate(['plank','steel','lubricant','spare']))
                service *= (20*ticks+160*r['fullStaffTicks'])*cfg['plantUse']/10000000
                freight = (raw+qty*prices[item])*cfg['logisticsPercent']/100
                total = raw+wages+energy+packing+service+freight
                values = dict(plant=plant, recipe=r['id'], level=level, output=item, units=qty,
                              inputs=' '.join(str(i['quantity'])+'*'+i['itemId'] for i in r['inputs']),
                              staff=crew, full=full, ticks=ticks, source=source, raw=raw, wage=wages,
                              energy=energy, packing=round(packing,2), service=round(service,2), freight=round(freight,2),
                              total=round(total,2), unit_cost=round(total/qty,2))
                for name, price in [('local',prices[item]),('export',bid[item])]:
                    tax = qty*price*cfg['salesTax']/100
                    gain = qty*price-tax-total
                    values.update({name+'_tax':round(tax,2),name+'_profit':round(gain,2),name+'_pct':round(100*gain/total,2)})
                rows.append(values)
    save(output/'costs.csv',rows)
    baseline = [r for r in rows if r['source']=='local' and r['staff']==r['full']]
    print(len(baseline),'recipes',[(r['recipe'],r['export_pct']) for r in baseline if r['export_pct']<5])


if __name__ == '__main__':
    calculate(json.loads(Path(sys.argv[1]).read_text(encoding='utf-8'))['world'],Path(sys.argv[2]))

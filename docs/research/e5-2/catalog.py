"""Анализ экспортированных смет E5.2. Игровые правила и выпуск берутся из Core."""
import csv
import json
from pathlib import Path
from math import ceil

HERE = Path(__file__).parent
P = json.loads((HERE/'real-v1-1.json').read_text(encoding='utf-8'))['world']
items = {x['id']: x for x in P['items']}
prices = {key: item['basePriceMinor'] for key, item in items.items()}
sizes = {key: item['unitVolume'] for key, item in items.items()}
industry = {p['recipeId']: (d['id'], p) for d in P['rules']['development']['industries'] for p in d['products']}
buildings = {b['id']: b['levels'] for b in P['buildingTypes']}
cart = P['rules']['enterpriseSupply']['cartCapacity']


def table(name, rows):
    rows = list(rows)
    with (HERE/name).open('w', encoding='utf-8', newline='') as f:
        out = csv.DictWriter(f, fieldnames=rows[0], lineterminator='\n')
        out.writeheader()
        out.writerows(rows)


def recipes():
    for r in P['recipes']:
        k = r['id']
        sector, product = industry[k]
        levels = buildings[sector]
        parts = r['inputs']
        q = r['outputQuantity']
        material = sum(prices[x['itemId']] * x['quantity'] for x in parts)
        packing = sum(sizes[x['itemId']] * x['quantity'] for x in parts)
        out = q * sizes[r['outputItem']]
        revenue = q * prices[r['outputItem']]
        crew = r['requiredStaff']
        ticks = r['fullStaffTicks']
        payroll = ticks * crew * levels[0]['wageMinor']
        energy = r['energyPerBatchMinor']
        total = material + payroll + energy
        fit = next((b for b in levels if b['inputCapacity'] >= packing and b['outputCapacity'] >= out
                    and b['staffCapacity'] >= crew), None)
        def trips(capacity):
            bins = [*parts, dict(itemId=r['outputItem'], quantity=q)]
            if any(sizes[i['itemId']] > capacity for i in bins): return ''
            return sum(ceil(i['quantity']/(capacity//sizes[i['itemId']])) for i in bins)
        # Отдельная условная смета. Стоимость оплаченной перевозки берём из проводок в результатах.
        haul = (trips(cart)*2*15 + 2*ceil((packing+out)/P['rules']['handling']['personalVolumePerTick']))*15
        row = dict(recipe=k, industry=sector, technology=product['technologyLevel'], units=q,
                   ticks=ticks, workers=crew, min_workers=r['minimumStaff'], units_per_tick=round(q/ticks, 3),
                   input_volume=packing, output_volume=out, first_fit=fit['level'] if fit else '',
                   pack_trips=trips(P['personalInventoryCapacity']), cart_trips=trips(cart),
                   materials=material, payroll=payroll, energy=energy, batch_cash=total,
                   revenue=revenue, margin=revenue-total, owner_haul_proxy=haul, margin_after_proxy=revenue-total-haul,
                   break_even_unit=ceil(total/q), break_even_pct=round(100*total/revenue, 2),
                   sell_0=-total, sell_50=round(revenue*.50-total, 2), sell_80=round(revenue*.80-total, 2),
                   price_minus_10=round(.9*revenue-total, 2), materials_plus_20=round(revenue-total-.2*material, 2),
                   capex=fit['priceMinor'] if fit else '', xp=product['xpPerUnit']*q)
        for utilization in (10, 30, 80):
            row['contribution_per_1000_at_%d_pct' % utilization] = round(10*utilization*(revenue-total)/ticks, 2)
        yield row


def extraction():
    for t in P['equipmentTypes']:
        for level in t['levels']:
            for line in level['outputByResource']:
                key = line['itemId']
                site = next(d['private'] for d in P['resources'] if d['itemId'] == key)
                wage = level['cycleTicks'] * level['crewCapacity'] * level['wageMinor']
                for units in sorted({2, 4, 6, 8, line['quantity']}):
                    value = prices[key]*units
                    yield dict(item=key, level=level['level'], units=units, chosen=int(units==line['quantity']),
                               ticks=level['cycleTicks'], workers=level['crewCapacity'], payroll=wage, value=value,
                               margin=value-wage, sell_80=round(value*.8-wage,2),
                               volume=units*sizes[key], full_cycles=level['storageCapacity']//(units*sizes[key]),
                               machine=level['priceMinor'], private_site=site['purchasePriceMinor'], stock=site['capacity'],
                               replenish_ticks=site['regenerationTicks'], cycles_to_cover_purchase=ceil(
                                   (level['priceMinor']+site['purchasePriceMinor'])/(value-wage)) if value>wage else '')


if __name__ == '__main__':
    assert len(P['recipes']) == 69 and len(items) == 34
    table('recipes.csv', recipes())
    table('extraction.csv', extraction())

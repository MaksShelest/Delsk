"""Материальные связи и ценовые границы. Входом служит разрешённый профиль Runner."""
from collections import defaultdict
import argparse
import csv
from fractions import Fraction
from graphlib import TopologicalSorter
import json
from pathlib import Path


def table(path, rows):
    with path.open('w', newline='', encoding='utf-8') as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def graph(world):
    rules = world['rules']
    production = rules['productionContent']
    products = {p['recipeId']: (branch['id'], p['technologyLevel'])
                for branch in rules['development']['industries'] for p in branch['products']}
    supplied = {x['itemId'] for x in production['imports']}
    resources = {x['itemId'] for x in world['resources']}
    prerequisites = {i['id']: set() for i in world['items']}
    edges = []
    manufacturing = defaultdict(set)
    costs = defaultdict(list)
    for recipe in world['recipes']:
        rid, target = recipe['id'], recipe['outputItem']
        plant, technology = products[rid]
        manufacturing[target].add(plant)
        costs[target].append(recipe)
        for row in recipe['inputs']:
            prerequisites[target].add(row['itemId'])
            edges.append(dict(item=row['itemId'], quantity=row['quantity'], consumer=plant, action=rid,
                              level=technology, output=target, units=recipe['outputQuantity']))

    def project(kind, name, level, rows):
        for row in rows:
            edges.append(dict(item=row['itemId'], quantity=row['quantity'], consumer=kind, action=name,
                              level=level, output='', units=''))

    for building in world['buildingTypes']:
        for level in building['levels']:
            project(building['id'], 'building', level['level'], level['materials'])
        if outfit := building.get('workshopOutfit'):
            project(building['id'], 'outfit', '', outfit['materials'])
    for row in production['modernizations']:
        project('workshop', 'modernization', row['version'], row['materials'])
    for row in rules['roads']['stages']:
        project('road', 'surface', row['level'], row['materials'])
    for item in ('kits', 'platforms'):
        for row in rules['fleet'][item]:
            project('fleet', item, row['level'], row['materials'])
    if upgrade := world['logistics'].get('upgrade'):
        project('logistics', 'upgrade', 2, upgrade['materials'])

    # Категории из CityQuote. Объём зависит от выплаченного дохода, резерва и доступных заявок.
    if rules.get('cityDemand'):
        for item in ('bread', 'cheese', 'curd', 'cream', 'pastry', 'furniture'):
            edges.append(dict(item=item, quantity='', consumer='resident', action='basket', level='', output='', units=''))
        for item in ('bread', 'cheese', 'curd'):
            edges.append(dict(item=item, quantity='', consumer='municipality', action='aid', level='', output='', units=''))

    # Ацикличность проверяется по рецептам. Для стройки возможны зависимости от продукции
    # открываемого цеха. Отдельно проверяем доступность материалов по мере открытия уровней.
    depth = {}
    for product in TopologicalSorter(prerequisites).static_order():
        depth[product] = max((depth[material] for material in prerequisites[product]), default=-1) + 1
        assert depth[product] or product in supplied | resources, product
    available = resources | supplied
    for level in range(1, 6):
        locked = [edge for edge in edges if edge['action'] == 'building' and edge['level'] == level
                  and edge['item'] not in available]
        assert not locked, locked
        while True:
            new = {recipe['outputItem'] for recipe in world['recipes'] if products[recipe['id']][1] <= level
                   and all(x['itemId'] in available for x in recipe['inputs'])}
            if not new - available:
                break
            available |= new
    assert available == set(prerequisites)
    return edges, depth, manufacturing, resources, costs


def prices(world, edges, depth, manufacturing, resources, costs):
    rules = world['rules']
    production = rules['productionContent']
    imports = {row['itemId']: row for row in production['imports']}
    trade = production['trade']
    premium = trade['spreadPercent'] if trade['enabled'] else 100
    swing = trade['priceSwingPercent'] if trade['enabled'] else 0
    base = {item['id']: item['basePriceMinor'] for item in world['items']}
    cart = rules['enterpriseSupply']['cartCapacity']
    truck = next(row['capacityVolume'] for row in rules['fleet']['models'] if row['id'] == 'sputnik20')
    suppliers = {p['recipeId']: branch['id'] for branch in rules['development']['industries']
                 for p in branch['products']}
    wages = {b['id']: b['levels'][0]['wageMinor'] for b in world['buildingTypes'] if b['kind'] == 'Production'}
    rows = []
    for row in world['items']:
        item, volume = row['id'], row['unitVolume']
        nominal = row['basePriceMinor']
        terms = imports.get(item)
        def bid(bound):
            value = nominal * world['capitalDemand']['priceScaleBasisPoints']
            for part in ('commonPrice', 'itemPrice', 'noise'):
                value *= rules[part + bound + 'BasisPoints']
            return max(1, value // 10**16)

        def ask(change):
            fee = ((terms['unitPriceMinor'] - nominal) * premium + 99) // 100
            return max(nominal + 1, ((nominal + fee) * (100 + change) + 99) // 100)
        floor, cap = bid('Minimum'), bid('Maximum')
        low, high, gap = '', '', ''
        if terms:
            low, high = ask(-swing), ask(swing)
            cap, floor = min(cap, low - 1), min(floor, low - 1)
            gap = low - cap
        unit = []
        for recipe in costs[item]:
            if recipe['id'].endswith(('_v2', '_v3')):
                continue
            materials = sum(i['quantity'] * base[i['itemId']] for i in recipe['inputs'])
            wage = wages[suppliers[recipe['id']]] * recipe['requiredStaff'] * recipe['fullStaffTicks']
            unit.append(Fraction(materials + wage + recipe['energyPerBatchMinor'], recipe['outputQuantity']))
        buyers = {e['consumer'] for e in edges if e['item'] == item and not e['output']}
        processors = {e['consumer'] for e in edges if e['item'] == item and e['output']}
        def text(group):
            return ' '.join(sorted(group))
        rows.append(dict(item=item, level=depth[item], producer=text(manufacturing[item]), source=int(item in resources),
                         processing=text(processors), otherDemand=text(buyers),
                         unitVolume=volume, cartUnits=cart//volume, truckUnits=truck//volume,
                         baseMinor=nominal, leastBaseRecipeCostMinor=round(float(min(unit)), 2) if unit else '',
                         bidMinMinor=floor, bidMaxMinor=cap, askMinMinor=low, askMaxMinor=high,
                         strictSpreadMinor=gap, package=terms['package'] if terms else '',
                         period=terms['refreshTicks'] if terms else ''))
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('profile', type=Path)
    parser.add_argument('--out', type=Path, default=Path(__file__).parent)
    args = parser.parse_args()
    world = json.loads(args.profile.read_text())['world']
    relations = graph(world)
    edges = relations[0]
    rows = prices(world, *relations)
    args.out.mkdir(exist_ok=True, parents=True)
    table(args.out/'trade-edges.csv', edges)
    table(args.out/'trade-items.csv', rows)
    print('Товаров', len(rows), 'связей', len(edges), 'глубина', max(row['level'] for row in rows))
    print('Только внешний сбыт', [r['item'] for r in rows if not r['processing'] and not r['otherDemand']])


if __name__ == '__main__':
    main()

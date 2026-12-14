"""Расчёт до сбыта. Цены в рублях, время в тиках. Без изменения игрового мира."""
import json
from math import ceil
from pathlib import Path

profile = json.loads(Path(__file__).with_name('real-v1.json').read_text(encoding='utf-8'))
world = profile['world']
rules = world['rules']
wage = profile['npc']['baseWageMinor']
price = {i['id']: i['basePriceMinor'] for i in world['items']}
volume = {i['id']: i['unitVolume'] for i in world['items']}


def total(materials, values):
    return sum(i['quantity']*values[i['itemId']] for i in materials)


for b in world['buildingTypes']:
    room = rules['storage']['groundCapacity']
    for level in b['levels']:
        size = total(level['materials'], volume)
        assert size <= room
        print(b['id'], level['level'], size, level['priceMinor']+total(level['materials'], price))
        room = level['inputCapacity']

for r in world['recipes']:
    ticks = r['fullStaffTicks']
    energy = ticks*rules['workshops']['serviceMinorPerFullTick']
    assert energy == r['energyPerBatchMinor']
    space = 600 if '_v2' in r['id'] else 240
    assert max(total(r['inputs'], volume), r['outputQuantity']*volume[r['outputItem']]) <= space
    if '_v' not in r['id']:
        inputs = total(r['inputs'], price)
        staff = r['requiredStaff']*ticks*wage
        sales = r['outputQuantity']*price[r['outputItem']]
        print(r['id'], inputs, staff, energy, sales, round((sales-inputs-staff-energy)/ticks/100, 3))

for machine in world['equipmentTypes']:
    for item in machine.get('items', [machine['itemId']]):
        print(item, price[item]/world['harvestTicksPerUnit'],
              *[price[item]*m['cycleQuantity']/m['cycleTicks']-m['wageMinor']*m['crewCapacity']
                for m in machine['levels']])

movement = rules['movement']
fleet = rules['fleet']
billing = rules['billing']
pedestrian = dict(id='foot', capacityVolume=world['personalInventoryCapacity'], priceMinor=0,
                  speed=movement['nominalSpeeds']['runningRoad'])
cargo = 100*volume['stone']
for distance in (8, 28, 65):
    for model in [pedestrian]+[m for m in fleet['models'] if m['id'] in ('sputnik20','muravey70','eger70','vector200')]:
        cap = model['capacityVolume']
        assert cap % volume['stone'] == 0
        trips = ceil(cargo/cap)
        legs = 2*trips-1
        power = (rules['handling']['personalVolumePerTick'] if model is pedestrian
                 else min(fleet['baseHandling'], model['handlingMax']))
        handling = 2*sum(ceil(min(cap, cargo-i)/power) for i in range(0, cargo, cap))
        speed = min(model['speed'], rules['roads']['stages'][0]['speed'])
        ticks = handling+legs*ceil(distance*movement['speedDivisor']/(movement['speedMultiplier']*speed))
        toll = distance*legs*billing['lightIncrementMinor']*billing['classFactors'].get(model['id'], 0)/10000
        if model is pedestrian:
            walking = ticks
        gain = (walking-ticks)*wage-toll
        print(distance, model['id'], trips, ticks, toll, ceil(model['priceMinor']/gain) if gain > 0 else '-')

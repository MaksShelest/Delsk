"""Только исследовательские входы. Пересборку вариантов, импорта и проекции делает Hosting."""
from copy import deepcopy
import subprocess

from study import run

# Выбор целых комплектов. Отдельно проверяем плотность руды, выход и торговые условия.
RECIPES = {
    'saw_planks': dict(wood=14), 'mill_flour': dict(grain=13), 'crush_stone': dict(output=13),
    'smelt_copper': dict(copper_ore=16, output=3, staff=12), 'smelt_steel': dict(iron_ore=12, coke=5),
    'make_coke': dict(output=12), 'make_lubricant': dict(output=9), 'make_bitumen': dict(oil=10),
    'make_sugar': dict(beet=30), 'bake_bread': dict(flour=2, output=24, ticks=8, staff=7),
    'assemble_furniture': dict(plank=5), 'mix_concrete': dict(output=11),
    'draw_wire': dict(copper=6), 'roll_beams': dict(steel=7), 'roll_sheet': dict(steel=7),
    'assemble_motor': dict(steel=3), 'assemble_conveyor': dict(steel=8),
    'make_board': dict(chip=3), 'make_controller': dict(ticks=11),
}
MARKET = dict(rawSell=125, metalSell=120, buildingSell=125, partsSell=120, techSell=115)
DENSITY = dict(copper_ore=1, iron_ore=2, coal=1, beet=2)


def apply(world, packages):
    rules = world['rules']
    if 'B' in packages:
        for recipe in world['recipes']:
            edits = RECIPES.get(recipe['id'], {})
            for item in recipe['inputs']:
                item['quantity'] = edits.get(item['itemId'], item['quantity'])
            for key, field in [('output','outputQuantity'), ('staff','requiredStaff'), ('ticks','baseFullStaffTicks')]:
                if key in edits:
                    recipe[field] = edits[key]
    if 'M' in packages:
        rules['industry'].update(MARKET)
    if 'L' in packages:
        for item in world['items']:
            item['unitVolume'] = DENSITY.get(item['id'], item['unitVolume'])
    if 'Q' in packages:
        rules['industry'].update(bread=30, dairy=35, pastry=15)
    if 'T' in packages:
        rules['enterpriseSupply']['continuous']['safetyBatches'] = 2


def prepare(root, cases):
    profiles = root/'profiles'
    baseline = run.read(profiles/'real-v1-10.json')
    for key in cases:
        variant = deepcopy(baseline)
        variant['id'] = 'vnext-lab-custom-1'
        apply(variant['world'], run.PLAN['packages'][key])
        source = root/(key+'.json')
        run.save(source, variant)
        subprocess.run(['dotnet', run.DLL, '--refresh-projection-hash', source,
                        profiles/('real-v'+key+'.json')], check=True)


def split(root):
    profiles = root/'profiles'
    variant = run.read(profiles/'real-v1-11.json')
    variant['id'] = 'vnext-lab-custom-1'
    chip = next(x for x in variant['world']['recipes'] if x['id']=='make_chip')
    assert chip['outputQuantity']==8
    for part in chip['inputs']:
        part['quantity'] //= 2
    chip.update(outputQuantity=4,baseFullStaffTicks=6)
    source = root/'X.json'
    run.save(source,variant)
    subprocess.run(['dotnet',run.DLL,'--refresh-projection-hash',source,profiles/'real-vX.json'],check=True)

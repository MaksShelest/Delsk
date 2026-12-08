"""Факторный пилот из сохранённых входов контроля I6-C8D."""
import argparse
import copy
import json
from pathlib import Path
import subprocess


parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('control_series', type=Path)
parser.add_argument('output', type=Path)
args = parser.parse_args()
reference = args.control_series / 'inputs' / 'arm-0'
base = json.loads((reference/'economy.json').read_text(encoding='utf-8'))
options = json.loads((reference/'ordinary.json').read_text(encoding='utf-8'))
options['seed'] = 100
runner = ['dotnet', 'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll']
base_recipes = {'saw_planks', 'mill_flour', 'crush_stone', 'make_cheese'}

for wage, slow in ((15, False), (10, False), (15, True), (10, True)):
    tag = f'wage-{wage}-duration-{15 if slow else 10}'
    out = args.output/tag
    out.mkdir(parents=True, exist_ok=False)
    balance = copy.deepcopy(base)
    if wage != 15:
        balance['npc']['baseWageMinor'] = wage
        for building in balance['world']['buildingTypes']:
            if building['kind'] == 'Production':
                for level in building['levels']:
                    level['wageMinor'] = wage
    if slow:
        recipes = {recipe['id']: recipe for recipe in balance['world']['recipes']}
        for name in base_recipes:
            recipes[name]['fullStaffTicks'] = (3*recipes[name]['fullStaffTicks']+1)//2
        for version in balance['world']['rules']['productionContent']['versions']:
            if version['baseRecipe'] in base_recipes and version['version'] > 1:
                base_ticks = recipes[version['baseRecipe']]['fullStaffTicks']
                factor = 9 if version['version'] == 2 else 5
                recipes[version['recipeId']]['fullStaffTicks'] = (factor*base_ticks+1)//2
    (out/'input.json').write_text(json.dumps(balance), encoding='utf-8')
    (out/'balance.b1.json').write_bytes((reference/'balance.b1.json').read_bytes())
    (out/'ordinary.json').write_text(json.dumps(options), encoding='utf-8')
    subprocess.run([*runner, '--refresh-projection-hash', str(out/'input.json'), str(out/'economy.json')], check=True)
    command = [*runner, '--scenario', 'scenarios/vnext/compact-valley-i6c8c.json', '--economy', str(out/'economy.json'),
               '--new-game', str(out/'ordinary.json'), '--output', str(out/'run'), '--script', 'baseline', '--ticks', '720',
               '--research-human', 'algorithmic', '--research-ballot', 'self', '--research-continue-after-victory', 'true',
               '--economy-diagnostics', 'true', '--compress-controller-turns', 'true', '--progress', 'true']
    with (out/'run.log').open('w', encoding='utf-8') as log:
        subprocess.run(command, stdout=log, stderr=subprocess.STDOUT, check=True)
    print(tag, flush=True)

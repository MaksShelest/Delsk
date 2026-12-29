"""Общие идентификаторы для редактора планов и расшифровки результатов."""
import json
from pathlib import Path

CONFIG = Path(__file__).resolve().parents[1] / 'config/vnext'


def catalog(name):
    return json.loads((CONFIG / name).read_text(encoding='utf-8-sig'))


INDUSTRIES = catalog('opening-industries.json')
IDS = tuple(i['industryId'] for i in INDUSTRIES)
LEGACY = tuple(i['industryId'] for i in INDUSTRIES if i.get('legacy'))
BASIC = tuple(i['industryId'] for i in INDUSTRIES if not i.get('advanced'))
MARKET_STYLES = ('off', 'standard', 'conservative', 'active')
POLICIES = catalog('npc-policies.json')
GENERATIONS = tuple(p['id'] for p in POLICIES)
CURRENT, = (p['id'] for p in POLICIES if p['current'] and p['status'] == 'Актуальная')
HYBRIDS = tuple(p['id'] for p in POLICIES if 'hybrid' in p['profiles'])
CLASSIC, = (p['id'] for p in POLICIES if 'reference' in p['profiles'])
if len(set(GENERATIONS)) != len(POLICIES) or len(set(IDS)) != len(INDUSTRIES):
    raise ValueError('Повтор идентификатора в каталоге лаборатории')


def policy_label(kind):
    if kind == 'hybrid-plan-v1':
        return 'Гибридный V1 · ' + kind
    for p in POLICIES:
        if kind == p['technical'] or kind in p.get('aliases', []):
            return f"Алгоритмический {p['number']} · {p['name']} ({p['id']} · {kind})"
    return kind


def opening_catalog(world):
    recipes = {r['id']: r for r in world.get('recipes', [])}
    result = []
    for row in INDUSTRIES:
        recipe = recipes.get(row['recipeId'], {})
        parts = recipe.get('inputs') or []
        if not parts and recipe.get('inputItem'):
            parts = [dict(itemId=recipe['inputItem'], quantity=recipe['inputQuantity'])]
        result.append(dict(row, inputs=parts, quantity=recipe.get('outputQuantity')))
    return result

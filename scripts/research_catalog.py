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
STRATEGY_GENERATIONS = ('V18', 'V19', 'V20')
STRATEGY_ECONOMIES = ('real-economy-v1-21', 'real-economy-v1-22', 'real-economy-v1-23',
                      'real-economy-v1-23-income70', 'real-economy-v1-23-city')
CLASSIC, = (p['id'] for p in POLICIES if 'reference' in p['profiles'])
if len(set(GENERATIONS)) != len(POLICIES) or len(set(IDS)) != len(INDUSTRIES):
    raise ValueError('Повтор идентификатора в каталоге лаборатории')


def strategy_roles(applied):
    """Только фактическая привязка текущей попытки. План у контроля и гибрида общий."""
    cfg = applied.get('configuration') if isinstance(applied, dict) else None
    if not isinstance(cfg, dict) or cfg.get('version') != 'v18-choice-1' or not isinstance(cfg.get('actors'), dict):
        return {}
    return {str(actor): binding['role'] for actor, binding in cfg['actors'].items()
            if isinstance(binding, dict) and binding.get('role') in ('strategy', 'consultant')}


def policy_label(kind, role=None):
    if kind == 'hybrid-plan-v1':
        return 'Гибридный V1 · ' + kind
    for p in POLICIES:
        if kind == p['technical'] or kind in p.get('aliases', []):
            title = 'Алгоритмический'
            if p['id'] in STRATEGY_GENERATIONS and role in ('strategy', 'consultant'):
                title = 'Гибридный · стратег ·' if role == 'strategy' else 'Гибридный · консультант ·'
            return f"{title} {p['number']} · {p['name']} ({p['id']} · {kind})"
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

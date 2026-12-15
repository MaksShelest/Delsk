"""Editable experiment templates, over the existing plan schema and validators.
Author: Шелестов Максим Евгеньевич.
"""
import copy
from research_lab import CURRENT_ECONOMY, DEFAULT

MAPS = [
    dict(label="Речные кварталы · I4", path="scenarios/vnext/small-river.json", economy="config/vnext/economy.i4-mobile-equipment.json"),
    dict(label="Малая долина · I4", path="scenarios/vnext/compact-valley.json", economy="config/vnext/economy.i4-mobile-equipment.json"),
    dict(label="Большой округ · I4", path="scenarios/vnext/large-districts.json", economy="config/vnext/economy.i4-mobile-equipment.json"),
    dict(label='Малая долина · I6-C7.2', path='scenarios/vnext/compact-valley-i6c21.json', economy='config/vnext/economy.i6c72-wages.json'),
    dict(label='Лесной край · I6-C7.2', path='scenarios/vnext/woodland-region-i6c4.json', economy='config/vnext/economy.i6c72-wages.json'),
    dict(label="Четыре квартала", path="scenarios/four-corners-v1.json"),
    dict(label="Городской тракт", path="scenarios/city-corridor-v1.json"),
    dict(label='Карта 1 · базовая', path='scenarios/presentation-map-one-v3.json'),
    dict(label='Карта 2 · другой маршрут', path='scenarios/presentation-map-two-v3.json'),
    dict(label='Карта 3 · пищевые цепочки', path='scenarios/presentation-map-three-v2.json'),
]
# Текущие обычные партии. Исторические MAPS остаются отдельным списком: их профили другие.
CITY_MAPS = [
    dict(label='Малая долина', path='scenarios/vnext/compact-valley-i6c8c.json', economy=CURRENT_ECONOMY, maxNpcs=10),
    dict(label='Лесной край', path='scenarios/vnext/woodland-region-i6c8c.json', economy=CURRENT_ECONOMY, maxNpcs=3),
    dict(label='Длинный тракт', path='scenarios/vnext/long-tract-v1.json', economy=CURRENT_ECONOMY, maxNpcs=10),
]
for choice in CITY_MAPS:
    choice.update(profile='vnext-i6c8d-economic-balance-1', note='Профиль обычной игры с промышленными участками, специализациями и провинциальной поддержкой.')
for choice, historical in zip(CITY_MAPS, MAPS[3:5]):
    choice['historical'] = historical


def city_timeout(ticks):
    return min(14400, max(300, int(ticks) * 4))


def city_plan(name='city-economy', title='Экономика города', ticks=120, seed=42, npcs=3, map_path=None, recording='normal', difficulty=None):
    choice = next(item for item in CITY_MAPS if item['path'] == map_path) if map_path else CITY_MAPS[0]
    plan = dict(version=1, id=name, title=title, scenario=choice['path'], economy=choice['economy'],
                ordinaryNpcCount=int(npcs), ticks=int(ticks), seeds=[int(seed)], repetitions=1, mode='algorithmic',
                ordinaryDifficulty=difficulty or 'Medium', startingIndustry='woodworking',
                electionPolicy=dict(human='ballot-only', ballot='self', continueAfterVictory=True),
                factors=[], recording=recording, timeoutSeconds=city_timeout(ticks))
    return plan


def real_economy_plans():
    plans = []
    for arm, index, profile in [('A', 0, CURRENT_ECONOMY), ('B', 2, CURRENT_ECONOMY),
                                ('C', 0, 'real-economy-v1'), ('D', 2, 'real-economy-v1')]:
        choice = CITY_MAPS[index]
        name = 'I6-C8D' if profile == CURRENT_ECONOMY else 'Real Economy v1'
        plan = city_plan('real-'+arm.lower(), f"{arm} · {choice['label']} · {name}", 10000, map_path=choice['path'])
        plan.update(economy=profile, design=dict(version=1, economy={}, actors=[
            dict(actorId=i, template='Strategic E3', settings={}) for i in range(2, 5)]))
        plans.append(plan)
    return plans


def sustainable_plans():
    profile = 'real-economy-v1-1'
    options = [
        ('full', 'Полная новая экономика', 10000, None, None),
        ('pair', 'Сравнение старой и новой экономики', 10000, 'profile', ['real-economy-v1', profile]),
        ('cart', 'Ручная тележка', 10000, 'cartEnabled', [False, True]),
        ('inputs', 'Стартовое снабжение', 10000, 'startBatches', [1, 3]),
        ('machines', 'Механизация', 10000, 'mechanization', [False, True]),
        ('industry', 'Промышленное развитие', 20000, None, None),
        ('stocks', 'Истощение ресурсов', 30000, None, None),
    ]
    plans = []
    for key, name, ticks, path, values in options:
        plan = city_plan('e52-'+key, 'E5.2 · '+name, ticks, map_path=CITY_MAPS[2]['path'])
        plan.update(economy=profile, design=dict(version=1, economy={}, actors=[
            dict(actorId=i, template='Medium', settings={}) for i in range(2, 5)]))
        if path:
            plan['factors'] = [dict(path=path if path == 'profile' else 'world.rules.enterpriseSupply.'+path, values=values)]
        plans.append(plan)
    return plans


FACTOR_LABELS = {
    'npc.productionPolicy': 'Планирование снабжения и сбыта NPC',
    'npc.difficulty': 'Сложность NPC', 'npc.negotiationsEnabled': 'Переговоры NPC',
    'npc.tradeEnabled': 'Торговля NPC', 'npc.politicsEnabled': 'Политика NPC',
    'npc.logisticsEnabled': 'Логистика NPC', 'npc.cashReserveMinor': 'Денежный резерв NPC, сотые монеты',
    'npc.maximumWageMinor': 'Предел зарплаты NPC, сотые монеты',
    'world.startingCashMinor': 'Стартовые деньги, сотые монеты', 'world.population': 'Население',
    'world.labor.mobilityNumerator': 'Скорость переходов работников: числитель',
    'world.rules.wageAttractionExponent': 'Чувствительность найма к зарплате',
    'world.capitalDemand.bootstrapBaseBudgetMinor': 'Начальный спрос столицы, сотые монеты',
    'world.capitalDemand.demandNumerator': 'Коэффициент спроса: числитель',
}


def presets():
    base = copy.deepcopy(DEFAULT)
    return [
        dict(id='quick', label='Быстрая проверка · 1 прогон', description='120 тиков, seed 42, алгоритмы без LLM. Проверка работы лаборатории, не вывод о балансе.',
             plan=base | dict(id='quick-check', ticks=120, seeds=[42], factors=[])),
        dict(id='baseline', label='Базовое исследование · 3 seed', description='600 тиков, три независимых seed. Одинаковые исходные настройки.',
             plan=base | dict(id='baseline', factors=[])),
        dict(id='difficulty', label='Сравнить сложности · 9 прогонов', description='Easy / Medium / Hard при одинаковых трёх seed. Превосходство одной сложности заранее не предполагается.',
             plan=base | dict(id='difficulty-paired', factors=[dict(path='npc.difficulty', values=['Easy', 'Medium', 'Hard'])])),
        dict(id='negotiations', label='Сравнить переговоры · 6 прогонов', description='Включены / выключены при одинаковых seed. При отсутствии переговорных событий этот опыт не доказывает эффект механизма.',
             plan=base),
    ]

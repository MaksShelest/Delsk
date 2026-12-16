"""Editable experiment templates, over the existing plan schema and validators.
Author: Шелестов Максим Евгеньевич.
"""
import copy
from research_lab import (CLASSIC_ECONOMY, CURRENT_ECONOMY, CURRENT_PROFILE, DEFAULT,
                          ROOT, profile_label, read)


def archive_map(label, name, economy):
    return dict(label=label+' · '+profile_label(economy), path=f'scenarios/vnext/{name}.json', economy=economy)


MAPS = [
    archive_map('Речные кварталы', 'small-river', 'config/vnext/economy.i4-mobile-equipment.json'),
    archive_map('Малая долина', 'compact-valley', 'config/vnext/economy.i4-mobile-equipment.json'),
    archive_map('Большой округ', 'large-districts', 'config/vnext/economy.i4-mobile-equipment.json'),
    archive_map('Малая долина', 'compact-valley-i6c21', 'config/vnext/economy.i6c72-wages.json'),
    archive_map('Лесной край', 'woodland-region-i6c4', 'config/vnext/economy.i6c72-wages.json'),
    dict(label="Четыре квартала", path="scenarios/four-corners-v1.json"),
    dict(label="Городской тракт", path="scenarios/city-corridor-v1.json"),
    dict(label='Карта 1 · базовая', path='scenarios/presentation-map-one-v3.json'),
    dict(label='Карта 2 · другой маршрут', path='scenarios/presentation-map-two-v3.json'),
    dict(label='Карта 3 · пищевые цепочки', path='scenarios/presentation-map-three-v2.json'),
]


def map_geometry(path):
    """Паспорт и миниатюра из того же файла, который попадёт в Runner."""
    scenario = read(ROOT/path)
    layout = scenario['layout']
    width, height = scenario['mapWidth'], scenario['mapHeight']

    def positions(cells):
        return [cell['z']*width + cell['x'] for cell in cells]

    preview = dict(roads=positions(layout['roadCenterCells']),
                   parcels=positions(c for lot in layout['industrialLots'] for c in lot['cells']),
                   resources=positions(c for area in layout['resourceDistricts'] for c in area['cells']),
                   city=positions(c for obj in layout['civicObjects'] for c in obj['footprint']))
    return dict(label=layout['sourceName'], path=path, id=scenario['id'], width=width, height=height,
                maxNpcs=layout['maxParticipants']-1, preview=preview)


def city_map(name, note, *, previous=False, historical=None):
    entry = map_geometry(f'scenarios/vnext/{name}.json')
    entry.update(economy=CURRENT_ECONOMY, profile=CURRENT_PROFILE['id'], note=note)
    if previous:
        entry['label'] += ' · Первая версия'
    if historical:
        entry['historical'] = map_geometry(historical['path']) | dict(economy=historical['economy'])
    return entry


CITY_TICKS = 10_000
TRACT = city_map('long-tract-v2', 'Торговый центр на востоке, промышленные кварталы в центре, крупные месторождения на западе. Два пути для дальних перевозок.')
VALLEY = city_map('compact-valley-i6c8c', 'Ресурсы на западе, участки вдоль дороги в центре и город на востоке.', historical=MAPS[3])
WOODLAND = city_map('woodland-region-i6c8c', 'Лесные массивы на западе и промышленные площадки внутри кольцевой дороги.', historical=MAPS[4])
FIRST_TRACT = city_map('long-tract-v1', 'Просторная карта с дальними месторождениями на западе и рынком на востоке.', previous=True)
CITY_MAPS = [TRACT, VALLEY, WOODLAND, FIRST_TRACT]


def city_timeout(ticks):
    return min(14400, max(300, int(ticks) * 4))


def city_plan(name='city-economy', title='Экономика города', ticks=CITY_TICKS, seed=42, npcs=3, map_path=None, recording='normal', difficulty=None):
    choice = next(item for item in CITY_MAPS if item['path'] == map_path) if map_path else TRACT
    plan = dict(version=1, id=name, title=title, scenario=choice['path'], economy=choice['economy'],
                ordinaryNpcCount=int(npcs), ticks=int(ticks), seeds=[int(seed)], repetitions=1, mode='algorithmic',
                ordinaryDifficulty=difficulty or 'Medium', startingIndustry='woodworking',
                electionPolicy=dict(human='ballot-only', ballot='self', continueAfterVictory=True),
                factors=[], recording=recording, timeoutSeconds=city_timeout(ticks))
    return plan


def real_economy_plans():
    plans = []
    for arm, choice, profile in [('A', VALLEY, CLASSIC_ECONOMY), ('B', FIRST_TRACT, CLASSIC_ECONOMY),
                                 ('C', VALLEY, 'real-economy-v1'), ('D', FIRST_TRACT, 'real-economy-v1')]:
        name = profile_label(profile)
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
        plan = city_plan('e52-'+key, 'E5.2 · '+name, ticks, map_path=FIRST_TRACT['path'])
        plan.update(economy=profile, design=dict(version=1, economy={}, actors=[
            dict(actorId=i, template='Medium', settings={}) for i in range(2, 5)]))
        if path:
            plan['factors'] = [dict(path=path if path == 'profile' else 'world.rules.enterpriseSupply.'+path, values=values)]
        plans.append(plan)
    return plans


INDUSTRIAL_PROFILE = 'real-economy-v1-2'


def industrial_plans(profile):
    """Базовые значения и индексы объектов берём из проекции Runner для этой сборки."""
    if profile['id'] != INDUSTRIAL_PROFILE:
        raise ValueError('Для планов E5.4 нужна Реалистичная экономика 1.2')
    w = profile['world']

    def item(section, key):
        node = w
        for field in section.split('.'):
            node = node[field]
        index = next(i for i, obj in enumerate(node) if obj['id'] == key)
        return f'{section}.{index}'

    def axis(path, *alternatives):
        value = w
        for key in path.split('.'):
            value = value[int(key)] if isinstance(value, list) else value[key]
        return dict(path='world.'+path, values=list(dict.fromkeys([value, *alternatives])))

    def plan(key, name, factors=(), *, ticks=CITY_TICKS, npcs=3, seeds=1, fixed=False, single=False):
        result = city_plan('e54-'+key, 'E5.4 · '+name, ticks, npcs=npcs)
        result.update(economy=INDUSTRIAL_PROFILE, seeds=list(range(42, 42+seeds)))
        if factors:
            actors = [dict(actorId=i, template='Medium', settings={}) for i in range(2, npcs+2)]
            if fixed:
                for actor, industry in zip(actors, ('woodworking', 'dairy', 'materials')):
                    actor['industry'] = industry
            result.update(factors=list(factors), design=dict(version=1, economy={}, actors=actors))
            if single:
                result['design']['oneAtATime'] = True
        return result

    return [
        plan('standard', 'Стандартная экономика'),
        plan('industry', 'Промышленное развитие', ticks=30_000),
        plan('labor', 'Рынок труда', [
            axis(item('recipes', 'saw_planks')+'.requiredStaff', 6, 12),
            axis(item('buildingTypes', 'woodworking')+'.levels.0.wageMinor', 4, 6),
            axis('labor.industrial.retentionTicks', 30, 90),
            axis('labor.growthPeriodTicks', 120, 360),
        ], fixed=True, single=True),
        plan('transport', 'Транспорт и механизация', [
            axis('rules.enterpriseSupply.cartEnabled', False, True),
            axis(item('rules.fleet.models', 'sputnik20')+'.priceMinor', 25_000, 50_000),
            axis('logistics.purchasePriceMinor', 10_000, 30_000),
            axis(item('equipmentTypes', 'extract_forest')+'.levels.0.priceMinor', 12_000, 30_000),
            axis('rules.services.costMarkupBasisPoints', 10_000, 18_000),
        ], fixed=True, single=True),
        plan('sectors', 'Отраслевой баланс', [
            dict(path='actor.2.industry', values=['woodworking', 'food', 'dairy', 'materials']),
        ], fixed=True, seeds=3),
        plan('competition', 'Конкуренция', [dict(path='ordinary.npcCount', values=[6, 10])],
             npcs=10, seeds=3),
        plan('versions', 'Сравнение версий', [
            dict(path='profile', values=['real-economy-v1-1', INDUSTRIAL_PROFILE]),
        ], seeds=3),
    ]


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

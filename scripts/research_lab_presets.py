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
    if layout.get('mainRoadCells'):
        preview['main'] = positions(layout['mainRoadCells'])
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
TRACT = city_map('long-tract-v3', 'Длинный тракт v3. Старая дорога соединяет город и удалённые ресурсы. К участкам ведут грунтовые ответвления.')
TRACT['label'] += ' · Версия 3'
SECOND_TRACT = city_map('long-tract-v2', 'Торговый центр на востоке, промышленные кварталы в центре, крупные месторождения на западе. Два пути для дальних перевозок.')
SECOND_TRACT['label'] += ' · Версия 2'
NEW_VALLEY = city_map('compact-valley-v2', 'Малая долина v2. Короткая магистраль со старым покрытием.')
NEW_VALLEY['label'] += ' · Версия 2'
VALLEY = city_map('compact-valley-i6c8c', 'Ресурсы на западе, участки вдоль дороги в центре и город на востоке.', historical=MAPS[3])
WOODLAND = city_map('woodland-region-i6c8c', 'Лесные массивы на западе и промышленные площадки внутри кольцевой дороги.', historical=MAPS[4])
FIRST_TRACT = city_map('long-tract-v1', 'Просторная карта с дальними месторождениями на западе и рынком на востоке.', previous=True)
CITY_MAPS = [TRACT, NEW_VALLEY, SECOND_TRACT, VALLEY, WOODLAND, FIRST_TRACT]


def city_timeout(ticks):
    return min(14400, max(300, int(ticks) * 4))


def ordered_profiles(catalog):
    """Только очередность отображения. Статус выпуска назначает общий каталог."""
    def rank(row):
        if row['status'] == 'current':
            return (0,)
        if row['key'] == CLASSIC_ECONOMY:
            return (2,)
        if 'choice' in row and row['status']!='research':
            return (1, tuple(-int(n) for n in row['version'].split('.')))
        return ({'custom':3, 'research':4, 'diagnostic':5}.get(row['status'], 6),)
    return sorted(catalog, key=rank)


def city_plan(name='city-economy', title='Экономика города', ticks=CITY_TICKS, seed=42, npcs=3, map_path=None, recording='normal', difficulty=None, *, human='algorithmic'):
    choice = next(item for item in CITY_MAPS if item['path'] == map_path) if map_path else TRACT
    plan = dict(version=1, id=name, title=title, scenario=choice['path'], economy=choice['economy'],
                ordinaryNpcCount=int(npcs), ticks=int(ticks), seeds=[int(seed)], repetitions=1, mode='algorithmic',
                ordinaryDifficulty=difficulty or 'Medium', startingIndustry='woodworking',
                electionPolicy=dict(human=human, ballot='self', continueAfterVictory=True),
                factors=[], recording=recording, timeoutSeconds=None)
    return plan


def new_lab_plan():
    """Только новая форма. Сохранённые планы и исторические шаблоны не мигрируют."""
    from research_catalog import CURRENT
    from research_lab import LAB_PROFILE
    plan = city_plan()
    plan.update(economy=LAB_PROFILE['key'], researchMode='fast',
                generations={str(i): CURRENT for i in range(1, plan['ordinaryNpcCount']+2)})
    return plan


def real_economy_plans():
    plans = []
    for arm, choice, profile in [('A', VALLEY, CLASSIC_ECONOMY), ('B', FIRST_TRACT, CLASSIC_ECONOMY),
                                 ('C', VALLEY, 'real-economy-v1'), ('D', FIRST_TRACT, 'real-economy-v1')]:
        name = profile_label(profile)
        plan = city_plan('real-'+arm.lower(), f"{arm} · {choice['label']} · {name}", 10000, map_path=choice['path'], human='ballot-only')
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
        plan = city_plan('e52-'+key, 'E5.2 · '+name, ticks, map_path=FIRST_TRACT['path'], human='ballot-only')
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
        result = city_plan('e54-'+key, 'E5.4 · '+name, ticks, npcs=npcs, map_path=SECOND_TRACT['path'], human='ballot-only')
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


LIVING_PROFILE = 'real-economy-v1-3'


def living_plans(profile):
    """Текущая конфигурация из Runner. Описания не становятся параметрами симуляции."""
    if profile['id'] != LIVING_PROFILE:
        raise ValueError('Для планов E5.5 нужна Реалистичная экономика 1.3')
    world = profile['world']
    models = world['rules']['fleet']['models']
    car = next(i for i, model in enumerate(models) if model['id'] == 'sputnik20')
    machine = next(i for i, model in enumerate(models) if model['id'] == 'trakt_d1')
    supply = 'world.rules.enterpriseSupply.continuous.'
    city = 'world.rules.cityDemand.'
    trade = 'world.rules.productionContent.trade.'
    truck = f'world.rules.fleet.models.{car}.'
    paver = f'world.rules.fleet.models.{machine}.'
    plans, guides = [], {}

    def add(key, title, description, hypothesis, metrics, interpretation, *axes, ticks=CITY_TICKS, seeds=1, npcs=3,
            fixed=False, single=False):
        plan = city_plan('e55-'+key, 'E5.5 · '+title, ticks, npcs=npcs, human='ballot-only')
        plan.update(economy=LIVING_PROFILE, seeds=list(range(42, 42+seeds)))
        if axes or fixed:
            actors = [dict(actorId=i, template='Medium', settings={}) for i in range(2, npcs+2)]
            if fixed:
                for actor, industry in zip(actors, ('woodworking', 'dairy', 'materials')):
                    actor['industry'] = industry
            plan.update(factors=[dict(path=k, values=list(dict.fromkeys(values))) for k, values in axes],
                        design=dict(version=1, economy={}, actors=actors))
            if single:
                plan['design']['oneAtATime'] = True
        plans.append(plan)
        guides[plan['id']] = dict(description=description, hypothesis=hypothesis, metrics=metrics, interpretation=interpretation)

    add('versions', 'Контроль экономики 1.2 и 1.3', 'На новой карте меняется весь профиль экономики.',
        'Подвоз и спрос повысят оплаченный выпуск.', 'Загрузка, оплата продукции, время без сырья.',
        'Сравните пары одинаковых seed. Отдельный эффект дороги здесь не измерен.',
        ('profile', [INDUSTRIAL_PROFILE, LIVING_PROFILE]), seeds=3)
    add('supply', 'Непрерывное снабжение', 'Динамический расчёт запаса и три фиксированных предела.',
        'Запаса на несколько партий хватит до следующего рейса.', 'Тики без сырья, долгие остановки, оборотные средства.',
        'Если остановок меньше, проверьте, сколько денег осталось на оплату смен.',
        (supply+'targetBatches', [0, 1, 3, 6]), fixed=True)
    add('delegation', 'Эффективность делегирования', 'Отдельно меняем оплату своих водителей и наёмных перевозчиков.',
        'Оплаченные перевозки высвободят время владельца.', 'Личные поездки, плечи с водителем, затраты на логистику.',
        'Сравните затраты с дополнительной выручкой. Свободное время учитывайте отдельно.',
        ('world.logistics.wageMinor', [5, 3, 8]), ('world.rules.services.driverWageMinor', [5, 3, 8]), single=True)
    add('consumption', 'Потребительский спрос населения', 'Доля зарплат для покупок в городе и адаптивный режим.',
        'Часть выданной зарплаты вернётся в кассы местных предприятий.', 'Доход жителей, покупки, удовлетворение потребностей.',
        'Контроль равен 0%. В адаптивном режиме доля зависит от дохода на жителя. Помощь выделена отдельно.',
        (city+'wagePercent', [0, 20, 40, 60, 80]), (city+'dynamicShare', [False, True]), single=True)
    add('aid', 'Социальная продовольственная программа', 'Расходы казны, адресная помощь и запас.',
        'Небольшой резерв сократит пропуски потребления.', 'Порции, помощь, запас, остаток казны.',
        'Сопоставьте режимы без расходов, с прямой помощью, с резервом и их сочетание при том же доходе.',
        (city+'aidPercent', [3, 0, 1]), (city+'reserveLimit', [4, 0]), (city+'targetedAid', [True, False]), single=True)
    add('local', 'Внутренний рынок', 'Заказы на пополнение в одном составе поставщиков.',
        'Повторные заявки свяжут предприятия разных отраслей.', 'Пары покупателей и продавцов, заявки, оплата между предприятиями.',
        'Считать нужно полученную оплату. Новые заявки без расчёта не увеличивают оборот.',
        (supply+'localOrders', [False, True]), npcs=6, seeds=3)
    add('capital', 'Конкуренция со столицей', 'Меняется надбавка столицы к базовой цене.',
        'При дорогом импорте вырастут местные продажи.', 'Импорт, доля местного сбыта, сопоставимые цены.',
        'Проверьте, что замещение импорта сопровождалось продажами, а не остановкой покупателя.',
        (trade+'spreadPercent', [50, 100, 175]), npcs=6)
    add('shortage', 'Дефицит внешних товаров', 'Число периодов дефицита за один цикл.',
        'Местные поставщики частично закроют паузы импорта.', 'Товаро-тики дефицита, выпуск, местные продажи.',
        'Сопоставьте длительность нулевого остатка с исполнением местных заявок.',
        (trade+'shortagePeriods', [0, 1, 2]), npcs=6)
    add('sectors', 'Баланс отраслей', 'У второго участника меняется стартовая специализация.',
        'Состав соседей повлияет на реализованный выпуск.', 'Выручка, простой, инвестиции, время первой продажи.',
        'Сравните того же участника с теми же соседями на нескольких seed.',
        ('actor.2.industry', ['woodworking', 'food', 'dairy', 'materials']), fixed=True, seeds=3)
    add('machines', 'Окупаемость механизации', 'Выбор механизации предпринимателем при неизменных ценах.',
        'Автоматизация позволит продать больше продукции.', 'Инвестиции, работа техники, оплаченная продукция, свободный остаток.',
        'Проверьте покупку и эксплуатацию. Отсутствие покупки не даёт срока окупаемости.',
        ('world.rules.enterpriseSupply.mechanization', [False, True]), ticks=20_000)
    add('road', 'Влияние старой дороги', 'Одна геометрия, разные покрытия магистрали.',
        'Старая дорога ускорит дальние перевозки относительно грунтовки.', 'Путь по покрытиям, скорость, заполнение, задержки.',
        'Проверяйте долю пути по магистрали. Пустая дорога не даёт оценки скорости.',
        ('map.mainRoadSurface', ['Dirt', 'OldRoad', 'Improved', 'Highway']))
    add('transport', 'Экономическая эффективность транспорта', 'По одному меняем цену и грузовой объём Спутника.',
        'Ранний автомобиль сократит время владельца в пути.', 'Тик покупки, пробег, пустые плечи, выпуск и оплата.',
        'Сверяйте загрузку машины с оборотом и расходами на подвоз.',
        (truck+'priceMinor', [models[car]['priceMinor'], 25000, 50000]),
        (truck+'capacityVolume', [models[car]['capacityVolume'], 60, 150]), single=True)
    add('construction', 'Самостоятельное строительство дорог', 'Цена дорожной машины и второй ступени покрытия.',
        'Более доступная техника ускорит первые улучшения.', 'Покупки техники, выполненные этапы, дорожные расходы.',
        'Нулевое число построек означает отсутствие наблюдаемой отдачи. Проверьте решения о покупке и доступность материалов.',
        (paver+'priceMinor', [models[machine]['priceMinor'], max(1, models[machine]['priceMinor']//2)]),
        ('world.rules.roads.stages.1.priceMinor', [250, 125]), single=True, npcs=6, ticks=30_000)
    add('long', 'Долгосрочное развитие города', 'Поздние интервалы после стартовой помощи.',
        'После истощения ближних запасов выпуск сохранится.', 'Выпуск по окнам, дальняя добыча, простои и остатки.',
        'Сравните равные поздние и ранние окна. Продолжение мира не является новым seed.', ticks=30_000)
    add('competition', 'Конкуренция десяти NPC', 'Одинаковое начало состава в двух размерах города.',
        'Рост числа предприятий создаст торговые пары и нагрузку на дороги.', 'Число пар, активные средства, задержки.',
        'Сопоставьте оборот на предприятие и отдельно общий результат.',
        ('ordinary.npcCount', [6, 10]), npcs=10, seeds=3)
    add('small', 'Маленький город с тремя NPC', 'Три независимых мира с обычным выбором отраслей.',
        'Даже в малом городе появится оплаченная местная торговля.', 'Состав отраслей, торговые пары, расходы населения.',
        'Отделите случай отсутствия поставщика от отказа купить у доступного.', seeds=3)
    add('money', 'Денежный баланс и инфляция', 'Долгая серия с разной долей дохода для местных покупок.',
        'Возврат зарплат изменит оборот и цены без нарушения денежного баланса.', 'Денежная масса, притоки, оттоки, цены по товарам.',
        'Сопоставьте цены одного товара в одном канале. Рост кассы сам по себе не доказывает инфляцию.',
        (city+'wagePercent', [0, 40, 80]), ticks=30_000)
    return plans, guides


def previous_guides():
    """Пояснения к прежним схемам. Карта, оси, состав и горизонт берутся из самих планов."""
    notes = {
        'e52-full': ('Проверка устойчивости старта', 'После окончания стартового запаса производство продолжится.', 'Выпуск, остатки сырья, деньги'),
        'e52-pair': ('Сравнение выпусков экономики', 'Изменение снабжения сократит простои.', 'Выпуск и доля простоев'),
        'e52-cart': ('Проверка ручной доставки', 'Тележка сократит время подвоза.', 'Время в пути, объём поставок'),
        'e52-inputs': ('Размер первой поставки', 'Больший запас поможет запустить цех до первых продаж.', 'Первый выпуск и первая продажа'),
        'e52-machines': ('Доступность машин', 'Механизация увеличит выпуск на работника.', 'Производительность, расходы на технику'),
        'e52-industry': ('Развитие после старта', 'Доход позволит расширить производство.', 'Уровни предприятий, инвестиции'),
        'e52-stocks': ('Долгий горизонт добычи', 'Исчерпание близких ресурсов увеличит простои.', 'Остаток месторождений, расстояния'),
        'e54-standard': ('Контрольный старт', 'Город сможет продолжить производство без новой помощи.', 'Выручка, выпуск, поддержка'),
        'e54-industry': ('Развитие промышленности', 'Предприятия смогут оплачивать расширение из выручки.', 'Уровни цехов, зарплаты, продажи'),
        'e54-labor': ('Найм в разных условиях', 'Изменение условий найма отразится на выпуске.', 'Вакансии, занятость, фонд оплаты'),
        'e54-transport': ('Доступность перевозок', 'Снижение издержек подвоза ускорит поставки.', 'Рейсы, расходы, простой'),
        'e54-sectors': ('Сравнение отраслей', 'Жизнеспособность зависит от выбранного производства.', 'Выпуск и прибыль по отраслям'),
        'e54-competition': ('Конкуренция за работников и спрос', 'Большее число предприятий уменьшит долю продаж каждого.', 'Продажи на участника, занятость'),
        'e54-versions': ('Сравнение выпусков на одной карте', 'Новые правила улучшат использование мощностей.', 'Оплаченный выпуск, загрузка')
    }
    for plan in real_economy_plans():
        notes[plan['id']] = ('Контрольный вариант A–D', 'Геометрия карты и правила экономики повлияют на темп развития.',
                             'Время до первой продажи, капитал, занятость')
    return {key:dict(description=title,hypothesis=hypothesis,metrics=metrics,
                     interpretation='Сопоставляйте одинаковые seed и отмечайте различия карты и правил.')
            for key,(title,hypothesis,metrics) in notes.items()}


def production_plans(profile):
    """Фиксируем специализации в обеих ветках, включая владельца."""
    if profile['id'] != 'real-economy-v1-5':
        raise ValueError('Для E5.6.2 нужна экономика 1.5')
    world = profile['world']
    car = next(i for i, m in enumerate(world['rules']['fleet']['models']) if m['id'] == 'sputnik20')
    machine = next(i for i, m in enumerate(world['equipmentTypes']) if m['id'] == 'extract_forest')
    plans, guides = [], {}

    def add(key, title, path, values, description, hypothesis, metrics, interpretation):
        plan = city_plan('e562-'+key, 'E5.6.2 · '+title, ticks=3000, npcs=6)
        plan.update(economy=profile['id'], startingIndustry='food',
                    opening=dict(mode='manual', frozen=['food', 'dairy', 'materials', 'dairy',
                                                       'woodworking', 'woodworking', 'materials']),
                    factors=[dict(path=path, values=values)], design=dict(version=1, economy={},
                    actors=[dict(actorId=i, template='Medium', settings={}) for i in range(2, 8)]))
        plans.append(plan)
        guides[plan['id']] = dict(description=description, hypothesis=hypothesis,
                                  metrics=metrics, interpretation=interpretation)

    add('profiles', 'Сравнение экономики 1.4 и 1.5', 'profile', ['real-economy-v1-4', profile['id']],
        'Два профиля на Длинном тракте v3 с семью одинаково распределёнными отраслями.',
        'Регулярный подвоз и более длинная партия сократят время без сырья.',
        'Загрузка, выпуск, оплаченные продажи, занятость и инвестиции.',
        'Сопоставьте выпуск и поступления при том же seed. Это совокупный эффект профиля.')
    add('cycle', 'Длительность производственного цикла', 'world.rules.workshops.cyclePercent', [100, 125, 150],
        'Длительность в процентах базовой. Ставка цеха изменяется обратно пропорционально.',
        'При дефиците сырья длинная партия удержит работников при близком выпуске.',
        'Загрузка, мощность, выпуск, оплата труда за партию, спрос жителей.',
        'Рост процента при меньшем выпуске может объясняться одной длительностью.')
    add('supply', 'Пропускная способность снабжения', 'world.rules.enterpriseSupply.continuous.targetBatches', [0, 2, 5],
        'Автоматический запас и две фиксированные цели в партиях.',
        'Упреждающая отправка уменьшит простои из-за задержки поставок.',
        'Потребность, поступления, расход, ожидание и оборотные средства.',
        'Проверьте каждый обязательный компонент и свободное место приёмки.')
    add('truck', 'Эффективность транспорта', f'world.rules.fleet.models.{car}.capacityVolume', [80, 100, 120],
        'Три вместимости Спутника при неизменной цене.',
        'На дальнем маршруте полный кузов позволит реже ездить за тем же объёмом.',
        'Оборот, заполнение, ожидание, доставленный объём и расходы.',
        'Сравнивайте действующие маршруты. Без покупки машины эффект не определён.')
    add('extraction', 'Производительность добывающей техники', f'world.equipmentTypes.{machine}.levels.0.cycleTicks', [2, 3, 4],
        'Длительность цикла лесной техники первого уровня.',
        'Замедление добычи снизит выпуск там, где автомобиль успевает вывозить сырьё.',
        'Потенциал, добыча, время полного накопителя, объём поставок и выпуск.',
        'При длительном ожидании вывоза дополнительная скорость может не окупиться.')
    return plans, guides


def industry_plans():
    plans, guides = [], {}
    def add(key, title, path, values, hypothesis, metrics, count=3):
        plan = city_plan('e564-'+key,'E5.6.4 · '+title, ticks=15000, npcs=count)
        plan.update(economy='real-economy-v1-7', factors=[dict(path=path,values=values)],
                    design=dict(version=1, economy={}, actors=[
                        dict(actorId=i, template='Medium', settings={}) for i in range(2,count+2)]))
        plans.append(plan)
        guides[plan['id']] = dict(description=title+' · '+', '.join(map(str,values)), hypothesis=hypothesis,
            metrics=metrics, interpretation='Сравните одинаковые seed, оплаченные сделки и физическую выдачу. Учитывайте начальные активы.')

    prefix = 'world.rules.industry.'
    add('profiles','Экономика 1.6 и 1.7','profile',['real-economy-v1-6','real-economy-v1-7'],
        'Рост внутреннего спроса компенсирует расходы на обслуживание.','Загрузка, капитал, местный оборот и расходы')
    add('demand','Влияние потребления населения','world.rules.cityDemand.wagePercent',[0,10,20,40],
        'Бюджет увеличит продажи при наличии товара на полках.','Финансирование, расходы по категориям и дефицит')
    add('remote','Влияние удалённой занятости',prefix+'remotePercent',[0,10,15,25],
        'Внешняя зарплата поддержит покупки, но сократит предложение частного труда.','Доходы, найм и выпуск')
    add('tax','Влияние налога с продаж',prefix+'salesTax',[0,3,5,10],
        'Поступления в казну зависят и от числа сделок.','Налог, оборот и внешняя помощь')
    add('service','Влияние обслуживания предприятий',prefix+'plantUse',[0,100],
        'Расход материалов создаст повторные заказы.','Состояние, эффективность, запчасти, оплаченные поставки')
    add('market','Внутренняя торговля и специализация','actor.2.industry',['woodworking','dairy','materials','food'],
        'Смена специализации второго участника изменит число поставщиков.','Ассортимент, причины отказа, концентрация')
    add('tech','Высокотехнологичная промышленность',prefix+'pilotFactories',[False,True],
        'Готовые химический, металлургический и электронный заводы сократят зависимость от импорта.',
        'Выпуск, импорт, зарплаты, изменение капитала с учётом стартовых предприятий')
    add('size','Малый и крупный город','ordinary.npcCount',[3,9],
        'При десяти участниках вырастет разнообразие предложения.','Оборот на участника, спрос и конкуренция',9)
    return plans, guides


def automation_plans():
    plans, guides = [], {}
    for key, title, purpose, metrics in [
        ('control','Контрольная экономика 1.7','Воспроизвести ручное снабжение и разовые рейсы.','Загрузка, голодание, переназначения'),
        ('baseline','Алгоритмические NPC 1.8','Оценить постоянный вывоз при тех же ценах.','Рейсы на настройку, выпуск, часы владельца'),
        ('hybrid','Гибридные NPC 1.8','Сопоставить принятые намерения и покупки. Выберите установленную модель Ollama.','Ответы, fallback, принятые команды и задержка'),
        ('distance','Автоматизация на длинной карте','Проверить длинное плечо снабжения.','Пустой пробег, ожидание водителя и сырья'),
        ('retail','Внутренняя торговля 1.8','Проверить потребности и физическую выдачу.','Оплачено, выдано, оборот и доля местного сбыта'),
        ('pair','Сравнение двух миров','Сравнить версии 1.7 и 1.8 в двух заданиях. Для одновременного запуска нужны два свободных слота.','Загрузка, выпуск, выручка и скорость каждого мира')]:
        long_map = key in ('distance','retail','pair')
        plan = city_plan('e60-'+key,'E6.0 · '+title, ticks=4000 if long_map else 5000,
                         npcs=5, map_path=(TRACT if long_map else VALLEY)['path'])
        plan['economy'] = 'real-economy-v1-7' if key=='control' else 'real-economy-v1-8'
        if key=='pair':
            plan['design']=dict(version=1,economy={},actors=[
                dict(actorId=i, template='Medium',settings={}) for i in range(2,7)])
            plan['factors']=[dict(path='profile', values=['real-economy-v1-7','real-economy-v1-8'])]
        if key=='hybrid':
            plan.update(mode='hybrid',modelProvider='ollama',modelStudy='continue',
                        modelData=dict(ollama=dict(endpoint='http://127.0.0.1:11434/',model='qwen3.5:4b'),
                                       runtime=dict(queueCapacity=5,timeoutMilliseconds=20000)))
        plans.append(plan)
        guides[plan['id']] = dict(description=title+' · '+('Длинный тракт v3' if long_map else 'Малая долина i6c8c')+
            f" · 5 NPC Medium · seed 42 · {plan['ticks']} тиков", hypothesis=purpose, metrics=metrics,
            interpretation='Сравнивайте одинаковые карты и seed. Одна пара не показывает разброс. Время LLM зависит от оборудования.')
    return plans, guides


def planning_plans(recovery=False):
    plans, guides = [], {}
    for key, title in [('pair','Сравнение V2 E6.3 и планирования E6.3.1'),
                       ('mixed','Смешанный город с двумя версиями V2')]:
        version = 'V2R6311' if recovery else 'V2P631'
        if recovery:
            title = title.replace('планирования E6.3.1','коррекции E6.3.1.1')
        plan = city_plan(('e6311-' if recovery else 'e631-')+key,
                         ('E6.3.1.1 · ' if recovery else 'E6.3.1 · ')+title, ticks=6000, npcs=6, map_path=TRACT['path'])
        plan['economy'] = 'real-economy-v1-8'
        if key=='pair':
            plan['factors'] = [dict(path='npc.generation', values=['V2',version])]
        else:
            plan['generations'] = {str(i): version if i%2 else 'V2' for i in range(1,8)}
        plans.append(plan)
        guides[plan['id']] = dict(description=f'{title} · Длинный тракт v3 · 7 участников · Medium',
            hypothesis=('Улучшают ли пересмотр вложений и выбор рецепта поток при работающей технике?' if recovery else
                        'Помогает ли расчёт последовательности рейсов повысить денежный поток?'),
            metrics='Оплаты, денежный поток, простои, резерв и медиана капитала',
            interpretation='Планирование экспериментальное. Меняйте seed и проверяйте результаты отдельных участников.')
    return plans, guides


def entrepreneur_plans():
    plans, guides = [], {}
    for key, title in [('control','V1 · контроль'), ('new','V2 · предприниматель'),
                       ('pair','V1 и V2 · парное сравнение'), ('mixed','V1 против V2 · смешанный город')]:
        count = 10 if key=='mixed' else 5
        plan = city_plan('e62-'+key, 'E6.2 · '+title, ticks=15000, npcs=count-1, map_path=TRACT['path'])
        plan['economy'] = 'real-economy-v1-8'
        if key=='pair':
            plan['factors'] = [dict(path='npc.generation', values=['V1','V2'])]
        else:
            plan['generations'] = {str(i):'V2' if key=='new' or key=='mixed' and i%2==0 else 'V1'
                                   for i in range(1,count+1)}
        plans.append(plan)
        guides[plan['id']] = dict(description=f'{title} · Длинный тракт v3 · {count} участников · Medium · seed 42',
            hypothesis='Влияет ли планирование V2 на фактическую загрузку и оплаченный сбыт?',
            metrics='Партии, выручка, простой линий, остатки и капитал по участникам',
            interpretation='Сравните одинаковые позиции в двух мирах. Для смешанного города повторите опыт со сменой позиций.')
    return plans, guides

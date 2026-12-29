"""Ограниченная по числу строк сводка исследователя."""
import csv
import json
from collections import Counter, deque

from research_analysis import clean
from research_catalog import INDUSTRIES, policy_label, strategy_roles
from research_health import cell, expansion_text, matching_diagnostics, motion_text, participant, reason
from research_lab import profile_label
from research_run_detail import detail
from research_industry import tables as industry_tables

NA = 'нет данных'


def fmt(x):
    if x is None:
        return NA
    if isinstance(x, float):
        return f'{x:.3f}'.rstrip('0').rstrip('.')
    if isinstance(x, (dict, list)):
        x = json.dumps(x, ensure_ascii=False, separators=(', ', '='))
    return str(x).replace('|', '\\|').replace('\n', ' ').replace('<', '&lt;')


def share(n, d):
    return f'{n}/{d} ({100*n/d:.1f}%)' if d and n is not None else NA


def table(headers, rows):
    def line(items):
        return '| ' + ' | '.join(map(fmt, items)) + ' |'
    if not rows:
        return []
    keep = [i for i in range(len(headers)) if any(row[i] not in (None, '') for row in rows)]
    if not keep:
        return []
    return [line(headers[i] for i in keep), line(['---'] * len(keep)),
            *(line('—' if row[i] is None else row[i] for i in keep) for row in rows), '']


def pairs(data, keys):
    labels = dict(requests='Запрошено решений', validIntents='Валидные ответы', revalidatedSelections='После проверки состояния',
                  appliedDecisions='Применено', fallbacks='Замены', latency='Задержка, мс', created='Поставлено в очередь',
                  sent='Передано адаптеру', completed='Завершено адаптером', responses='Успешные ответы', timeouts='Тайм-ауты',
                  discarded='Отброшено при публикации', errors='Ошибки', inputBytes='Вход, Б', outputBytes='Выход, Б',
                  queueMs='В очереди', latencyMs='Запросы', promptMs='Подготовка', validationMs='Проверка',
                  serverGenerationMs='Генерация', serverPromptMs='Обработка на сервере', serverLoadMs='Загрузка')
    return ' · '.join(f'{labels[key]} {fmt(data.get(key))}' for key in keys if data.get(key) is not None)


def coins(value):
    if not isinstance(value, int):
        return None
    whole, cents = divmod(abs(value), 100)
    return ('−' if value < 0 else '') + f'{whole},{cents:02d}'


def simulation_section(health):
    lines = ['## Состояние симуляции', '', '**'+health['title']+'**', '']
    if health['overview']:
        lines += [health['overview'], '']
    for key, label in [('alerts', 'Длительные ожидания'), ('limits', 'Ограничения диагностики'),
                       ('delays', 'Наибольшие задержки и взаимные ожидания'), ('routes', 'Незавершённые маршруты'),
                       ('downtime', 'Простои и заполнение накопителей'), ('expansion', 'Условия расширения')]:
        if health[key]:
            lines += ['### '+label, '', *('- '+fmt(note) for note in health[key]), '']
    return lines + [health['note'], '']


SPECIALTIES = {i['industryId']: i['name'].lower() for i in INDUSTRIES}
GOALS = {'Idle': 'ожидание', 'SellProvincialOutput': 'сбыт продукции в регионе', 'BuildProduction': 'строительство производства',
         'SelectRecipe': 'выбор рецепта', 'AdjustWage': 'пересмотр зарплаты', 'Expansion': 'расширение',
         'BuyHandcart': 'покупка тележки', 'BuyVehicle': 'покупка машины', 'StageOutputAtExchange': 'доставка на биржу'}
MONEY = {'DurablePurchase':'жители из накоплений', 'ResidentPurchase': 'жители', 'MunicipalFood': 'продовольственная помощь',
         'CapitalSettlement': 'сбыт в столицу', 'DeliveryPayment': 'поставки', 'PickupPayment': 'выкуп на рынке',
         'ProvincialOutputPurchase': 'региональный сбыт', 'ProvincialParcelGrant': 'поддержка на землю',
         'ProvincialOperatingReserve': 'стартовый резерв', 'ProvincialConstructionGrant': 'поддержка на стройку',
         'Energy': 'энергия', 'Wages': 'зарплаты', 'LogisticsWages': 'зарплаты логистики',
         'PlotPurchase': 'покупка земли', 'ParcelPurchase': 'промышленная площадка', 'Construction': 'строительство',
         'EquipmentPurchase': 'покупка техники', 'VehiclePurchase': 'покупка машины', 'HandcartPurchase': 'тележка'}
ASSETS = {'ParcelPurchased': 'промышленных площадок', 'PlotPurchased': 'отдельных участков',
          'LogisticsPurchased': 'линий', 'BuildingConstructed': 'построек'}


def main_items(amounts, *, money=False):
    if amounts is None:
        return NA
    labels = []
    for code, n in Counter(amounts).most_common(3):
        labels.append(f"{fmt(MONEY.get(code, code) if money else reason(code))} {coins(n) if money else n}")
    return ', '.join(labels) or 'нет'


def entrepreneur_section(data, human):
    people = [person for person in data['participants'] if person['actor'] != 1 or human == 'algorithmic']
    if not people:
        return []
    lines = ['## Предприниматели', '',
             'Суммы в монетах. Сбыт включает оплаченные товары по проводкам продавца. '
             'Продукция определяется по выходам рецептов при совпадении оплат с журналом событий. Поступления и списания '
             'включают поддержку и переводы через эскроу. Показаны три крупнейшие статьи каждого направления. '
             'Загрузка — тики с продвижением работы среди наблюдавшихся тиков всех цехов.', '']
    for person in people:
        actor, specialty = person['actor'], person['specialization']
        finance = person['finance'] or {}
        product = ''
        if 'productSalesMinor' in finance:
            product = f", из них продукция {finance['productUnitsSold']} ед. на {coins(finance['productSalesMinor'])}"
        output = person['production'] or {}
        items = output.get('output')
        equipment = person['vehicles']
        owned = (', '.join(f'№{n}' for n in equipment) or 'нет') if equipment is not None else NA
        cart = '' if person['handcartTick'] is None else (
            f" · тележка с t{person['handcartTick']} · в движении {fmt(person['cartTicks'])} тиков")
        movement = person.get('movement')
        activity = motion_text(movement)
        if movement is None and person.get('destination'):
            activity = 'цель ' + cell(person['destination'])
        delay = movement.get('longWait') if movement else None
        expansion = ' / '.join(expansion_text(quote) for quote in person['expansion'])
        goal = GOALS.get(person['goal'], person['goal'])
        buildings = person['buildings']
        if buildings is not None:
            buildings = {SPECIALTIES.get(name, name): n for name, n in buildings.items()}
        changes = ', '.join(f'{label} {person["acquired"][key]}' for key, label in ASSETS.items()
                            if key in (person['acquired'] or {}))
        lines += [
            f"### {participant(actor)} · {fmt(SPECIALTIES.get(specialty, specialty))}", '',
            f"- Деньги {fmt(coins(person['openingMinor']))} → {fmt(coins(person['closingMinor']))} "
            f"· доступны {fmt(coins(person['availableMinor']))} · капитал {fmt(coins(person['capitalMinor']))}.",
            f"- Поступления · {main_items(finance.get('incoming'), money=True)}. Списания · {main_items(finance.get('outgoing'), money=True)}.",
            f"- Партий {fmt(output.get('batches'))} · выпуск {sum(items.values()) if items is not None else NA} ед. "
            f"· оплаченный сбыт {fmt(coins(finance.get('paidSalesMinor')))}{product}. Последние тики выпуска и продажи "
            f"{fmt(output.get('lastProductionTick'))} / {fmt(finance.get('lastSaleTick'))}.",
            (f"- За прогон · {changes}. " if changes else '- ') +
            f"В собственности · участков {fmt(person['plots'])} · здания {main_items(buildings)} "
            f"· техника {owned}{cart}.",
            f"- Загрузка {share(person['workingTicks'], person['workshopTicks'])} · простои по причинам, "
            f"тиков · {main_items(person['idleTicksByReason'])}.",
            f"- Высший уровень предприятия · {fmt(person['level'])} · XP {fmt(person['industrialXp'])} · расширение · {fmt(expansion or None)}.",
            f"- Задача · {fmt(goal)} · движение · {fmt(activity)} · длительных ожиданий {fmt(delay)}.", '']
    return lines


def machinery_section(vehicles):
    if not vehicles:
        return []
    rows, use = [], []
    for unit in vehicles:
        motion = unit.get('movement') or {}
        machine = unit['kind'] == 'equipment'
        cycle = unit['completedCycles'] if machine else unit['automaticTrips']
        working = unit['extractionTicks'] if machine else unit['handlingTicks']
        load = f"{unit['occupiedVolume']} / {unit['capacity']}" if unit['capacity'] is not None else None
        model = f"{unit['modelName']} ({unit['model']})" if unit['modelName'] else unit['model']
        rows.append([unit['id'], unit['owner'], model, unit['acquiredTick'],
                     'циклы' if machine else 'рейсы', cycle, unit['manualArrivals'], unit['personalHarvests'], load])
        use.append([unit['id'], motion.get('progress'), working, unit['personalTicks'], motion.get('totalWait'),
                    motion.get('maxWait'), main_items(unit['idleTicksByReason'])])
    return ['## Транспорт и добывающая техника', '',
            'Для автомобилей считаются завершённые автоматические рейсы и тики грузовых операций на линии. '
            'Для добывающих машин — завершённые циклы по счётчику Core и тики с продвижением добычи. '
            'Личная добыча показывает занятость машины ручным заданием. Циклы и тики могут пересекаться '
            'с личной добычей. Движение включает повороты. Длительности в тиках, заполнение в единицах объёма.', '',
            *table(['№', 'Владелец', 'Модель', 'Куплена, тик', 'Счётчик', 'Завершено', 'Вручную, прибытий',
                    'Вручную, операций добычи', 'Занято / объём'], rows),
            *table(['№', 'Движение', 'Погрузка и выгрузка / добыча', 'Личная добыча', 'Ожидание всего', 'Макс. подряд',
                    'Основные простои'], use)]


def performance(s):
    p = s.progress
    hybrid = s.job.get('mode') == 'hybrid'
    early, late = [], deque(maxlen=6)
    previous = working = last = interval = None
    paused = 0

    def append(row):
        nonlocal paused
        if row is None:
            return
        phase = row.get('status') or row.get('phase')
        if phase == 'paused':
            paused += 1
            if paused > 1:
                return
        else:
            paused = 0
        values = [row.get('tick'), row.get('elapsedSeconds'), phase,
                  row.get('ticksPerSecond30'), row.get('ticksPerSecond60')]
        if hybrid:
            metrics = (row.get('modelQueue') or {}).get('metrics') or {}
            values.extend(metrics.get(k) for k in ('sent','inputBytes','queueMs','latencyMs'))
        (early if len(early) < 3 else late).append(values)

    for row in s.rows('performance.jsonl'):
        phase = row.get('status') or row.get('phase')
        if phase == 'running':
            last = row
            working = None
            if row.get('ticksPerSecond30') is not None or row.get('ticksPerSecond60') is not None:
                working = row
        if previous and previous.get('status', previous.get('phase')) == 'running' and (
                isinstance(previous.get('tick'), int) and isinstance(row.get('tick'), int)
                and previous['tick'] < row['tick'] and previous.get('phases') and row.get('phases')):
            interval = previous, row
        append(row)
        previous = row

    rates = p
    title = ''
    if p.get('status') == 'paused':
        rates = p.get('beforePause', working) or {}
        if rates:
            title = f'Перед паузой, последнее измерение t{fmt(rates.get("tick"))}. '
    elif 'simulationSeconds' not in p and p.get('status') != 'running':
        rates = working or {}
        if rates:
            title = f'Последнее измерение при моделировании на t{fmt(rates.get("tick"))}. '
    windows = ' / '.join(fmt(rates.get(k)) for k in ('ticksPerSecond30','ticksPerSecond60'))
    if not rates or all(rates.get(k) is None for k in ('ticksPerSecond30','ticksPerSecond60')):
        windows = NA
    lines = ['## Производительность', '', f'{title}Окна 30 / 60 с — {windows} тик/с. '
             f'Средняя {fmt(p.get("ticksPerSecond"))} тик/с '
             + ('за моделирование, включая ожидание модели.' if 'simulationSeconds' in p else
                'за активное время, включая служебные этапы.' if 'activeSeconds' in p else 'по старому heartbeat, включая возможную паузу.'), '']
    facts = [('Heartbeat','heartbeatAt',''), ('Прошло','elapsedSeconds',' с'), ('Активно','activeSeconds',' с'),
             ('Ручная пауза','pauseSeconds',' с'), ('Пик памяти','peakWorkingSetBytes',' Б'),
             ('Моделирование','simulationSeconds',' с'), ('Сохранение','checkpointSeconds',' с'),
             ('Checkpoint','checkpointBytes',' Б'), ('Весь экспорт','exportSeconds',' с'), ('Запись артефактов','exportMilliseconds',' мс')]
    if hybrid:
        facts.append(('Ожидание модели','modelWaitSeconds',' с'))
    lines += [' · '.join(f'{label} {fmt(p[key])}{unit}' for label,key,unit in facts if p.get(key) is not None), '']
    scale = p.get('scale') or {}
    if scale:
        lines += [f'Масштаб коллекций измерен на t{fmt(scale.get("tick"))} · {fmt(scale)}.', '']
    if p.get('dataBytes'):
        lines += ['Размеры журналов в байтах — '+fmt({k:v for k,v in p['dataBytes'].items() if v is not None}), '']
    headers = ['Тик','От старта, с','Этап','30 с','60 с']
    if hybrid:
        headers.extend(['Отправлено','Вход, Б','Очередь, мс','Ответы, мс'])
    if early:
        lines += ['Начало и конец performance.jsonl. Для каждой паузы оставлена первая запись. '
                  'Длительность пауз приведена суммарно выше.', '']
        rows = early + list(late)
        if last and not any(r[1] == last.get('elapsedSeconds') for r in rows):
            rows.insert(len(early), [last.get(k) for k in ('tick','elapsedSeconds','status','ticksPerSecond30','ticksPerSecond60')]
                        + [None]*(len(headers)-5))
        lines += table(headers, rows)
    phases = p.get('phases') or {r['phase']: r for r in s.read('host-profile.json').get('phases', [])}
    if not phases and not interval:
        return lines
    lines += ['Вложенные фазы не складываются. В policy-and-feedback входят подготовка запроса и проверка ответа, '
              'в sampling-including-hash входит state-hash.', '']
    if interval:
        start, end = interval
        rows = []
        for name, value in end['phases'].items():
            before = start['phases'].get(name, {})
            def delta(key):
                if value.get(key) is not None and before.get(key) is not None:
                    return value[key] - before[key]
            calls, ms = delta('calls'), delta('milliseconds')
            if calls and calls > 0 and ms is not None:
                rows.append([name, calls, ms, ms/calls, delta('allocatedBytes')])
        if rows:
            lines += [f'Последний рабочий интервал t{start["tick"]}–t{end["tick"]}. Разности счётчиков. '
                      'Выделения за интервал не равны занятой памяти.', '']
            lines += table(['Этап','Вызовы','мс','мс/вызов','Выделено, Б'], sorted(rows,key=lambda r:-r[2]))
    if phases:
        lines += ['Накоплено с начала попытки.', '']
        lines += table(['Этап','Вызовы','мс'], [[k,v.get('calls'),v.get('milliseconds')] for k,v in phases.items()])
    return lines


def opening_section(data):
    market = data.get('local') or {}
    modes = dict(economic='экономический', balanced='сбалансированный', random='случайный',
                 manual='ручной', legacy='прежние правила')
    names = dict(wood='древесина', grain='зерно', milk='молоко', stone='камень')
    lines = ['## Старт и местная торговля', '',
             f"Выбор — {modes.get(data.get('mode'), '—')}. Отраслей — {data.get('unique')}. "
             f"Первое предложение — {fmt(data.get('firstOffer'))}. Первая оплата — {fmt(data.get('firstPurchase'))}.",
             '', *table(['№','Отрасль','Соперники','Сырьё, %','Бонус выдан / план','Помощь с поставками, монет','Лавка','Первое использование','Непроданный объём'],
                [[a['actorId'],SPECIALTIES.get(a['industryId'],a['industryId']),a['competitors'],a['percent'],
                  f"{a['receivedExtra']} / {a['extraUnits']} · {names.get(a['item'],a['item'])}",
                  coins(a['grantGoodsMinor']+a['grantCashMinor']),a.get('stall'),a.get('firstUse'),a['unsoldVolume']]
                 for a in data.get('people',[])]),
             f"Между предпринимателями завершено {market.get('completed')} сделок. Пар — {market.get('pairs')}. "
             "В оборот включены оплаченные части поставок. В ценах учтены только публичные сделки.", '']
    lines += table(['Канал','Единицы','Монеты'],[[label,data[k]['units'],coins(data[k]['minor'])]
        for k,label in [('local','Предприниматели'),('residents','Жители'),('municipal','Город'),
                        ('exports','Столица'),('imports','Импорт'),('province','Программа провинции')]])
    lines += table(['Товар','Период','Сделок','Единицы','Цена, монет'],
        [[p['itemId'],label,p[k]['sales'],p[k]['units'],f"{p[k]['meanMinor']/100:.2f}"]
         for p in data.get('prices',[]) for k,label in [('recent','2000 тиков'),('lifetime','Вся партия')] if p[k]['units']])
    return lines


def report(s):
    job, p, tick = s.job, s.progress, s.tick
    plan = s.meta.get('plan') or {}
    settings, manifest = s.read('resolved-settings.json'), s.read('manifest.json')
    applied = s.read('resolved-model.json')
    roles = strategy_roles(applied)
    config = applied.get('configuration') or (manifest.get('model') or {}).get('configuration') or {}
    arm = job.get('arm')
    def input_file(name):
        return s.read(name+'.json', base='inputs/', limit=16*1024**2)
    economy = settings.get('economy') or input_file(f'{arm}/economy')
    study = s.read('model-study.json')
    model = config or input_file('model') or plan.get('modelData') or {}
    provider = applied.get('provider') or study.get('provider') or (manifest.get('model') or {}).get('mode') or job.get('modelProvider')
    conn = dict(model.get('openAi') or model.get('ollama') or {})
    if applied.get('ollamaTemperature') is not None:
        conn['temperature'] = applied['ollamaTemperature']
    design = plan.get('design') or {}
    final = s.info['attemptComplete']
    kind = 'Итог' if final else 'Промежуточный снимок'
    samples = first_sample = {}
    count = 0
    first = None
    for point in s.rows('economy-samples.jsonl'):
        if not count:
            first = point.get('tick')
            first_sample = point
        count += 1
        samples = point
    observed_sample = at = samples.get('tick')
    actors = samples.get('participants') or []
    fallback = False
    world = s.read('final-state.json')
    if not s.live and tick is not None and at != tick:
        from research_city_report import participant_rows
        if s.prefix+'economy-samples.jsonl' in s.required:
            s.record(s.prefix+'economy-samples.jsonl', 'нет экономического среза на итоговом тике', ValueError())
        if world.get('tick') == tick:
            city = s.read('public-economy.json')
            fallback = True
            at = tick
            actors = participant_rows(world, city, s.read('fleet.json') or None, s.read('development.json', nullable=True) or None)
            samples = dict(city, cityCapitalMinor=city.get('capitalMinor'))
            capital = matching_diagnostics(s.summary, s.read('economy-diagnostics.json')).get('participants') or []
            for person in actors:
                parts = next((r.get('capital') for r in capital if r.get('actor') == person.get('actor')), None) or {}
                values = [parts.get(k) for k in ('landMinor','buildingsMinor','equipmentMinor')]
                if all(isinstance(v,int) for v in values):
                    person['propertyMinor'] = sum(values)
    execution = f'Состояние исполнения Runner — {fmt(p.get("status") or s.status)}.'
    if s.status == 'timeout':
        from datetime import datetime
        try:
            age = (datetime.fromisoformat(s.info['observedUtc']) -
                   datetime.fromisoformat(p['heartbeatAt'].replace('Z','+00:00'))).total_seconds()
            age_text = f'{max(0,age):.0f} с назад'
        except (KeyError, AttributeError, TypeError, ValueError):
            age_text = 'давность неизвестна'
        execution = (f'Истёк лимит родителя. Процесс завершён. Последний подтверждённый тик t{fmt(tick)}. '
                     f'Последний сигнал Runner ({age_text}) — {fmt(p.get("status"))}.')
        if s.diagnostic.get('cleanupSeconds') is not None:
            execution += (f' Родитель учёл {fmt(s.diagnostic.get("activeSeconds"))} с активного бюджета и '
                          f'{fmt(s.diagnostic["cleanupSeconds"])} с на завершение. Время Runner включает выгрузку.')
    build = s.info.get('build') or {}
    cause = {'dirty':'были локальные изменения', 'no-git':'Git был недоступен при сборке',
             'no-stamp':'нет квитанции сборки', 'dll-mismatch':'DLL не совпали с квитанцией',
             'checkout-changed':'изменился checkout при сборке'}.get(build.get('reason'))
    series = s.info.get('seriesProgress') or {}
    profile = economy.get('id') or manifest.get('economyProfileId') or plan.get('economy')
    lines = [f'# Delsk · {kind} · t{fmt(tick)} из {fmt(job.get("ticks"))}',
             '', f'{fmt(s.meta["id"])} / {fmt(job["id"])} / попытка {s.attempt}. '
             f'Выполнение до t{fmt(tick)}, экономика до t{fmt(at)}. '
             f'Статус задания в очереди — {fmt(job.get("status") if s.attempt == job.get("attempt") else s.status)}. '
             + execution, '',
             f"Серия · завершено заданий {fmt(series.get('finished'))} "
             f"из {fmt(series.get('planned'))}, успешно {fmt(series.get('succeeded'))}. "
             'Этот пакет относится к одной выбранной попытке. Полноту файлов ZIP показывает manifest.json.', '',
             f'Капитал города на t{fmt(at)} в монетах — {fmt(coins(samples.get("cityCapitalMinor")))}. '
             f'Режим — {fmt(job.get("mode"))}.', '', '## Паспорт', '',
             f'Версия снимка {s.info["version"]} · {s.info["snapshotId"]} · UTC {s.info["observedUtc"]}',
             '', f'Старт t{fmt(s.start)} · seed {fmt(job.get("seed"))} · карта {fmt(manifest.get("mapId") or plan.get("scenario"))} '
             f'· участников {fmt(manifest.get("participantCount") or len(actors) or None)}',
             '', ' · '.join(label+' '+fmt(value) for label,value in (
                 ('Commit', s.info['commit'] or 'unverified'),
                 ('Локальные изменения при запуске лаборатории', {True:'есть',False:'нет'}.get(s.info.get('commitDirty'),'неизвестно')),
                 ('Движение', {'nonblocking':'без взаимных коллизий','dynamic':'с коллизиями'}.get(settings.get('movementModel'))),
                 ('Множитель скорости', settings.get('movementSpeedMultiplier')),
                 ('Миграция', settings.get('migration')), ('Дневник решений', settings.get('decisionJournal')),
                 ('Флаги предпринимателей', settings.get('entrepreneurFlags')),
                 ('Версия сборки', 'подтверждена' if s.info['commitVerified'] else 'не подтверждена · ' + (cause or 'нет сверки с DLL')),
                 ('SHA-256 комплекта DLL', build.get('assembliesSha256')),
                 ('SHA-256 Runner', (s.meta.get('binaries') or {}).get('Research.Runner.dll')),
                 ('Правила', p.get('rulesVersion') or manifest.get('rulesVersion')),
                 ('Конфигурация', p.get('configHash') or manifest.get('configHash'))) if value is not None),
             '', '## Условия запуска', '',
             ('Быстрый режим (FAST). Полная потиковая проверка воспроизводимости не выполнялась.'
              if s.info.get('researchMode') == 'fast' else 'Научный режим (SCIENTIFIC). Контрольная сумма рассчитывается на каждом тике.'), '',
             f'Профиль {fmt(plan.get("economyName") or profile_label(profile))} · {fmt(plan.get("economy"))} → {fmt(profile)}. Изменения к профилю по сохранённому плану — {fmt(design.get("economy"))}. '
             f'Факторы варианта — {fmt(job.get("factors"))}.',
             '', f'Запись — {fmt(job.get("recording"))}. Интервал восстановления, тиков — {fmt(job.get("checkpointInterval"))}. '
             f'Лимит попытки, с — {"выключен" if "timeoutSeconds" in job and job["timeoutSeconds"] is None else fmt(job.get("timeoutSeconds"))}. Выборы — {fmt(plan.get("electionPolicy"))}.',
             '', 'Настройки взяты из resolved-settings и входов серии. Полные значения и версии доступны в ZIP. '
             'Индивидуальные правки показаны относительно шаблона.', '']
    rows = []
    controllers = settings.get('controllers') or []
    templates = {a.get('actorId'): a for a in design.get('actors', [])}
    for controller in controllers:
        state = controller.get('state') or {}
        cfg = state.get('settings') or {}
        if state.get('baseline'):
            baseline = state['baseline']
            try:
                cfg = json.loads(baseline['stateJson'])['settings']
            except (KeyError, TypeError, ValueError):
                pass
        actor = cfg.get('actorId') or state.get('actorId')
        a = templates.get(actor, {})
        kind = controller.get('kind')
        label = policy_label(kind, roles.get(str(actor)))
        rows.append([actor, a.get('template', cfg.get('difficulty')), label,
                     cfg.get('decisionIntervalTicks'), coins(cfg.get('cashReserveMinor')), a.get('settings')])
    lines += table(['ID', 'Шаблон', 'Контроллер', 'Шаг, тики', 'Резерв, мон.', 'Правки'], rows)
    if s.prefix+'opening.json' in getattr(s, 'files', {}):
        opening = s.read('opening.json')
        if opening and opening.get('tick') == tick:
            lines += opening_section(opening)
    lines += ['## Экономика', '', f'economy-samples.jsonl · {count} срезов t{fmt(first)}–t{fmt(at)}. '
              'Штатно на старте, t1, каждые 30 тиков и в конце. Последний доступный срез, суммы в монетах. В первичных данных Minor обозначает сотые доли монеты. '
              'Имущество включает землю, здания и оборудование. Капитал учитывает также запасы и обязательства. '
              'Торговый оборот этого среза включает рыночные оплаты и поставки. Сбыт в столицу и региональный '
              'выкуп учитываются отдельно в проводках предпринимателей. Прибыль из изменения капитала не вычисляется.', '',
              f'Деньги участников {fmt(coins(samples.get("participantCashMinor")))} · казна {fmt(coins(samples.get("treasuryBalanceMinor")))} '
              f'· торговый оборот {fmt(coins(samples.get("tradeTurnoverMinor")))} · добыто {fmt(samples.get("harvested"))} ед. '
              f'· произведено {fmt(samples.get("produced"))} ед. · занято {fmt(samples.get("employed"))} из {fmt(samples.get("population"))} человек.',
              '']
    if fallback:
        lines += ['Использованы final-state и доступные экономические данные на конечном тике.', '']
    agents = {}
    file = s.files.get(s.prefix+'agents.csv')
    if file and at is not None:
        try:
            with s.open_frozen(s.prefix+'agents.csv') as source:
                rows = csv.DictReader(raw.decode('utf-8-sig') for raw in source)
                if not {'tick', 'actor_id'} <= set(rows.fieldnames or ()):
                    raise ValueError()
                for row in rows:
                    if row.get('tick') == str(at):
                        agents[row.get('actor_id')] = clean({key: value for key, value in row.items() if key})
        except (OSError, ValueError, csv.Error) as error:
            s.record(s.prefix+'agents.csv', 'таблица участников недоступна или повреждена', error)
    rows = []
    for a in actors:
        extra = agents.get(str(a.get('actor')), {})
        rows.append([coins(a.get(k)) if k.endswith('Minor') else a.get(k) for k in ('actor','cashMinor','propertyMinor','capitalMinor','productionBuildings',
                     'workingProductions','vehicles','maximumProductionLevel','industrialXp')] +
                    [extra.get(k) for k in ('equipment','headcount','stock_units')])
    lines += table(['ID','Деньги','Имущество','Капитал','Цехи','Работают','Машины','Уровень max','XP',
                    'Техника','Штат','Запас, ед.'], rows)
    if agents:
        lines += ['Штат, техника и запасы — agents.csv на том же тике.', '']
    lines += ['Прочерк или отсутствие столбца означает отсутствие измерения.', '']
    s.analysis, events = detail(s, actors, agents, settings, first_sample, at, world)
    if hasattr(s,'export_progress'):
        s.export_progress('Формирование Markdown')
    s.analysis.update(researchMode=s.info.get('researchMode','scientific'),perTickHashes=s.info.get('perTickHashes',True))
    lines += simulation_section(s.analysis['health'])
    diagnostics = matching_diagnostics(s.summary, s.read('economy-diagnostics.json'))
    from research_windows import boundaries, snapshot_detail
    coverage=boundaries(s,diagnostics,observed_sample)
    detail_rows=snapshot_detail(diagnostics,first_sample.get('treasuryBalanceMinor') if first_sample.get('tick')==0 else None)
    lines += ['## Границы наблюдений', '']
    lines += table(['Цель','Выполнено','Подтверждено','Экономический срез','Промышленность','Город','Восстановление'],
                   [[coverage[k] for k in ('target','executed','confirmed','sample','industrial','community','recovery')]])
    if coverage.get('legacyThrough'):
        lines += [f"До тика {coverage['legacyThrough']} включительно использованы прежние счётчики. Покрытие рейсов и общественной занятости неполное.", '']
    for fault in (coverage['fault'],coverage['checkpointFault']):
        if fault:
            lines += [f"Сбой на t{fmt(fault['tick'])} · {fmt(fault['stage'])} · {fmt(fault['exception'])} · {fmt(fault['code'])}", '']
    if (diagnostics.get('industrial') or {}).get('windows') and not s.analysis.get('industrial'):
        reason='Промышленные окна не прошли сверку труда, доходов или охвата. Исходные накопители сохранены отдельно.'
        lines += [reason, '']
        s.record(s.prefix+'economy-diagnostics.json',reason,ValueError())
    samples17 = diagnostics.get('community')
    if not samples17 and s.live:
        samples17 = [dict(city=r['community']) for r in s.rows('economy-samples.jsonl') if r.get('community')]
    if not samples17:
        lines += ['Общественные счета 1.7 · нет данных для этой версии или границы снимка.', '']
    else:
        city = samples17[-1]['city']
        c = city['data']
        from research_households import GROUPS, describe, markdown
        model=describe(settings,samples,diagnostics,speed=plan.get('movementSpeedMultiplier'),
                       receipts=getattr(s,'trade_receipts',None),initial=first_sample)
        trial=(plan.get('opening') or {}).get('productionTrial')
        if trial:
            model['settings']['productionTrial']=trial
            lines += [f'Производственный эксперимент · {trial}', '']
        s.analysis['cityEconomy']=model
        lines+=markdown(model,table)
        lines += ['## Город и налоги', '', 'Суммы в сотых монеты. Зарплаты и покупки накоплены с начала игры.', '',
                  f"Жителей {city['residents']}, занято в бизнесе {city['privateJobs']}, свободно {city['unemployed']}. "
                  f"Доход {city['income']}, бюджет {city['funded']}, оплачено {city['paid']}. "
                  f"В кошельках {sum(c['wallet'])}.", '']
        lines += table(['Сектор','Занято','Получено'],list(zip(
            ['Столица','Администрация','Коммунальные службы','Образование и медицина'],c['jobs'],c['salary'])))
        lines += table(['Корзина','Расход','Остаток','Пропущено','Текущая потребность'],list(zip(
            GROUPS if c.get('living') else ['Хлеб','Молочные','Выпечка','Мебель','Электроника'],c['spend'],c['wallet'],c['unmet'],c['demand'])))
        b2b=(model.get('settings',{}).get('policy') or {}).get('businessTax',city['taxPercent'])
        lines += [f"Общая ставка на выручку {city['taxPercent']}%, между предприятиями {b2b}%, всех налогов получено {city['tax']}. "
                  f"Казна {city['treasury']}, доступно {city['available']}, помощь {c['subsidy']}, дефицит зарплат {c['shortfall']}. "
                  f"Закупки еды, материалов и оснащения {fmt(c['procurement'])}.", '',
                  f"Деньги в мире {city['initial']} + {city['externalIn']} − {city['externalOut']} = {city['total']}. "
                  f"Расхождение {city['error']}.", '']
        flows=detail_rows['treasury']
        if flows:
            lines += [f"Структурное сальдо {fmt(flows['structural'])}. Включены налоги, энергия, аренда и дороги за вычетом оплаты общественных служб и закупок города. Разовые поступления от активов и поддержка выделены отдельно.", '']
            groups=('tax','regularExTax','assets','support','otherIn','salary','social','provincial','otherOut','net','residual')
            lines += table(['Налоги','Регулярные без налогов','Активы','Поддержка','Прочие поступления','Зарплаты','Социальные',
                           'Региональные','Прочие расходы','Сальдо','Расхождение'],
                           [[flows[k] for k in groups]])
            lines += ['Расходные группы показаны положительными суммами. Истёкшие бюджеты жителей за всё время в сотых монеты '+
                      fmt(c.get('expired'))+'.', '']
        totals = Counter()
        for row in diagnostics.get('payments',[]):
            totals[row['reason']] += row['minor']
        lines += table(['Операция','Оборот'], sorted(totals.items()))
        lines += ['Оборот проводок включает внутренние переводы. Не складывайте его с внешним притоком и выручкой.', '']
        policy = (((settings.get('economy') or {}).get('world') or {}).get('rules') or {})
        lines += ['Применённые параметры', '', fmt(policy.get('industry')), '', fmt(policy.get('cityDemand')), '']
    if detail_rows['inputs']:
        lines += ['## Наличие на последней границе', '',
                  'Штуки. Местное предложение и импорт показывают наличие, доступность по цене зависит от условий покупателя. Поля могут пересекаться.', '']
        lines += table(['№','Предприятие','Товар','Вход','На технике','В пути','К выдаче','На рынке','Можно заказать','Импорт'],
                       [[v.get(k) for k in ('actor','enterprise','item','input','machines','inTransit','waiting','localUnits','orderable','importUnits')]
                        for v in detail_rows['inputs']])
    from research_trading import snapshot, trading_tables
    s.analysis["trading"]=snapshot(samples)
    from research_sectors import tables as sector_tables
    for section in trading_tables(s.analysis["trading"]) + sector_tables(s.analysis.get('sectors')) + industry_tables(s.analysis['industrial']):
        lines += ['## '+section['title'], '', section['note'], '',
                  *table(section['headers'], section['rows'])]
    if s.prefix+'commerce.jsonl' in s.files:
        from research_commerce import project, summarize, tables as commerce_tables
        commerce = summarize(map(project,s.rows('commerce.jsonl')),trading=s.analysis['trading'],sectors=s.analysis.get('sectors'))
        s.analysis['commerce'] = commerce
        for section in commerce_tables(commerce):
            lines += ['## '+section['title'], '', section['note'], '', *table(section['headers'],section['rows'])]
    lines += entrepreneur_section(s.analysis, (plan.get('electionPolicy') or {}).get('human'))
    lines += machinery_section(s.analysis['vehicles'])
    auto = s.analysis.get('automation') or {}
    if auto.get('actors'):
        lines += ['## Автоматизация бизнеса','',
                  'Первые события в тиках. Устойчивое снабжение означает три завершённых цикла одного постоянного маршрута с фактической выгрузкой на вход предприятия.', '']
        lines += table(['№','Тележка','Запуск','Продажа','Добыча','Авто','Водитель','Маршрут','Рейс','Устойчиво'],
                       [[a.get(k) for k in ('actor','HandcartPurchased','ProductionBatchStarted','firstSale','EquipmentPurchased',
                           'truck','driver','RecurringRoute','RouteCompleted','steady')] for a in auto['actors']])
        lines += table(['№','Добыча вручную, т','С грузом, т','Без груза, т','За рулём, т','Сырьё авто','На полку авто','Выпуск до','После'],
                       [[a.get(k) for k in ('actor','ownerHarvestTicks','ownerLoadedTicks','ownerEmptyTicks','ownerDrivingTicks')]+
                        [share(a.get('auto'+side,0),a.get('auto'+side,0)+a.get('manual'+side,0)) for side in ('Supply','Shelf')]+
                        [a.get('beforeOutput'),a.get('afterOutput')] for a in auto['actors']])
        lines += ['Доли по объёму разгрузки на входе действующих цехов и лавок. Знаменатель включает RouteUnloaded и StockTransferred. '
                  'Вождение пересекается с движением. Граница выпуска по первому назначению постоянного маршрута. Длительности периодов различаются.','']
        if detail_rows['cycles']:
            cycles=detail_rows['cycles']
            lines += ['Полностью наблюдавшиеся циклы автопланов с учётом оплаты последнего тика. Разгрузка и продажа учитываются отдельно.', '']
            lines += table(['Завершено','С выгрузкой','Выгружено, ед.','Оплачено, сотые','Не закрыто','Прервано','Неполные данные'],
                [[cycles[k] for k in ('completed','productive','unloaded','paid','opened','interrupted','partial')]])
        if auto.get('trucks'):
            lines += table(['Авто','Настроек','Регулярных','Циклы','Срочно','Пустой пробег','Загрузка на всём пути','Загрузка с грузом','Без водителя, т','Зарплата, сотые'],
                [[r.get(k) for k in ('vehicle','configurations','recurring','cycles','urgentTrips')]+
                 [share(r.get('empty'),r.get('distance')),fmt(r.get('allDistanceShare')),fmt(r.get('loadedShare'))]+
                 [r.get('driverShortage'),r.get('payroll')] for r in auto['trucks']])
            lines += ['Загрузка на гружёном плече равна объёму груза × путь, делённому на вместимость × гружёный путь. Пустой пробег делится на весь пробег.','']
    q = (p.get('modelQueue') or {}).get('metrics') or {}
    m = study.get('currentAttempt') or study.get('total') or p.get('decisions') or {}
    if not m and not s.live and s.start in (None, 0):
        traces = Counter()
        reasons = Counter()
        for row in s.rows('model-decisions.jsonl'):
            trace = row.get('trace') or {}
            outcome = trace.get('resolution')
            if outcome:
                traces[outcome] += 1
            if outcome == 'FallbackResolved':
                reasons[trace.get('reasonCode')] += 1
            if row.get('coreAccepted') is not None:
                traces['known'] += 1
                traces['applied'] += int(row['coreAccepted'] > 0)
        if traces:
            m = dict(requests=traces['Requested'], resolved=traces['ModelResolved']+traces['FallbackResolved'],
                     appliedDecisions=traces['applied'] if traces['known']==traces['ModelResolved'] else None,
                     fallbacks=traces['FallbackResolved'], fallbackReasons=dict(reasons))
    if roles and job.get('mode') == 'hybrid':
        status = s.read('strategy-summary.json') or p.get('modelQueue') or {}
        lines += ['## Локальные модели', '',
                  f"Протокол v18-choice-1 · режим {fmt(config.get('timing'))} · при ошибке {fmt(config.get('onError'))}. "
                  'Назначения взяты из resolved-model. Применение решения учитывается по результату первой команды.', '']
        lines += table(['ID', 'Роль', 'Модель', 'Запросы', 'Ответы', 'Выбрано', 'Применено', 'Возвраты', 'Причины'],
                       [[a.get(k) for k in ('actorId','role','model','sent','success','chosen','applied','fallback','reasons')]
                        for a in status.get('actors', []) if isinstance(a,dict)])
    elif job.get('mode') != 'algorithmic' and (job.get('mode') == 'hybrid' or study or q):
        lines += ['## Модель', '']
        timing = 'controlled, ожидание на границе решения' if job.get('modelWait') else plan.get('modelTiming')
        lines += [f'Провайдер {fmt(provider)} · ID модели {fmt(conn.get("model"))} · режим {fmt(timing)} '
                  f'· политика замены {fmt(study.get("policy") or job.get("modelStudy") or plan.get("modelStudy"))}.',
                  '', f'Параметры запроса из resolved-model, manifest или inputs/model.json — {fmt(conn)}. '
                  f'Очередь и тайм-аут одного запроса (мс) — {fmt(model.get("runtime"))}. Политика — {fmt(model.get("policy"))}. '
                  f'Привязки участников — {fmt(model.get("bindings"))}. Digest — {fmt((manifest.get("model") or {}).get("modelDigest"))}.',
                  '', 'По model-study, heartbeat или model-decisions текущей попытки. Знаменатель — разрешённые решения, включая замены. '
                  'Применено, если Core принял хотя бы одну команду решения.', '',
                  f'Применено {share(m.get("appliedDecisions"), m.get("resolved"))} · '
                  f'замены {share(m.get("fallbacks"),m.get("resolved"))} · причины {fmt(m.get("fallbackReasons"))}.',
                  '', pairs(m, ['requests','apiSuccesses','validIntents','revalidatedSelections','acceptedIntentions','acquiredInvestments','stale','appliedDecisions','acceptedCommands','fallbacks','latency']),
                  '', f'Устарело {share(m.get("stale"),m.get("resolved"))} · отличается от базового алгоритма '
                  f'{share(m.get("differentFromBaseline"),m.get("comparable"))}. Покупка засчитывается по квитанции автосалона с тем же ID команды.',
                  '', pairs(q, ['created','sent','completed','responses','timeouts','discarded','errors']),
                  '', pairs(q, ['inputBytes','outputBytes','queueMs','latencyMs','promptMs','validationMs','serverGenerationMs','serverPromptMs','serverLoadMs']),
                  '', f'Токены вход/выход по известным ответам — {fmt(q.get("promptTokens",m.get("promptTokens")))} / '
                  f'{fmt(q.get("completionTokens",m.get("completionTokens")))}. '
                  'Время в мс суммарно по запросам, объём текста UTF-8. Очередь и ответы могут перекрываться.', '']
        if tick is not None and s.start is not None and tick > s.start and m.get('requests') is not None:
            lines += [f'Создано на 100 тиков — {100*m["requests"]/(tick-s.start):.2f}.', '']
        transcript = Counter()
        models = Counter()
        requests = {}
        for record in s.rows('model-decisions.jsonl'):
            trace = record.get('trace') or {}
            if trace.get('resolution') != 'Requested':
                continue
            t = record.get('tick')
            if not isinstance(t, int) or s.start is not None and t < s.start:
                continue
            window = requests.setdefault(t//100, [0,0,0])
            window[0] += 1
            try:
                prompt = json.loads(trace['requestJson'])['prompt']
                window[1] += 1
                window[2] += len(prompt.encode())
            except (ValueError, KeyError, TypeError, AttributeError):
                pass
        for row in s.rows('model-transcripts.jsonl'):
            transcript[row.get('status')] += 1
            reply = row.get('reply') or {}
            if reply.get('model'):
                models[reply['model']] += 1
        if requests:
            blocks = sorted(requests)
            shown = sorted(set(blocks[:3]+blocks[-3:]))
            lines += ['model-decisions.jsonl · первые и последние три непустых блока по 100 тиков. '
                      'Крайние блоки могут быть неполными. Размер учитывает только известные промпты.', '']
            lines += table(['Тики','Запрошено','Известен размер','Средний вход, Б'],
                           [[f'{i*100}–{i*100+99}', *requests[i][:2],
                             requests[i][2]/requests[i][1] if requests[i][1] else None] for i in shown])
        lines += [f'Журнал транспорта (отдельное время наблюдения) — {fmt(dict(transcript) or None)}. '
                  f'ID в ответах — {fmt(dict(models) or None)}.', '']
    lines += performance(s)
    lines += ['## События и ограничения', '']
    failure = p.get("failure") or s.summary.get("failure") or s.diagnostic or job.get("error")
    if failure:
        lines += ['Ошибка — '+fmt(failure), '']
    if p.get('inspectionWarning'):
        lines += ['Недоступная точка 3D — '+fmt(p['inspectionWarning']), '']
    if p.get('checkpointTick') is not None:
        lines += ['Последняя проверенная точка восстановления — t'+fmt(p['checkpointTick']), '']
    if p.get('checkpointWarning'):
        lines += ['Предупреждение сохранения — '+fmt(p['checkpointWarning']), '']
    if events:
        lines += ['Частые типы событий до границы снимка — '+fmt(dict(events.most_common(8))), '']
    if samples.get('recentEvents'):
        lines += ['Последние события экономического среза (до пяти).', '']
    lines += table(['Тик','Тип','Участник','Причина'], [[e.get(k) for k in ('tick','type','actor','reason')]
                     for e in samples.get('recentEvents', [])[-5:]])
    passport=s.read('resources.json')
    if passport and all(key in passport for key in ('granted','requested','hardware','changes')):
        limits=passport['granted']
        hw=passport['hardware']
        pool=passport.get('executors',{})
        phases=p.get('phases') or {}
        lines += ['## Производительность и ресурсы','',
            'Лимиты относятся к моменту допуска. Нагрузка включает служебные потоки.',
            '', 'Запрошено — '+fmt(passport['requested']), '', 'Выделено — '+fmt(limits),
            '', 'Изменения для следующих запусков — '+fmt(passport['changes']), '',
            'Оборудование при запуске — '+fmt(hw), '',
            'CPU, с — '+fmt(p.get('cpuSeconds'))+' · пик памяти, Б — '+fmt(p.get('peakWorkingSetBytes'))+
            ' · проверок с помощником — '+fmt(p.get('parallelChecks')), '',
            'Ожидание модели, с — '+fmt(p.get('modelWaitSeconds'))+' · экспорт, мс — '+fmt(p.get('exportMilliseconds'))+
            ' · очередь слотов, мс — '+fmt(pool.get('queueMs'))+' · исполнение, мс — '+fmt(pool.get('executionMs')), '',
            'Фазы перекрываются. Неизвестная GPU не подтверждает размещение модели.', '']
        measured=passport.get('measured') or {}
        lines += ['Режим — '+fmt(passport['requested'].get('mode'))+' · работников на мир — '+fmt(p.get('workerLimit'))+
                  ' · миров при запуске — '+fmt(limits.get('runnersAtStart')), '',
                  'Процесс Runner, с CPU/с — среднее '+fmt(p.get('cpuAverage'))+' · пик '+fmt(p.get('cpuPeak')), '',
                  'Всего, с — '+fmt(p.get('elapsedSeconds'))+' · моделирование — '+fmt(p.get('simulationSeconds'))+
                  ' · обслуживание — '+fmt(p.get('serviceSeconds'))+' · ручная пауза — '+fmt(p.get('pauseSeconds')), '',
                  'В обслуживание входят сохранение ('+fmt(p.get('checkpointSeconds'))+' с) и экспорт ('+
                  fmt(p.get('exportSeconds'))+' с). Ожидание модели входит в моделирование.', '']
        if not measured.get('systemCpu'):
            lines+=['Загрузка компьютера — нет данных. Нет двух доступных показаний счётчика ОС.', '']
        if not any(k.endswith('-utilization') for k in measured):
            lines+=['Загрузка GPU — нет данных. Драйвер не передал показатели.', '']
        if measured:
            lines+=['Выборки компьютера и устройств за попытку. Нагрузка всей карты не доказывает размещение модели.', '']
            lines+=table(['Счётчик','Проб','Среднее','Пик'], [
                ['CPU компьютера, %' if k=='systemCpu' else k.replace('-utilization',' · GPU, %').replace('-usedMiB',' · VRAM, МиБ'),
                 v['samples'],round(v['average'],2),v['peak']] for k,v in measured.items()])
        lines+=table(['Фаза','мс'],[[k,v.get('milliseconds')] for k,v in phases.items() if isinstance(v,dict)])
        lines+=table(['Исполнитель','GPU подтверждена','Загружено','Ошибка'],
                     [[e['id'],e.get('confirmed') or 'неизвестно',e.get('loaded'),e.get('error') or e.get('lastError')]
                      for e in pool.get('items',[])])
        routes=Counter((r.get('job'),r.get('actor'),r.get('executor'),r.get('model'),r.get('outcome'))
                       for r in s.rows('executor-requests.jsonl'))
        lines+=table(['Мир','NPC','Исполнитель','Модель','Ответ','Число'],[[*k,n] for k,n in routes.items()])
    warnings = []
    for name, (path, size, _) in s.files.items():
        if not name.endswith('.stderr.log'):
            continue
        try:
            with s.open_frozen(name) as stderr:
                warnings.extend(clean(stderr.read(min(size, 2048)).decode('utf-8', 'replace')).splitlines()[:3])
        except (OSError, ValueError) as error:
            s.record(name, 'журнал ошибок недоступен или заменён', error)
    if warnings:
        lines += ['Начало stderr, до трёх строк и 2048 байт.', '', *[fmt(v) for v in warnings], '']
    if not final:
        lines += ['Пакет текущего снимка содержит доступные на границе данные. Финальные CSV и журналы могут '
                  'ещё отсутствовать. Изменяемые checkpoint активной попытки исключены.', '']
    lines += ['В ZIP файл /manifest.json описывает пакет, границы и контрольные суммы. '
              f'Исходный манифест прогона /{s.prefix}manifest.json '
              + ('включён.' if manifest else 'недоступен на границе снимка.'), '']
    if s.notes:
        groups = {}
        for name, reason in list(s.notes.items())[:12]:
            groups.setdefault(reason, []).append('/'+fmt(name))
        lines += ['Пропуски и исключения (до 12 путей)', '']
        lines += ['- '+fmt(reason)+' — '+', '.join(names) for reason, names in groups.items()]
    return '\n'.join(lines)+'\n'

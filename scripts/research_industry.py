"""Итоги по непересекающимся окнам наблюдателя Runner. Игровых правил здесь нет."""
from collections import Counter, defaultdict

from research_health import participant, reason
import research_living


# Суммируем только потоки и длительности. Денежные остатки конца окна суммировать по времени нельзя.
COUNTS = ('fullStaffTicks productionStaffTicks staffTicks workingTicks productionWorkingTicks retainedTicks '
          'payrollMinor productionPayrollMinor energyMinor outputUnits batches lineTicks advancedTicks workPoints '
          'starvedTicks ownerTravelTicks ownerLoadedTicks ownerDrivingTicks ownerHarvestTicks ownerSaleTicks '
          'ownerHandlingTicks equipmentTicks equipmentWorkTicks machineUnits manualUnits trips logisticsMinor '
          'serviceFundingMinor serviceRefundMinor externalSalesMinor internalSalesMinor importsMinor investmentMinor').split()
CITY = ('populationTicks', 'unemployedTicks', 'openVacancyTicks', 'fundedVacancyTicks')
LINES = ('lineTicks', 'advancedTicks', 'workPoints', 'enabledTicks', 'openOrderTicks',
         'openOrderAdvancedTicks', 'contractTicks', 'contractAdvancedTicks')


def _ratio(number, denominator):
    return number / denominator if denominator else None


def _counts(row, fields=None):
    return all(type(row[k]) is int and row[k] >= 0 for k in (row if fields is None else fields))


def activity(row):
    enabled=row.get('enabledTicks')
    if enabled is None and 'lines' in row:
        enabled=sum(v.get('enabledTicks',0) for v in row['lines'].values())
    return dict(advancePct=_ratio(100*row['advancedTicks'],row['lineTicks']),
                enabledAdvancePct=_ratio(100*row['advancedTicks'],enabled),
                capacityPct=_ratio(row.get('workPoints',0), row['lineTicks']) if 'workPoints' in row else None)


def _measures(row, ticks):
    return dict(row,
                fullStaff=row['fullStaffTicks']/ticks, productionStaff=row['productionStaffTicks']/ticks,
                staff=row['staffTicks']/ticks, working=row['workingTicks']/ticks, retained=row['retainedTicks']/ticks,
                meanWageMinor=_ratio(row['payrollMinor'], row['workingTicks']),
                unitsPerThousand=_ratio(1000*row['outputUnits'], row['productionWorkingTicks']),
                **activity(row),
                starvedPct=_ratio(100*row['starvedTicks'], row['lineTicks']),
                equipmentPct=_ratio(100*row['equipmentWorkTicks'], row['equipmentTicks']),
                netServiceFundingMinor=row['serviceFundingMinor']-row['serviceRefundMinor'])


def _city(row, ticks):
    return dict(publicStaff=_ratio(row['publicStaffTicks'], ticks) if 'publicStaffTicks' in row else None,
                population=row['populationTicks']/ticks, unemployed=row['unemployedTicks']/ticks,
                unemploymentPct=_ratio(100*row['unemployedTicks'], row['populationTicks']),
                openVacancies=row['openVacancyTicks']/ticks, fundedVacancies=row['fundedVacancyTicks']/ticks)


def _service_payments(services, actors):
    """Оплату перевозчику относим к заказчику. Средства на эскроу могут быть ещё не списаны."""
    paid = Counter()
    try:
        customers = {row['id']: row['customer'] for row in services['orders']}
        seen = set()
        for run in services['execution']['runs']:
            order = run['order']
            customer = customers[order]
            key = str(customer['value'] if isinstance(customer, dict) else customer)
            if key not in actors or order in seen or not _counts(run, ('paidMinor',)):
                return None
            seen.add(order)
            paid[key] += run['paidMinor']
        return paid
    except (KeyError, TypeError):
        return None


def industry(diag, services=None):
    """На входе диагностика, уже проверенная matching_diagnostics по итоговому тику и хешу."""
    record = diag.get('industrial')
    if not isinstance(record, dict) or not record.get('windows'):
        return {}
    totals, city, causes, direct = Counter(), Counter(), Counter(), Counter()
    people, lines = defaultdict(Counter), defaultdict(Counter)
    intervals = []
    try:
        first = record['windows'][0]
        start = previous = first['startTick']
        extended = 'netRecruitment' in first
        for window in record['windows']:
            end = window['endTick']
            if (not _counts(window, ('startTick', 'endTick', *CITY)) or window['startTick'] != previous or
                    end <= previous or not window['actors'] or window['fundedVacancyTicks'] > window['openVacancyTicks']):
                return {}
            elapsed = end - previous
            if people and window['actors'].keys() != people.keys():
                return {}
            public = window.get('publicStaffTicks')
            if public is not None:
                if type(public) is not int or public < 0:
                    return {}
                city['publicStaffTicks'] += public
            city.update({k: window[k] for k in CITY})
            subtotal = Counter()
            for actor, row in window['actors'].items():
                if not str(actor).isdecimal():
                    return {}
                counts = {k: row[k] for k in COUNTS}
                if 'ownerIdleTicks' in row:
                    counts['ownerIdleTicks'] = row['ownerIdleTicks']
                if extended:
                    counts['enabledTicks'] = sum(line['enabledTicks'] for line in row['lines'].values())
                    counts.update(productSalesMinor=row['productSalesMinor'], productSalesUnits=row['productSalesUnits'])
                    for ident, line in row['lines'].items():
                        if (not _counts(line, LINES) or line['advancedTicks'] > line['lineTicks'] or
                                line['workPoints'] > 100*line['advancedTicks'] or
                                line['contractAdvancedTicks'] > line['contractTicks'] or
                                line['openOrderAdvancedTicks'] > line['openOrderTicks']):
                            return {}
                        lines[actor, ident].update({k: line[k] for k in LINES})
                if (not _counts(counts) or not _counts(row['idleCauses']) or not _counts(row['idleReasons']) or
                        row['staffTicks'] != row['workingTicks'] + row['retainedTicks'] or
                        row['workPoints'] > 100*row['advancedTicks'] or
                        row['equipmentWorkTicks'] > row['equipmentTicks'] or
                        row['advancedTicks']+row['starvedTicks'] > row['lineTicks']):
                    return {}
                people[actor].update(counts)
                subtotal.update(counts)
                causes.update(row['idleCauses'])
                direct.update(row['idleReasons'])
            if extended and subtotal['staffTicks']+window['netRecruitment']+window['unemployedTicks']+(public or 0) != window['populationTicks']:
                return {}
            if public is not None:
                subtotal['publicStaffTicks'] = public
            totals.update(subtotal)
            intervals.append(dict(startTick=previous, endTick=end, **_measures(subtotal, elapsed), **_city(window, elapsed)))
            previous = end
        if previous != diag['tick'] or start < 0:
            return {}
        elapsed = previous-start
        upgrades = []
        for u in record['upgrades']:
            funded = u.get('firstFundedTick')
            if (not _counts(u, ('actor','enterprise','startTick','priceMinor','targetLevel')) or
                    (funded is not None and (type(funded) is not int or not u['startTick'] <= funded <= previous))):
                return {}
            upgrades.append(dict(u, waitTicks=None if funded is None else funded-u['startTick']))
        for stop in record['stops'].values():
            if not _counts(stop, ('longestTicks','longEpisodes','longEpisodeTicks')):
                return {}
        paid = _service_payments(services, people) if start == 0 else None
        if paid is not None:
            totals['servicePaidMinor'] = sum(paid.values())
            for actor in people:
                people[actor]['servicePaidMinor'] = paid[actor]
        line_rows = [dict(actor=actor, id=ident, **r, advancePct=_ratio(100*r['advancedTicks'], r['lineTicks']),
                          enabledAdvancePct=_ratio(100*r['advancedTicks'], r['enabledTicks']),
                          capacityPct=_ratio(r['workPoints'], r['lineTicks']),
                          orderPct=_ratio(100*r['openOrderAdvancedTicks'], r['openOrderTicks']),
                          contractPct=_ratio(100*r['contractAdvancedTicks'], r['contractTicks']))
                     for (actor, ident), r in lines.items()]
        result = dict(startTick=start, endTick=previous, windows=intervals,
                    totals=_measures(totals, elapsed) | _city(city, elapsed),
                    actors={actor: _measures(row, elapsed) for actor, row in people.items()},
                    idleReasons=direct, idleCauses=causes, lines=line_rows, upgrades=upgrades, stops=record['stops'])
        result['performance'] = performance(record['windows'], any(r.get('route') for r in diag.get('transport') or []))
        return research_living.augment(result, record['windows'],diag)
    except (KeyError, TypeError, ValueError, IndexError, AttributeError):
        return {}


# Показатели для сопоставления серий и научного мастера. Для отсутствующего знаменателя значение не определено.
INDICATORS = {
    **research_living.INDICATORS,
    'fullStaff': ('Штат по рецептам', 'чел.', 'Среднее число мест всех оснащённых линий с учётом рецептов.'),
    'productionStaff': ('Штат производственных линий', 'чел.', 'Среднее число занятых в производстве, включая ожидание.'),
    'staff': ('Штат всех служб', 'чел.', 'Среднее число занятых в фазе работы до очередного перераспределения.'),
    'working': ('Фактически работали', 'чел.', 'Оплаченные человеко-тики всех служб / наблюдавшиеся тики.'),
    'retained': ('Удерживались без работы', 'чел.', 'Средний штат за вычетом фактически работавших во всех службах.'),
    'unemploymentPct': ('Доля безработных', '%', 'Сумма безработных по итогам тиков / сумма численности населения.'),
    'openVacancies': ('Открытые вакансии', 'мест', 'Среднее число свободных мест с физической готовностью к работе.'),
    'fundedVacancies': ('Обеспеченные вакансии', 'мест', 'Среднее число открытых мест с учётом бюджета нанимателей.'),
    'meanWageMinor': ('Оплаченная ставка', 'монет / 100 тиков', 'Выплаты всех служб в монетах за 100 оплаченных человеко-тиков.'),
    'unitsPerThousand': ('Производительность труда', 'ед. / 1000 чел.-тиков',
                         'Штучный выпуск всех продуктов на 1000 оплаченных производственных человеко-тиков.'),
    'enabledAdvancePct': ('Активность включённых линий', '%', 'Тики с прогрессом / тики включённых линий.'),
    'advancePct': ('Активность всех линий', '%', 'Тики с прогрессом партии / наблюдавшиеся тики всех оснащённых линий.'),
    'capacityPct': ('Использование мощности', '%', 'Проделанная работа / полная мощность всех линий в окне.'),
    'starvedPct': ('Нехватка сырья', '%', 'Подтверждённое отсутствие входов при NoInputs или NoStaff / все тики линий.'),
    'ownerLoadedTicks': ('Ход собственников с грузом', 'тики', 'Сумма тиков личного движения с грузом у всех участников.'),
    'ownerHarvestTicks': ('Добыча собственниками', 'тики', 'Сумма тиков личных заданий добычи у всех участников.'),
    'ownerSaleTicks': ('Другие действия владельцев', 'тики', 'Заняты без движения, добычи или ручной обработки груза.'),
    'equipmentPct': ('Использование добывающей техники', '%', 'Тики продвижения цикла или занятости личным заданием / все тики оборудования.'),
    'logisticsMinor': ('Прямые расходы на логистику', 'монеты', 'Оплаченные перевозки своими силами, обработка груза, дороги и штрафы.'),
    'servicePaidMinor': ('Оплачено перевозчикам', 'монеты', 'Фактические выплаты заказчиков за выполненную часть перевозок.'),
    'externalSalesMinor': ('Внешний сбыт', 'монеты', 'Оплата товаров столицей и региональным покупателем.'),
    'internalSalesMinor': ('Внутренний товарооборот', 'монеты', 'Оплаченные продажи другим участникам, без повторного учёта покупок.'),
    'productSalesMinor': ('Оплаченная продукция', 'монеты', 'Выручка за товары, которые являются выходом рецептов.'),
    'productSalesUnits': ('Объём оплаченной продукции', 'ед.', 'Число оплаченных единиц товаров, которые являются выходом рецептов.'),
    'importsMinor': ('Оплата импорта', 'монеты', 'Покупки на терминале по проводкам импорта.'),
    'investmentMinor': ('Денежные инвестиции', 'монеты', 'Платежи за землю, здания, оснащение, транспорт и улучшения.'),
}


def comparative_measures(data):
    # Возобновлённое наблюдение без начальных окон годится для описания только своего интервала.
    if not data or data['startTick'] != 0:
        return {}
    return {key: data['totals'].get(key) for key in INDICATORS}


def tables(data):
    """Общие таблицы вкладки экономики и Markdown. Все исходные интервалы остаются в ZIP."""
    result = []
    if not data:
        return result

    def add(title, note, headers, rows):
        if rows:
            if len(rows)>32:
                note += ' Показаны первые 32 строки. Полный список доступен в analysis.json.'
            result.append(dict(title=title, note=note, headers=headers, rows=rows[:32]))

    def money(minor):
        whole, cents = divmod(abs(minor), 100)
        return ('−' if minor < 0 else '')+f'{whole},{cents:02d}'

    def value(number):
        return f'{number:.2f}'.replace('.', ',') if isinstance(number, float) else number

    total = data['totals']
    period = f"Тики {data['startTick']+1}–{data['endTick']}"
    add('Рынок труда', period+'. Средние за тик. Для штата берём состав на момент работы, для населения и вакансий — итог тика.',
        ['Жители', 'Без работы', 'Безработица, %', 'Частный штат', 'На работе', 'Без работы в штате', 'Вакансии', 'Обеспечены'],
        [[value(total[k]) for k in ('population','unemployed','unemploymentPct','staff','working','retained','openVacancies','fundedVacancies')]])
    actors = [('Итого', total)] + [(participant(int(key)), row) for key, row in data['actors'].items()
                                    if any(row[k] for k in COUNTS)]
    add('Штат и оплата', 'План и штат линий относятся к производству. Остальные столбцы включают все службы. Ставка в монетах за 100 оплаченных человеко-тиков.',
        ['Участник','План линий','Штат линий','Работали','Удержано','Ставка','Фонд, мон.'],
        [[name, *(value(r[k]) for k in ('fullStaff','productionStaff','working','retained','meanWageMinor')), money(r['payrollMinor'])] for name, r in actors])
    add('Загрузка и производительность', 'Активность показывает тики с прогрессом среди всех тиков оснащённых линий и отдельно среди включённых. Мощность показывает работу относительно номинала всех линий. Выпуск в штуках разных товаров. Производительность дана на 1000 оплаченных человеко-тиков производства.',
        ['Участник','Тики линий','Активность, %','Из включённых, %','Мощность, %','Без сырья, %','Партий','Выпуск','Производительность'],
        [[name, *(value(r[k]) for k in ('lineTicks','advancePct','enabledAdvancePct','capacityPct','starvedPct','batches','outputUnits','unitsPerThousand'))] for name, r in actors])
    if total.get('publicStaff') is not None:
        add('Общественные рабочие места', 'Среднее по четырём секторам. В частные голоса не входят.',
            ['Заняты', 'Выплаты, мон.', 'Истекло из бюджета, мон.'],
            [[value(total['publicStaff']), *(money(total[k]) if total.get(k) is not None else 'нет данных'
                                               for k in ('publicIncomeMinor','expiredMinor'))]])
    research_living.tables(data, add, money, value)
    add('Оснащённые линии', 'При заказе и по договору загрузка рассчитана только за время открытого заказа столицы или действующего обязательства владельца по этому товару. Открытый заказ ещё могут исполнить конкуренты.',
        ['Владелец','Линия','Всего тиков','Включена','Все, %','Включённые, %','Мощность, %','При заказе, %','По договору, %'],
        [[r['actor'], r['id'], *(value(r[k]) for k in ('lineTicks','enabledTicks','advancePct','enabledAdvancePct','capacityPct','orderPct','contractPct'))]
         for r in data['lines']])
    add('Простои линий', 'Уточняющий признак помогает отличить нехватку работников от отсутствия сырья и ожидания перевозки. В каждой группе причин тик учитывается один раз.',
        ['Разбор','Признак','Тики линий'],
        [[label, reason(code), n] for key, label in [('idleReasons','Состояние'),('idleCauses','Уточнение')]
         for code, n in Counter(data[key]).most_common()])
    add('Длительные простои', 'Эпизод включает все подряд идущие тики без продвижения партии, даже если причина меняется. Учтены эпизоды от 60 тиков, включая продолжающиеся.',
        ['Линия','Эпизоды','Всего тиков','Начало самого длинного','Его длительность'],
        [[ident, r['longEpisodes'], r['longEpisodeTicks'], r.get('longestStart'), r['longestTicks']]
         for ident,r in data['stops'].items() if r['longEpisodes']])
    add('Время собственников и механизация', 'Длительности указаны в тиках. Вождение входит в движение. Прочее включает продажу и иные задания. Работа техники включает тики продвижения добычи или занятости личным заданием. Сопоставьте выпуск и затраты с контрольным вариантом на том же seed, чтобы оценить эффект механизации.',
        ['Участник','С грузом','Без груза','За рулём','Добыча','Обработка','Прочее','Свободен','Рейсы линий','Работа техники','Техника, %','Добыто техникой'],
        [[name, r['ownerLoadedTicks'], r['ownerTravelTicks']-r['ownerLoadedTicks'], r['ownerDrivingTicks'],
          r['ownerHarvestTicks'],r['ownerHandlingTicks'],r['ownerSaleTicks'],r.get('ownerIdleTicks'),
          *(value(r[k]) for k in (
                                         'trips','equipmentWorkTicks','equipmentPct','machineUnits'))] for name, r in actors])
    add('Сбыт и затраты', 'Монеты. Здесь нет оплат жителей и казны. Сделки между предприятиями учтены у продавца. Прямая логистика включает выплаты работникам, обработку груза и дорожные платежи. Финансирование услуг за вычетом возвратов может включать незакрытое эскроу. В инвестиции входят и покупки за счёт поддержки.',
        ['Участник','Внешний сбыт','Предприятиям','Импорт','Энергия','Логистика','Финансирование услуг','Оплачено перевозчикам','Инвестиции'],
        [[name, *(money(r[k]) if k in r else None for k in ('externalSalesMinor','internalSalesMinor','importsMinor','energyMinor',
          'logisticsMinor','netServiceFundingMinor','servicePaidMinor','investmentMinor'))] for name, r in actors])
    if 'productSalesMinor' in total:
        add('Оплаченная продукция', 'Часть общего сбыта по товарам, получаемым из рецептов. Возможна перепродажа купленного товара.',
            ['Участник','Выпуск, ед.','Продано, ед.','Выручка, мон.'],
            [[name, r['outputUnits'], r['productSalesUnits'], money(r['productSalesMinor'])] for name, r in actors])
    add('Накопление на расширение', 'От первого наблюдения уровня до появления доступной суммы на строительные работы. Земля, материалы и XP проверяются отдельно. Прочерк означает, что достаточная сумма не наблюдалась.',
        ['Участник','Предприятие','Уровень','Начало','Цена, мон.','Достаточно в тик','Ожидание, тики'],
        [[row['actor'], row['enterprise'], row['targetLevel'], row['startTick'], money(row['priceMinor']),
          row.get('firstFundedTick'), row['waitTicks']] for row in data['upgrades']])
    windows = data['windows']
    shortened = len(windows)>12
    add('Динамика производства', 'Непересекающиеся интервалы с включёнными концами. '+
        ('Показаны первые и последние шесть. Все интервалы доступны в analysis.json.' if shortened else ''),
        ['Тики','Штат','На работе','Загрузка, %','Мощность, %','Без сырья, %','Выпуск','Сбыт, мон.'],
        [[f"{r['startTick']+1}–{r['endTick']}", *(value(r[k]) for k in ('staff','working','advancePct','capacityPct','starvedPct','outputUnits')),
          money(r['externalSalesMinor']+r['internalSalesMinor']+r.get('residentIntervalMinor',0)+r.get('aidIntervalMinor',0))] for r in (windows[:6]+windows[-6:] if shortened else windows)])
    return result


def performance(windows, routes=False):
    """Потоки входов в штуках за 100 тиков предприятия. Доли без знаменателя не определены."""
    result = []
    previous = {}
    for window in windows:
        for ident, plant in window.get('production', {}).items():
            ticks, lines = plant['ticks'], plant['lineTicks']
            owner = window['actors'][str(plant['actor'])]
            components = {}
            for name, item in plant['inputs'].items():
                rates = {k+'100': _ratio(100*item[k], ticks) for k in
                         ('required', 'consumed', 'received', 'extracted', 'potentialExtraction', 'delivered')}
                missing=routes and 'itineraryTrips' not in item
                components[name] = dict(item, **rates, turnover=None if missing or item.get('itineraryTrips') else _ratio(item['tripTicks'], item['trips']),
                    payloadPct=None if missing or item.get('unloadEvents') or item.get('itineraryTrips') else
                        _ratio(100*item['deliveredVolume'], item['truckCapacity']),
                    fillPct=_ratio(100*item['bufferVolume'], item['bufferCapacity']))
                if missing:
                    components[name].update(delivered=None,deliveredVolume=None,delivered100=None,trips=None)
            old, spent = previous.get(ident, (None, 0))
            output = _ratio(100*plant['output'], ticks)
            result.append(dict(plant, inputs=components, end=window['endTick'],
                load=_ratio(100*plant['advanced'], lines), technical=_ratio(plant['workPoints'], lines),
                output100=output, wage100=_ratio(plant['laborMinor'], plant['peopleTicks']),
                batchLaborMinor=_ratio(plant.get('completedLaborMinor', 0), plant.get('costedBatches', 0)),
                batchEnergyMinor=_ratio(plant.get('completedEnergyMinor', 0), plant.get('costedBatches', 0)),
                ownerInvestmentMinor=owner['investmentMinor'], ownerLogisticsMinor=owner['logisticsMinor'],
                ownerSalesMinor=owner.get('productSalesMinor'), previousOwnerInvestmentMinor=spent,
                outputChange100=output-old if old is not None and output is not None else None))
            previous[ident] = output, owner['investmentMinor']
    return result

"""E5.5. Раздельные каналы продаж и бухгалтерская сверка по окнам Simulation.Hosting."""
from collections import Counter

INDICATORS = {
    'residentPaidMinor': ('Расходы жителей', 'монеты', 'Все оплаченные покупки жителей из фонда зарплат, включая потребительский импорт.'),
    'aidPaidMinor': ('Продовольственная помощь', 'монеты', 'Оплачено казной продавцам за еду, включая резерв.'),
    'budgetMinor': ('Свободный бюджет жителей', 'монеты', 'Направленная на покупки доля зарплат за вычетом платежей жителей.'),
    'foodPct': ('Покрытие потребности в пище', '%', 'Съеденные порции жителей и помощи / вся потребность, включая открытый период.'),
    'localSharePct': ('Доля местного сбыта', '%', 'Местные продажи предприятиям, жителям и казне / все продажи товаров.'),
    'businessSharePct': ('Доля межфирменного сбыта', '%', 'Продажи другим предпринимателям / все продажи товаров.'),
    'tradingPairs': ('Торговые пары', 'пар', 'Различные пары продавец → предприниматель с фактической оплатой.'),
    'sellerHhi': ('Концентрация местных поставщиков', 'доля', 'Сумма квадратов долей продавцов в выручке между предпринимателями.'),
    'importStockoutTicks': ('Дефицит импорта', 'товаро-тики', 'Сумма тиков нулевого остатка по всем товарам импорта.'),
    'localSavingMinor': ('Разница с импортом', 'монеты', 'Цена доступного импорта минус местная цена за купленный объём без доставки.'),
    'deliverySuccessPct': ('Доля исполненных поставок', '%', 'Полностью выполненные договоры среди закрытых, включая столицу.'),
    'meanDeliveryTicks': ('Срок поставки', 'тики', 'Среднее от заключения договора до полной отгрузки.'),
    'vehicleUsePct': ('Использование автомобилей', '%', 'Активные тики, включая ожидание / тики владения всеми машинами без добытчиков.'),
    'payloadPct': ('Заполнение кузова', '%', 'Занятый объём / доступная полная вместимость за активные тики транспорта.'),
    'speed': ('Фактическая скорость', 'клетки/тик', 'Пробег по клеткам за активный тик, включая повороты и очереди.'),
    'oldRoadDistance': ('Путь по старой дороге', 'клетки', 'Число пройденных клеток, отнесённых к старой дороге по концу тика.'),
    'roadStages': ('Дорожные работы', 'этапы', 'Завершённые участниками этапы строительства и улучшения дорог.'),
    'activeCashMinor': ('Доступные деньги предпринимателей', 'монеты', 'Остатки за вычетом резервов на личных счетах всех участников.'),
    'moneyMinor': ('Денежная масса', 'монеты', 'Сумма всех остатков на конец последнего окна, включая удержания и эскроу.'),
    'errorMinor': ('Расхождение счетов', 'монеты', 'Балансы минус начальные деньги минус приток плюс отток.'),
}
FLOWS = ('starvedMilliUnits contractsClosed fulfilled expired deliveryTicks waitingForPickupTicks incomingTicks '
         'reordered buyOrders roadStages roadImprovements pavers vehicleTicks activeVehicleTicks emptyLegs '
         'manualLegs delegatedLegs volumeTicks capacityTicks delays importStockoutTicks comparablePurchases '
         'localSavingMinor remoteUnits').split()
EXTRA = 'filledBuyOrders roadFeesMinor roadWagesMinor roadRewardMinor paverCostMinor'.split()
LEVELS = ('initialMinor moneyMinor treasuryMinor externalInMinor externalOutMinor errorMinor wageBalanceMinor '
          'budgetMinor aidBudgetMinor reserve unmet residentPaidMinor aidPaidMinor earnedMinor residentConsumed '
          'aidConsumed need fundedMinor aidPurchased furniturePurchased missed targeted incomeOutsideBudgetMinor').split()
SURFACES = {'OldRoad': 'Старая дорога', 'Dirt': 'Грунтовая', 'Improved': 'Улучшенная', 'Highway': 'Шоссе', 'Terrain': 'Вне дороги'}
CHANNELS = {'resident': 'Жители', 'municipal': 'Казна', 'local': 'Предприятия', 'external': 'Внешний', 'imports': 'Импорт'}
ROLES = {'Production': 'Производство', 'Extraction': 'Добыча', 'RoadWorks': 'Дороги', 'Logistics': 'Перевозка',
         'Handling': 'Погрузка', 'DeliveryService': 'Услуга водителя'}


def ratio(a, b):
    return a/b if b else None


def augment(data, source, diag=None):
    """Финансы и накопления берутся с последней границы, изменения из потоков."""
    if data['startTick'] != 0 or not all(isinstance(w.get('living'), dict) for w in source):
        return data
    flows, pairs, distance, travel, staff, shortage, revenue, units = (Counter() for _ in range(8))
    intervals, previous = [], Counter()
    fields = FLOWS + [k for k in EXTRA if all(k in w['living'] for w in source)]
    facts = data['totals']
    first_vehicle = None
    worst = payroll = 0

    def rates(r, route):
        return dict(roadBuilt=r['roadStages']-r['roadImprovements'],
                    deliveryExpiredPct=ratio(100*r['expired'], r['contractsClosed']),
                    deliverySuccessPct=ratio(100*r['fulfilled'], r['contractsClosed']),
                    meanDeliveryTicks=ratio(r['deliveryTicks'], r['fulfilled']),
                    vehicleUsePct=ratio(100*r['activeVehicleTicks'], r['vehicleTicks']),
                    payloadPct=ratio(100*r['volumeTicks'], r['capacityTicks']),
                    speed=ratio(sum(route.values()), r['activeVehicleTicks']), oldRoadDistance=route.get('OldRoad', 0))

    cities={c['tick']:c['city'] for c in (diag or {}).get('community') or []}
    taxes,consumer_bills=Counter(),Counter()
    for p in (diag or {}).get('payments') or []:
        if p['reason'].startswith('ResidentIncomeTax:') and p['from']=='WagesSink' and p['to']=='Treasury':
            taxes[p['start']]+=p['minor']
        if p['reason']=='ConsumerImport' and p['from']=='WagesSink' and p['to']=='External':
            consumer_bills[p['start']]+=p['minor']
    withheld=imported_minor=durable_local=0
    for window, output in zip(source, data['windows']):
        row = window['living']
        if (not isinstance(row['cityDemand'], bool) or type(row['maxWaitingTicks']) is not int or row['maxWaitingTicks'] < 0
                or any(type(v) is not int or v < 0 for key in ('travel','distance','staffTicks','pairsMinor') for v in row[key].values())
                or set(row['distance']) != set(row['travel']) or row['activeVehicleTicks'] > row['vehicleTicks']
                or any(type(stock[k]) is not int or stock[k] < 0 for stock in row['imports'].values()
                       for k in ('priceMinor','stockoutTicks','remaining'))
                or any(type(row[k]) is not int or (row[k] < 0 and k not in ('localSavingMinor','errorMinor')) for k in fields+LEVELS)
                or row['roadImprovements'] > row['roadStages']
                or row['fulfilled']+row['expired'] != row['contractsClosed']
                or row['moneyMinor']-row['initialMinor']-row['externalInMinor']+row['externalOutMinor'] != row['errorMinor']
                or sum(row['travel'].values()) != row['activeVehicleTicks']
                or sum(row['staffTicks'].values()) != output['staffTicks']
                or sum(v['stockoutTicks'] for v in row['imports'].values()) != row['importStockoutTicks']):
            raise ValueError('Несогласованные измерения города')
        payroll += output['payrollMinor']
        public, expired = row.get('publicIncomeMinor'), row.get('expiredMinor')
        if window.get('publicStaffTicks') is not None:
            if any(type(n) is not int or n < 0 for n in (public, expired)):
                raise ValueError('Нет полного учёта четырёх секторов и бюджета')
            if any(row[k] < (previous.get(k) or 0) for k in ('publicIncomeMinor','expiredMinor')):
                raise ValueError('Нарушена монотонность выплат или истёкших средств')
            output.update(publicIncomeMinor=public, expiredMinor=expired)
            facts.update(publicIncomeMinor=public, expiredMinor=expired)
        elif public is not None or expired is not None:
            raise ValueError('Нет измерения общественной занятости')
        withheld+=sum(taxes[t] for t in range(window['startTick'],window['endTick'],100))
        city=cities.get(window['endTick']) or {}
        a=(city.get('data') or {}).get('living') or {}
        savings=(city.get('data') or {}).get('facts')
        purchases=(savings or {}).get('purchases',[])
        durable=(savings or {}).get('durablePaid',0)
        released=(expired or 0) if savings else 0
        pending=row['earnedMinor']-row['fundedMinor']-row['incomeOutsideBudgetMinor']-durable+released
        extra=a.get('extraPortions',0)
        bills=sum(consumer_bills[t] for t in range(window['startTick'],window['endTick'],100))
        imported_minor+=bills
        consumer=(city.get('data') or {}).get('consumers') or {}
        receipts=consumer.get('totals',[])
        imported_units=sum(g['importUnits'] for g in receipts)
        if imported_minor!=sum(g['importMinor'] for g in receipts):
            raise ValueError('Импорт жителей расходится с внешними платежами')
        if a:
            if (city['income']!=payroll+(public or 0) or sum(a['units'])+imported_units!=row['residentConsumed']
                    or sum(a['portions'])+imported_units!=row['residentConsumed']+extra
                    or sum(a['cost'])+imported_minor!=row['residentPaidMinor']
                    or sum(city['data']['wallet'])+a['reserve']!=row['budgetMinor']
                    or a['savings']!=row['incomeOutsideBudgetMinor']):
                raise ValueError('Не сходятся порции или сбережения')
            output.update(withheldMinor=withheld,extraPortions=extra)
            facts.update(withheldMinor=withheld,extraPortions=extra,foodNeed=a['foodNeed'],
                         foodPrivate=sum(a['covered'][:3]),foodPublic=sum(a['public'][:3]),
                         foodMissed=sum(city['data']['unmet'][:3]),foodOpen=sum(city['data']['demand'][:3]))
            if facts['foodNeed']!=facts['foodPrivate']+facts['foodPublic']+facts['foodMissed']+facts['foodOpen']:
                raise ValueError('Не сходятся пищевые порции')
        if row['cityDemand'] and (row['earnedMinor']+withheld != payroll + (public or 0)
                or row['earnedMinor'] != row['residentPaidMinor'] + row['wageBalanceMinor'] + durable
                or pending < 0
                or row['fundedMinor'] != row['residentPaidMinor'] + row['budgetMinor'] + (expired or 0)
                or row['need'] != row['residentConsumed'] + row['aidConsumed'] + row['unmet'] + row['missed'] + extra
                or row['aidPurchased'] != row['aidConsumed'] + row['reserve']):
            raise ValueError('Не сходятся доходы или продовольствие')
        channel = Counter()
        for key, entry in row['sales'].items():
            kind, _, item = key.partition('.')
            if kind not in CHANNELS or not item or any(type(entry[k]) is not int or entry[k] < 0 for k in ('amountMinor','quantity')):
                raise ValueError('Некорректная запись о сделке')
            channel[kind] += entry['amountMinor']
            revenue[key] += entry['amountMinor']
            units[key] += entry['quantity']
        local=sum(x['localMinor'] for x in purchases)
        if (sum(row['pairsMinor'].values()) != output['internalSalesMinor'] or
                channel['local'] != output['internalSalesMinor'] or channel['external'] != output['externalSalesMinor'] or
                channel['imports'] != output['importsMinor'] or
                channel['resident'] + bills - (local-durable_local) != row['residentPaidMinor'] - previous['residentPaidMinor'] or
                channel['municipal'] != row['aidPaidMinor'] - previous['aidPaidMinor']):
            raise ValueError('События продаж и проводки расходятся')
        durable_local=local
        flows.update({key: row[key] for key in fields})
        pairs.update(row['pairsMinor'])
        distance.update(row['distance'])
        travel.update(row['travel'])
        staff.update(row['staffTicks'])
        shortage.update({k: v['stockoutTicks'] for k, v in row['imports'].items()})
        first_vehicle = first_vehicle or row['firstVehicleTick']
        worst = max(worst, row['maxWaitingTicks'])
        active_cash = sum(r['availableMinor'] for r in window['actors'].values())
        output.update({k: row[k] for k in LEVELS+fields}, activeCashMinor=active_cash)
        output.update(rates(row, row['distance']), maxWaitingTicks=row['maxWaitingTicks'])
        for item, stock in row['imports'].items():
            output[f'importPrice.{item}'] = stock['priceMinor']
        output.update(pendingIncomeMinor=pending,
                      tradingPairs=len(row['pairsMinor']), oldRoadTicks=row['travel'].get('OldRoad', 0),
                      lostUnits=row['starvedMilliUnits']/1000, residentIntervalMinor=channel['resident'], aidIntervalMinor=channel['municipal'],
                      unitsPerTick=output['outputUnits']/(output['endTick']-output['startTick']))
        if consumer:
            output.update(consumerImportsIntervalMinor=bills,consumerImportsMinor=imported_minor,
                          residentLocalMinor=row['residentPaidMinor']-imported_minor)
        intervals.append(dict(endTick=window['endTick'], imports=row['imports'], sales=row['sales']))
        previous = row

    final = source[-1]['living']
    facts.update(consumerImportsMinor=imported_minor,residentLocalMinor=final['residentPaidMinor']-imported_minor)
    city = facts['internalSalesMinor'] + facts['residentLocalMinor'] + final['aidPaidMinor']
    sold = city + facts['externalSalesMinor']
    sellers = Counter()
    for key, amount in pairs.items():
        sellers[key.split('.')[0]] += amount
    facts.update({k: final[k] for k in LEVELS}, **flows)
    facts.update(rates(flows, distance))
    facts.update(pendingIncomeMinor=output['pendingIncomeMinor'], firstVehicleTick=first_vehicle, maxWaitingTicks=worst,
                 activeCashMinor=output['activeCashMinor'], unitsPerTick=facts['outputUnits']/data['endTick'],
                 foodPct=ratio(100*(final['residentConsumed']+final['aidConsumed']), final['need']),
                 localSharePct=ratio(100*city, sold), businessSharePct=ratio(100*facts['internalSalesMinor'], sold),
                 tradingPairs=len(pairs), sellerHhi=ratio(sum(a*a for a in sellers.values()), sum(sellers.values())**2))
    if 'foodNeed' in facts:
        facts['foodPct']=ratio(100*(facts['foodPrivate']+facts['foodPublic']), facts['foodNeed'])
    data['living'] = dict(cityDemand=final['cityDemand'], distance=distance, travel=travel, staffTicks=staff, pairsMinor=pairs,
                          shortage=shortage, revenue=revenue, sold=units, intervals=intervals)
    return data


def tables(data, add, money, value):
    if not (view := data.get('living')):
        return
    t = data['totals']

    def values(*keys):
        return [money(t[k]) if k.endswith('Minor') else value(t[k]) for k in keys]

    add('Расчёты за товары', 'Деньги за фактически переданные товары, в монетах. Внутренний сбыт включает три местных канала. Импорт показан отдельно.',
        ['Предприятия', 'Жители в городе', 'Казна', 'Внешний сбыт', 'Импорт предприятий', 'Импорт жителей', 'Между предприятиями, %', 'Внутри города, %'],
        [values('internalSalesMinor','residentLocalMinor','aidPaidMinor','externalSalesMinor','importsMinor','consumerImportsMinor','businessSharePct','localSharePct')])
    add('Денежный баланс', 'Монеты. Все счета на конец равны началу плюс приток минус отток. Свободные деньги участников входят в общую сумму.',
        ['Начало','Приток','Отток','Все счета','Расхождение','Свободно у участников','Казна'],
        [values('initialMinor','externalInMinor','externalOutMinor','moneyMinor','errorMinor','activeCashMinor','treasuryMinor')])
    if view['cityDemand']:
        add('Бюджет жителей', 'В монетах. Доступно для покупок — неистраченная часть направленных на покупки зарплат. Новые начисления ожидают распределения в начале следующего периода. Вне бюджета показана сумма, отложенная на прошлых распределениях.',
            ['Чистый доход','Направлено на покупки','Потрачено','Доступно','Вне бюджета','Новые начисления','На счёте зарплат'],
            [values('earnedMinor','fundedMinor','residentPaidMinor','budgetMinor','incomeOutsideBudgetMinor','pendingIncomeMinor','wageBalanceMinor')])
        add('Питание и социальная помощь', 'Съеденные порции и пропуски за всё время. Остатки запаса и потребности — на конец. Объём запаса в потребление не входит.',
            ['Потребность','Куплено жителями для питания','Выдано помощи','В запасе','Пропущено','Открыто','Покрыто, %','Бюджет помощи, мон.'],
            [values('foodNeed','foodPrivate','foodPublic','reserve','foodMissed','foodOpen','foodPct','aidBudgetMinor')
             if 'foodNeed' in t else values('need','residentConsumed','aidConsumed','reserve','missed','unmet','foodPct','aidBudgetMinor')])
    add('Связи предприятий', 'Пары направленные. Концентрация — сумма квадратов долей продавцов в обороте между предприятиями. Разница с импортом не учитывает перевозку и считается только при доступном количестве.',
        ['Заявки на покупку','Из них автоматических','Торговые пары','Концентрация','Сравнимых покупок','Импорт минус местная цена, мон.'],
        [values('buyOrders','reordered','tradingPairs','sellerHhi','comparablePurchases','localSavingMinor')])
    if 'filledBuyOrders' in t:
        add('Исполнение заявок на покупку', 'Включает полностью доставленные заказы, в том числе разделённые между несколькими поставщиками. Договоры со столицей в число заявок не входят.',
            ['Опубликовано','Исполнено полностью'], [values('buyOrders','filledBuyOrders')])
    add('Снабжение и поставки', 'Включает договоры со столицей. Срок для полностью выполненных договоров. Потери оцениваются по полному составу за тики без сырья. Другие одновременные ограничения не вычитались.',
        ['Закрыто','Исполнено','Просрочено','Успех, %','Просрочка, %','Срок, тики','До погрузки, тики','Входящие рейсы, тики','Выпуск за тик','Потери до, ед.'],
        [[*values('contractsClosed','fulfilled','expired','deliverySuccessPct','deliveryExpiredPct','meanDeliveryTicks','waitingForPickupTicks','incomingTicks','unitsPerTick'),
          value(t['starvedMilliUnits']/1000)]])
    add('Занятость по службам', 'Среднее число нанятых, включая ожидающих работу.', ['Служба', 'Штат'],
        [[ROLES.get(key,key),value(ticks/data['endTick'])] for key,ticks in view['staffTicks'].items()])
    add('Машины и дороги', 'Работа за рулём и делегированные плечи считаются по сменам цели. Пустые плечи входят в эти два столбца. Дальняя добыча — западная треть карты.',
        ['Первая покупка','Использование, %','Кузов, %','Лично','Делегировано','Порожние','Задержки','Максимум, тики','Добыто вдали'],
        [values('firstVehicleTick','vehicleUsePct','payloadPct','manualLegs','delegatedLegs','emptyLegs','delays','maxWaitingTicks','remoteUnits')])
    add('Путь по покрытиям', 'Покрытие по позиции конца тика. Время включает повороты и ожидание. Дальность — сумма модулей изменения координат.',
        ['Покрытие','Клетки','Тики','Клеток за тик'],
        [[SURFACES.get(k,k),view['distance'][k],n,value(ratio(view['distance'][k], n))] for k,n in view['travel'].items()])
    add('Строительство дорог', 'Считаются завершённые этапы, включая улучшения. Один участок может проходить несколько этапов.',
        ['Дорожные машины','Все этапы','Новые клетки','Улучшения'], [values('pavers','roadStages','roadBuilt','roadImprovements')])
    if 'roadFeesMinor' in t:
        add('Дорожные расходы', 'В монетах. Плата за начало этапов и зарплаты дорожников, включая проезд. Материалы отдельно не переоценивались. Оплата заказа показана как поступление.',
            ['Техника','Оплачено этапов','Зарплаты','Получено за заказы'], [values('paverCostMinor','roadFeesMinor','roadWagesMinor','roadRewardMinor')])
    add('Наличие у столицы', 'Цена последнего периода в монетах. Остаток на конец. Тики дефицита засчитываются только при нулевом остатке.',
        ['Товар','Количество','Цена','Тики дефицита'],
        [[item,r['remaining'],money(r['priceMinor']),view['shortage'][item]] for item,r in view['intervals'][-1]['imports'].items()])
    add('Цены оплаченных сделок', 'Средняя цена единицы в монетах взвешена по количеству. Разрезы по окнам сохранены в analysis.json.',
        ['Канал','Товар','Объём','Оплата','Цена за единицу'],
        [[CHANNELS[key.split('.')[0]],key.partition('.')[2],n,money(view['revenue'][key]),value(ratio(view['revenue'][key]/100,n))]
         for key,n in sorted(view['sold'].items())])
    windows = data['windows']
    add('Динамика платежей', 'Обороты за отдельные окна в монетах. Бюджет и денежная масса — на границе окна.' +
        (' Показано по шесть окон каждого края.' if len(windows)>12 else ''),
        ['Тики','Предприятия','Жители','Казна','Внешний сбыт','Импорт','Бюджет жителей','Все счета'],
        [[f"{r['startTick']+1}–{r['endTick']}", *(money(r[k]) for k in ('internalSalesMinor','residentIntervalMinor',
          'aidIntervalMinor','externalSalesMinor','importsMinor','budgetMinor','moneyMinor'))]
         for r in (windows[:6]+windows[-6:] if len(windows)>12 else windows)])

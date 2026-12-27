"""Лента предпринимателя. Только зафиксированные наблюдения, без повторного запуска политики."""
import heapq
import json

CATEGORIES = dict(market='Анализ рынка', investment='Инвестиции', specialization='Выбор специализации',
                  production='Производство', recipe='Выбор рецепта', labor='Наём', plan='План действий',
                  extraction='Собственная добыча', supply='Снабжение', sales='Продажа', wholesale='Оптовый договор',
                  assortment='Ассортимент и цены', automation='Автоматизация', idle='Ожидание',
                  problem='Проблема', recovery='Восстановление', downtime='Простой цеха',
                  constraint='Исключённый вариант', result='Результат')
STATUS = dict(declined='Отказ', excluded='Вариант исключён', matched='Совпадение с выбором',
              current='Текущий рецепт', selected='Выбран план', waiting='Ожидание', focus='Направление развития',
              accepted='Команда принята', failed='Срыв исполнения', started='Начало работы',
              executed='Исполнено', completed='Завершено', observed='Диагностика исследователя')
ITEMS = dict(furniture='мебель', electronics='электроника', bread='хлеб', cheese='сыр', grain='зерно',
             curd='творог', milk='молоко', pastry='выпечка', cream='сливки', spare='запчасти', glass='стекло',
             window='окна', box='коробки', plank='доски', wood='древесина', steel='сталь', copper='медь',
             cement='цемент', stone='камень', flour='мука', sand='песок', iron='железо',
             gravel='щебень', lubricant='смазка', sugar='сахар', concrete='бетон', oil='нефть', limestone='известняк',
             coke='кокс', soda='сода', bitumen='битум', asphalt='асфальт', iron_ore='железная руда', plastic='пластик',
             aluminum='алюминий', wire='проволока', beam='балка', bauxite='бокситы', steel_sheet='стальной лист',
             beet='свёкла', coal='уголь', copper_ore='медная руда', motor='двигатель', chip='микросхема',
             board='плата', controller='контроллер', drive='привод', prochip='процессор', quartz='кварц',
             food='пищевая промышленность', materials='стройматериалы', woodworking='деревообработка',
             dairy='молочная промышленность', chemical='химическая промышленность', metallurgy='металлургия',
             electronics_industry='электронная промышленность', sputnik20='Спутник 20',
             extractor_mine_1='горная техника', extractor_forest_1='лесозаготовительная техника',
             extractor_dairy_1='оборудование фермы', extractor_field_1='полевая техника')
ACTIONS = dict(Trial='пробная продажа', SelectRecipe='выбор рецепта', OpenShelf='открытие полки',
               StockShelf='пополнение полки', Withdraw='освобождение полки', Reprice='изменение цены',
               Product='смена ассортимента', Expand='расширение производства', ExpandEnterprise='расширение предприятия',
               BuyImport='импорт', BuyLocal='местная закупка', OwnSupply='собственная поставка', Workshop='цех',
               Harvest='добыча', SellCapital='продажа столице', NewIndustry='новое предприятие', CollectPaid='самовывоз',
               StorageConstructionStarted='начата стройка', HandcartPurchased='куплена тележка',
               ParcelPurchased='куплен участок', EquipmentPurchased='куплено оборудование',
               ResourcePurchased='приобретены права на ресурс', WorkshopBatchStarted='начата партия', ProductionCompleted='выпуск продукции', ShelfSale='продажа с полки',
               ShelfReplenished='пополнение полки', ShelfChanged='изменение полки', WholesaleSale='оптовая продажа',
               CapitalSaleSettled='оплата от столицы', BuildingUpgraded='улучшение здания', KitSale='технологический заказ',
               ImportPurchased='оплачен импорт', VehiclePurchased='куплен транспорт', BuildingConstructed='построено здание',
               ResumeProduction='возобновление работы', Idle='пауза', OfferWholesale='предложение опта',
               AcceptWholesale='принятие оптового предложения', RequestWholesale='запрос опта', Plan='план',
               PublishNeed='публикация заявки', StockAhead='пополнение запаса', DeliverInput='доставка сырья',
               AssignTruck='назначение грузовика', BuyTruck='покупка грузовика', BuyMachine='покупка техники',
               Automate='автоматизация', Delegate='делегирование', Command='команда', PrepareGrowth='подготовка к развитию',
               HaulOutput='вывоз продукции', CombinedTrip='совмещённый рейс', WholesalePickup='самовывоз по договору',
               AcceptProvincialSupport='стартовая поддержка', BuildProduction='строительство производства',
               MovementBlocked='путь прерван', MovementRecovered='путь пересмотрен', RouteReview='пересмотр маршрута',
               Diversify='открытие нового направления', CancelNeed='отмена заявки', YieldAccess='освобождение подъезда',
               Vertical='развитие производственной цепочки', Modernize='модернизация', RouteConfigured='настройка маршрута',
               DispatchDistribution='рейс для сбыта', StowCargo='перенос груза на склад', SealLot='упаковка партии',
               FulfilNeed='выполнение заявки', RouteTurnedBack='возврат с маршрута', AcquireSite='покупка участка добычи',
               InstitutionPrice='цена для учреждения', Deploy='развёртывание техники', CollectProvincialSupply='получение поставки',
               CollectHandcart='получение тележки', DispatchPaid='рейс за оплаченным товаром', LogisticsPurchased='приобретение транспорта',
               BuyHandcart='покупка тележки', ShopPickup='самовывоз из лавки', Relocate='смена позиции',
               ModernizeWorkshop='модернизация цеха', WorkshopModernizationStarted='начата модернизация цеха',
               WorkshopModernizationCompleted='завершена модернизация цеха', DispatchPurchase='рейс за покупкой',
               FinishPurchase='завершение закупки', UpgradeShop='расширение лавки', ShelfTarget='цель пополнения полки',
               AssignWorkers='назначение работников', AdjustWage='изменение оплаты труда', FinishDistribution='завершение рейса',
               RouteCancelled='маршрут отменён', SupplyKit='снабжение заказа', HireDriver='наём водителя')
REASONS = dict(NoDemand='Контроллер не нашёл подтверждённого спроса', NoSlot='Нет свободной ассортиментной полки',
               NoNewEvidence='Нет новых данных для повторной пробы', InputOrCapacity='Не получена оценка рецепта',
               LowMargin='Оценка доходности не прошла порог', NoRoom='Не хватает свободного места',
               NoInputs='Не хватает сырья', NoStaff='Не хватает работников', NoOutputSpace='Нет места для выпуска',
               NoCash='Не хватает свободных денег', NoFeasibleStart='Нет допустимого варианта запуска',
               MaintenanceBuffer='Детали нужны для автоматического обслуживания исходной площадки',
               PickupExhausted='К моменту погрузки оплаченный товар уже забрали',
               TurnTargetChanged='Во время поворота изменилась цель маршрута',
               RouteTargetChanged='Во время движения изменилась цель маршрута',
               FleetBuffer='Детали нужны автопарку на исходной площадке',
               OtherPriority='Приоритет у другой задачи', ProductionReserve='Запас нужен производству',
               Reserve='Не пройдена проверка резерва', ChangedConditions='Условия выполнения изменились',
               InterruptedTravel='Путь прерван до прибытия', ContinueCurrent='Выгоднее продолжать текущее дело',
               NegativeMargin='Неположительная оценка маржи', UnconfirmedDemand='Не подтверждены спрос или объём партии',
               CapitalReserve='Не проходит проверка резерва', WorkingCapital='Не хватает оборотных средств',
               Payback='Нет положительной отдачи на горизонте плана', Paused='Работа приостановлена',
               ContractExpired='Срок договора истёк', CurrentRecipe='Рецепт уже используется',
               Chosen='Цель и товар совпали с выбором', Focus='Выбрано направление, исполнение ещё не подтверждено',
               BatchInProgress='Партия в работе', NoDestinationSpace='Нет места у получателя', FundedStart='Профинансирован старт',
               CapitalDemand='Есть предложение столицы', Rotate='Смена товара на полке', Open='Полка открыта',
               Closed='Полка закрыта', Reassess='Повторная оценка', BlockedPlan='План заблокирован',
               DeliveryCost='Расчётная отдача не покрывает затраты на доставку', Covered='Потребность уже покрыта',
               FleetService='Обслуживание транспорта', DeliveredCost='Не проходит оценка стоимости с доставкой',
               Fulfilled='Заявка исполнена', FundedDemand='Есть обеспеченный деньгами спрос', TrialMaterial='Сырьё для пробной партии',
               WearMaterial='Из-за износа для начала выбранной партии требуется дополнительное сырьё',
               MissingInput='Не хватает компонента', Terminal='Торговый терминал', ExpansionMaterials='Материалы для расширения',
               DeliveredReturn='Оценена отдача с учётом снабжения', CoreSupply='Не выполнено условие устойчивой работы основного производства',
               BetterImport='По оценке выгоднее импорт', Trial='Проверка сбыта', OpenStock='Есть свободный запас',
               PublicNeed='Опубликована потребность', FundedTrial='Обеспечение пробной партии', RevisedSupply='Пересмотр снабжения',
               Buffer='Пополнение страхового запаса', Working='Работа продолжается', OwnSales='Учтены собственные продажи',
               RecipeChanged='Изменился рецепт', Unclaimed='Оплаченный груз ещё не забран', ConsumptionRate='Учтён темп расхода',
               Deadline='Ограничение по сроку', FreeCarrier='Доступен транспорт', Funded='Есть финансирование',
               UserPaused='Цех приостановлен по команде', VoluntaryBoxes='Добровольная упаковка',
               PlantService='Обслуживание производства', Expand='Расширение', FinishBatch='Завершение партии',
               AwaitingBuyer='Ожидание покупателя', ConstructionPurchase='Покупка для строительства',
               Backhaul='Закупка на обратном пути', Shelf='Сбыт через полку', Unloading='Место разгрузки',
               PaidTurnover='Учтены оплаченные продажи', PaidInput='Сырьё уже оплачено', ShortCrew='Недостаточно сотрудников')
SIGNALS = dict(Active='действующая заявка', Funded='обеспеченный спрос', PaidImport='оплаченный импорт',
               LocalSales='местные продажи', Unserved='нехватка предложения', OwnSales='собственные продажи',
               SavingsNotice='объявление о крупной покупке', Input='потребность в сырье', Import='импорт')
SIGNALS['None']='нет сигнала в этой оценке'
MONEY = dict(priceMinor='Цена', referenceImportMinor='Импорт по справочнику', exportMinor='Альтернатива экспорта',
             productionMinor='Оценка затрат производства', opportunityMinor='Альтернативные затраты',
             taxMinor='Налог', deliveryMinor='Доставка', capitalMinor='Необходимый капитал',
             unitMarginMinor='Оценка маржи единицы', estimateMinor='Оценка варианта', amountMinor='Сумма события')
INVEST = set('NewIndustry ExpandEnterprise UpgradeShop BuildShop BuyHandcart BuildProduction BuyMachine BuyTruck '
             'ModernizeWorkshop EquipWorkshop AcquireSite Upgrade UpgradeTruck UpgradeMachine'.split())


def coins(n):
    return ('−' if n < 0 else '')+str(abs(n)//100)+','+str(abs(n)%100).zfill(2)


def describe(row):
    d = row['data']
    reason, action, category = d['reason'], d['action'], d['category']
    first, last = row['firstTick'], row['lastTick']
    title = CATEGORIES.get(category, category)
    if action in INVEST and d['status'] == 'selected':
        title = CATEGORIES['investment']
    body = ACTIONS.get(action, action)
    if item := d.get('item'):
        body += ' · '+ITEMS.get(item, item)
    if d.get('units'):
        body += f" · {d['units']} шт."
    if 'priceMinor' in d:
        body += ' · '+coins(d['priceMinor'])+' мон. за шт.'
    parts = [body[0].upper()+body[1:]+'.' if body else title+'.']
    if reason in REASONS:
        parts.append(REASONS[reason]+'.')
    elif reason and category not in ('result','production'):
        parts.append('Код причины '+reason+'.')
    if category=='market' and 'demand' in d and action in ('Trial','StockShelf','StockAhead'):
        parts.append(f"Оценка доступного объёма — {d['demand']} шт.")
    if category == 'downtime':
        parts.append(f"Без продвижения {last-first+1} тиков.")
    elif row['repeats'] > 1:
        parts.append(f"Повторений с t{first} по t{last} — {row['repeats']}.")
    if priority := d.get('priority'):
        parts.append('Итоговый выбор — '+ACTIONS.get(priority, priority)+'.')
    calc = [label+' · '+coins(d[k])+' мон.' for k, label in MONEY.items() if k in d]
    for k, label in dict(duration='Длительность, тиков', confidence='Уверенность', demand='Оценка спроса',
                         plant='Предприятие', workshop='Цех', recipe='Рецепт', signal='Сигнал',
                         actual='Доступно', required='Необходимо', level='Уровень').items():
        if k in d:
            value = SIGNALS.get(d[k],d[k]) if k=='signal' else d[k]
            calc.append(f'{label} · {value}')
    if 'estimateMinor' in d and d.get('duration'):
        calc.append('Оценка за минуту · '+coins(round(d['estimateMinor']*60/d['duration']))+' мон.')
    if category == 'market':
        calc.append('Для рецепта показана маржа, для пробы — разница с альтернативой. Импортная цена справочная.')
    if d.get('link') == 'lastOutputSameItem':
        calc.append('Связь с последним выпуском этого товара у владельца. Точная партия продажи неизвестна.')
    details = d.get('details') or {}
    if d['status'] == 'focus':
        calc += [f"Окупаемость по прогнозу · {details['payback']} тиков",
                 'Прирост за 1000 тиков · '+coins(details['increment'])+' мон.']
    if b := details.get('business'):
        calc += ['Затраты плана · '+coins(b['cost'])+' мон.', 'Оценка полезности · '+str(b['benefit'])]
    for alt in details.get('alternatives') or ():
        calc.append('Рассмотрено · '+ACTIONS.get(alt['goal'], alt['goal'])+' · оценка '+str(alt['score']))
    return dict(title=title, status=STATUS.get(d['status'],d['status']), text=' '.join(parts),
                calculations=calc, time=f'{first//3600:02}:{first//60%60:02}:{first%60:02}')


def matches(row, q):
    if target := q.get('target'):
        return str(row['id']) == target
    if linked := q.get('linked'):
        return str(row['data'].get('related','')) == linked
    d = row['data']
    if row['lastTick'] < int(q.get('from') or 0) or row['firstTick'] > int(q.get('to') or 2**63):
        return False
    if q.get('category') == 'investment' and d['action'] in INVEST and d['status']=='selected':
        pass
    elif q.get('category') and q['category'] != d['category']:
        return False
    if any(q.get(k) and str(v) != q[k] for k,v in (('actor',row['actor']),('plant',d.get('plant')))):
        return False
    if q.get('item') and q['item'].casefold() not in (str(d.get('item','')).casefold(), ITEMS.get(d.get('item'),'').casefold()):
        return False
    if q.get('refused')=='true' and d['status'] not in ('declined','excluded'):
        return False
    if q.get('issues')=='true' and d['category'] not in ('problem','downtime','idle','recovery'):
        return False
    text = q.get('search','').strip().casefold()
    return not text or text in (json.dumps(row,ensure_ascii=False)+' '+str(describe(row))).casefold()


def page(views, q):
    prefix = views.attempt(q['id'],q['job'],q['attempt'])
    def path(name):
        try:
            return views.file(q['id'],prefix+'/'+name)
        except ValueError:
            return None

    descending = q.get('order') != 'asc'
    cursor = tuple(map(int,q['cursor'].split(','))) if q.get('cursor') else None
    if cursor and len(cursor)!=2:
        raise ValueError('Неверная граница страницы')
    actors = set()
    meta = {}
    if settings := path('resolved-settings.json'):
        info = json.loads(settings.read_bytes())
        meta = {k:info.get(k) for k in ('decisionJournal','movementModel','movementSpeedMultiplier','migration')}
        actors.update(int(a) for a in info.get('entrepreneurFlags',{}))
    source = path('decision-journal.jsonl')

    def read(file):
        if not file:
            return
        try:
            with file.open('rb') as f:
                size = file.stat().st_size
                while f.tell()<size:
                    line = f.readline(1<<20)
                    if not line.endswith(b'\n'):
                        break
                    yield json.loads(line)
        except FileNotFoundError:
            return

    def stream():
        # При закрытии серии запись недолго доступна и в открытом, и в основном файле.
        pending = {r['id']:r for r in read(path('decision-journal.open.jsonl'))}
        for row in read(source):
            pending.pop(row['id'],None)
            yield row
        yield from pending.values()

    def candidates():
        for row in stream():
            actors.add(row['actor'])
            key = row['firstTick'],row['id']
            if cursor and (key>=cursor if descending else key<=cursor):
                continue
            if matches(row,q):
                yield row

    take = heapq.nlargest if descending else heapq.nsmallest
    result = take(41,candidates(),key=lambda row:(row['firstTick'],row['id']))
    more = len(result)>40
    result = result[:40]
    return dict(records=[dict(row,**describe(row)) for row in result], actors=sorted(actors),
                categories=CATEGORIES, settings=meta, available=bool(source),
                next=f"{result[-1]['firstTick']},{result[-1]['id']}" if more else None)

"""Лента предпринимателя. Только зафиксированные наблюдения, без повторного запуска политики."""
import heapq
import json

CATEGORIES = dict(strategy='Локальная модель',city='Город · миграция',business='Управление бизнесом',market='Анализ рынка', investment='Инвестиции', specialization='Выбор специализации',
                  production='Производство', recipe='Выбор рецепта', labor='Наём', plan='План действий',
                  extraction='Собственная добыча', supply='Снабжение', sales='Продажа', wholesale='Оптовый договор',
                  assortment='Ассортимент и цены', automation='Автоматизация', idle='Ожидание',
                  problem='Проблема', recovery='Восстановление', downtime='Простой цеха',
                  constraint='Исключённый вариант', result='Результат')
STATUS = dict(measured='Измерение',changed='Пересмотр',candidate='Вариант',compared='Сравнение',declined='Отказ', excluded='Вариант исключён', matched='Совпадение с выбором',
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
ACTIONS = dict(Requested='запрос стратегии', Response='ответ модели', Selected='принят выбор',
               Submitted='отправлена команда',Execution='результат первой команды',Fallback='возврат к алгоритму',
               DeclineWholesale='отказ от предложения',Trial='пробная продажа', SelectRecipe='выбор рецепта', OpenShelf='открытие полки',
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
ACTIONS.update(OwnerTime='Занятость владельца', Assets='Состав бизнеса', Location='Выбор участка',
               Bottleneck='Ограничение выпуска', ExtraMachine='Дополнительная добыча',
               Collection='Сбор с двух машин', Sourcing='Выбор источника', PickupCost='Стоимость самовывоза',
               Tour='Движение грузовика', Diversify='Открытие нового направления', Vertical='Смежное производство')
REASONS.update(PreviousStock='Свободный остаток после смены рецепта можно предложить оптом',
               NoOrderAtArrival='К расчётному прибытию нет подходящего заказа на вывоз',
               V18PrefersHigherUtility='V18 выше оценивает собственный вариант',
               V19PrefersHigherUtility='V19 выше оценивает собственный вариант',
               V20PrefersHigherUtility='V20 выше оценивает собственный вариант')
REASONS.update(OwnerCapacity='Недостаточно времени владельца', Commitments='Остались обязательства',
               ExtractionRate='Добыча отстаёт от потребности', MineFull='Нет места для следующей партии',
               MissingRoute='Сырьё ожидает вывоза', SlowRoute='Вывоз отстаёт', HaulCapacity='Высокая загрузка транспорта',
               ExistingInvestment='Выгоднее вложиться в действующий бизнес', ContinueBusiness='Недостаточен прирост дохода',
               SalesHistory='Недостаточно истории оплаченных продаж', WeakSales='Спрос покрыт или не подтверждён',
               WorkingReserve='Не хватает оборотных средств', OtherStore='Сырьё на другом складе',
               InitialPlan='Первичная оценка', FundsOrAccess='Изменились бюджет или доступ',
               SourceOrCost='Изменились источник или цена', Window='Срез за период',
               SiteUnavailable='Участок выбыл из доступных', Feasible='Пройден предварительный отбор',
               CombinedSaving='Расчётная экономия рейса', ReleaseSource='Вывоз накопленного сырья',
               HigherCost='Доставка обходится дороже', Local='Предложение лавки', Departure='Выезд',
               Arrival='Прибытие', End='Завершение рейса', RecoverExisting='Сначала восстановить выпуск',
               ExistingCapacity='Сначала загрузить имеющиеся мощности',
               Monitor='Продолжаю наблюдение', OutputBlocked='Переполнен выход', WrongRecipe='Сырьё недоступно',
               ProductionLimit='Высокая загрузка цеха', CostChanged='Изменилась смета')
SIGNALS = dict(Active='действующая заявка', Funded='обеспеченный спрос', PaidImport='оплаченный импорт',
               LocalSales='местные продажи', Unserved='нехватка предложения', OwnSales='собственные продажи',
               SavingsNotice='объявление о крупной покупке', Input='потребность в сырье', Import='импорт')
SIGNALS['None']='нет сигнала в этой оценке'
MONEY = dict(priceMinor='Цена', referenceImportMinor='Импорт по справочнику', exportMinor='Альтернатива экспорта',
             productionMinor='Оценка затрат производства', opportunityMinor='Альтернативные затраты',
             taxMinor='Налог', deliveryMinor='Доставка', capitalMinor='Необходимый капитал',
             unitMarginMinor='Оценка маржи единицы', estimateMinor='Оценка варианта', amountMinor='Сумма события')
ACTIONS.update(EntryTransport='организация перевозок нового предприятия')
REASONS.update(MaintenanceDue='Есть непокрытая потребность в запчастях',
               ServiceCovered='Потребность в запчастях закрыта', NoOperatingPlan='Нет окупаемой схемы снабжения и сбыта',
               VehicleCapacity='Перевозчик не успеет выполнить все рейсы', DeliveryMargin='Перевозка съедает маржу')
ACTIONS.update(TechnologyReview='оценка технологической цепочки', Technology='развитие отрасли',
               OrderTerms='условия пополнения и продажи', BulkPrice='проверка оптовой скидки',
               VehicleChoice='выбор грузовика', Departure='срок отправления')
REASONS.update(NoComponentBid='Не наблюдал заявок на компонент', SellerFloor='Предложенная скидка невыгодна',
               ExistingInvestment='Другой проект даёт больший расчётный эффект',
               RecoverExisting='Сначала требуется восстановить действующее производство',
               EstimatedRecovery='Оценка вклада достигла стоимости запуска',
               MissingPlant='Предприятие больше недоступно', ReviewDelay='Истёк срок проверки первой продажи',
               BatchDue='Выгоднее дождаться окончания партии', ConsumptionRate='Учитываю будущий расход',
               Feasible='Расчёт допускает запуск', NoComponent='Нет доступной партии компонента')
ACTIONS.update(SupplySeries='пополнение запаса для серии', OwnerValue='ценность времени владельца', PaidPickup='вывоз оплаченной партии',
               Distribution='сравнение рейсов сбыта', ResumeFreight='возобновление доставки',
               ShopReturn='окупаемость новой полки', EntryReview='оценка новой отрасли',
               DecisionReview='сравнение действий')
REASONS.update(Driver='Доставку можно поручить водителю', Personal='Личный вывоз предпочтительнее',
               CoreSupply='Сначала требуется устойчивое снабжение', SingleBid='Разовая заявка',
               CapitalReserve='Не хватает капитала на запуск и запас', Hiring='Недостаточно работников')
ACTIONS.update(Migration='проверка миграции', PersonalTravel='выбор личного транспорта',
               ShopReview='оценка расширения лавки', Capacity='проверка производственной мощности',
               FollowUp='результат работы предприятия', HandcartParked='тележка припаркована',
               HandcartAttached='тележка присоединена', Relist='продажа товара из запаса лавки')
REASONS.update(Disabled='Миграция отключена', Growth='Условия притока выполнены',
               PopulationCap='Достигнут предел населения', BelowEmployment='Занятость ниже порога',
               Food='Покрытие потребности в еде ниже порога', Treasury='Нет свободных средств казны',
               Crisis='Длительный кризис допускает отъезд свободных жителей',
               ShortCrisis='Краткий спад ещё не вызывает отток', Fraction='Изменение пока меньше одного жителя',
               Welfare='Сглаженная оценка не даёт притока', NoFreeResidents='Нет свободных жителей для отъезда',
               Handcart='Иду с тележкой', Drive='По расчёту выгоднее ехать самому', Walk='Иду пешком',
               WalkFaster='Пешком быстрее с учётом пересадки', Listed='Товар уже выставлен',
               Rotate='Сначала можно сменить ассортимент', FreeSlot='Свободная позиция уже есть',
               NoRepeat='Нет повторного подтверждения спроса', MaxLevel='Достигнут последний уровень',
               ProductionReserve='Запас нужен самому предприятию', StoredGoods='Остаток хранится в лавке',
               WorkingReserve='Недостаточно свободного оборотного капитала',
               SupplyFirst='Сначала нужно наладить снабжение', SellFirst='Сначала нужно освободить выходной склад',
               Parallel='Новая линия позволит сохранить сбыт другого продукта',
               ReuseCapacity='Рассматриваю уже купленную мощность', NoOutput='Выпуска пока нет',
               NoReceipt='В наблюдаемом окне нет оплаченных продаж товара', Dormant='Нет новых партий в окне',
               InternalChain='Другое действующее производство использует этот вид сырья',
               Commissioning='Недостаточное время наблюдения после запуска')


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
    if category=='strategy':
        event=(d.get('details') or {}).get('details') or {}
        choice=event.get('choice') or {}
        body+=' · '+str(event.get('decisionId',''))+' · '+str(choice.get('reasonSummary') or
            REASONS.get(event.get('reason'),event.get('reason')) or event.get('goal') or (event.get('result') or {}).get('status') or '')
    if item := d.get('item'):
        body += ' · '+ITEMS.get(item, item)
    if d.get('units'):
        body += f" · {d['units']} шт."
    if 'priceMinor' in d:
        body += ' · '+coins(d['priceMinor'])+' мон. за шт.'
    parts = [body[0].upper()+body[1:]+'.' if body else title+'.']
    if category=='strategy' and reason:
        parts.append('Модель '+reason+'.')
    elif reason in REASONS:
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
    if category=='city' and action=='Migration':
        x = details
        parts.append(f"Было {x['before']} жителей, изменение {x['change']:+}, предел {x['maximum']}. "
                     f"Оценка {x['score']}, сглаженная {x['smoothed']}, ставка {x['rate']} ‰ за 1000 тиков.")
        calc.append(f"Занятость {x['employment']} · покупательная способность {x['purchasing']} · "
                    f"еда {x['food']} · прочие товары {x['other']} · бюджет {x['fiscal']} · дороги и службы {x['roads']}")
    if category=='business':
        business_details(action,details,parts,calc)
    if d['status'] == 'focus' and 'payback' in details and 'increment' in details:
        calc += [f"Окупаемость по прогнозу · {details['payback']} тиков",
                 'Прирост за 1000 тиков · '+coins(details['increment'])+' мон.']
    if b := details.get('business'):
        calc += ['Затраты плана · '+coins(b['cost'])+' мон.', 'Оценка полезности · '+str(b['benefit'])]
    for alt in details.get('alternatives') or ():
        calc.append('Рассмотрено · '+ACTIONS.get(alt['goal'], alt['goal'])+' · оценка '+str(alt['score']))
    return dict(title=title, status=STATUS.get(d['status'],d['status']), text=' '.join(parts),
                calculations=calc, time=f'{first//3600:02}:{first//60%60:02}:{first%60:02}')


def business_details(action, x, parts, calc):
    if action=='OrderTerms':
        if (target:=x.get('target')):
            parts.append(f"Цель до тика {target['until']} — сырьё на {target['batches']} циклов. "
                         f"Порог пополнения — {target['reorder']} циклов.")
            calc.append(f"Рецепт {target['recipe']} · текущая оценка потребности {x['need']}")
        else:
            sale=x.get('wholesale')
            if sale:
                parts.append(f"Предлагаю {x['quantity']} шт. по {coins(x['unitPriceMinor'])} мон. "
                             f"Минимум {sale['minimum']} шт., срок {sale['duration']} тиков.")
                if sale.get('buyer'):
                    calc.append(f"Предложение для покупателя №{sale['buyer']}")
            else:
                parts.append(f"Заявляю потребность в {x['quantity']} шт. по цене до "
                             f"{coins(x['maximumPriceMinor'])} мон.")
            calc.append(f"Оценка потребности {x['need']} · доступно {x['available']}")
    elif action=='BulkPrice':
        parts.append(f"Для партии {x['q']} шт. нижняя граница {coins(x['floor'])} мон. "
                     f"Покупатель предлагает до {coins(x['ceiling'])} мон.")
        calc.append(f"Исходная цена {coins(x['reference'])} · возможная экономия {coins(x['saving'])} мон.")
    elif action=='VehicleChoice':
        parts.append(f"Модель {x['model']} стоит {coins(x['cost'])} мон. "
                     f"Ожидаемый эффект до покупки за {x['horizon']} тиков — {coins(x['forecast'])} мон.")
    elif action=='Departure':
        parts.append('Жду готовности следующей партии.' if x['selected']=='P3' else
                     'Выбираю срочное пополнение с учётом риска остановки.')
        calc.append(f"Источников {x['sources']} · время владельца {x['ownerTicks']} тиков · "
                    f"ожидаемый результат {coins(x['flow'])} против {coins(x['alternative'])} мон.")
    elif action in ('TechnologyReview','Technology'):
        t=x.get('candidate') or x['project']
        parts.append(f"Вход в отрасль потребует {coins(t['capital'])} мон. и резерва {coins(t['reserve'])} мон. "
                     f"Расчёт до первой поставки — {t['ready']} тиков.")
        calc.append(f"Оценка продажи {t['quantity']} шт. по {coins(t['price'])} мон. · "
                    f"расходы партии {coins(t['cost'])} мон.")
        if t['profit']>0:
            calc.append(f"Оценка окупаемости {t['payback']} тиков при горизонте {t['horizon']}")
        if action=='TechnologyReview':
            calc.append(f"Доступно {coins(x['capitalAvailable'])} мон. · свободно {x['free']} тиков на тысячу · "
                        f"рейсы {x['travel']} тиков · ожидание импорта {x.get('wait',0)} тиков")
        elif 'observedGross' in x:
            parts.append(f"Получено {coins(x['observedGross'])} мон. за {t['sold']} шт.")
        else:
            calc.append(f"Следующая ступень {x['level']} · рецепт {x['recipe']}")
    elif action=='OwnerValue':
        parts.append(f"За {x['samples']} полных окон занятость составила {x['busy']}%. "
                     f"Личных вмешательств {x['tasks']}, срочных задач {x['urgent']}.")
        calc.append(f"Оценка минуты {coins(x['perMinute'])} мон. · база расчёта {coins(x['net'])} мон./мин")
    elif action in ('PaidPickup','Distribution'):
        parts.append(f"Объём груза {x['volume']}. Личный рейс займёт {x['ownerTicks']} тиков.")
        calc.append(f"Время владельца {coins(x['ownerMinor'])} мон.")
        cost=x.get('expenseWithDelay',x.get('expense'))
        if cost is not None:
            calc.append(f"Расходы и потери по рейсу {coins(cost)} мон. · машина №{x['vehicle']}")
    elif action=='ShopReturn':
        calc.append(f"Будущая партия {x['futureBatch']} шт. · эффект после риска и вложений {coins(x['net'])} мон.")
        if x.get('payback') is not None:
            calc.append(f"Окупаемость {x['payback']} тиков при горизонте {x['horizon']}")
    elif action=='EntryTransport':
        p=x['plan']
        mode={'Owner':'Личные рейсы','Supply':'Снабженец','Both':'Снабженец и доставка на полку',
              'sputnik_mini':'Спутник Мини','sputnik20':'Спутник 20'}.get(p['mode'],p['mode'])
        parts.append(f"{mode}. Разовый запуск займёт {p['setup']} тиков. "
                     f"На каждую тысячу тиков потребуется {p['owner']} из {x['free']} свободных тиков владельца.")
        calc.append(f"Вложения {coins(p['capital'])} мон. · резерв {coins(p['working'])} мон. · "
                    f"работников доставки {p['crew']} · рейсы {p['duration']} тиков")
        calc.append(f"Материалы {coins(x['raw'])} мон. · зарплата перевозчиков {coins(p['payroll'])} мон. · "
                    f"износ и дороги {coins(p['running'])} мон. · прогноз остатка {coins(p['net'])} мон.")
    elif action=='EntryReview':
        parts.append(f"Рецепт {x['recipe']}. Спрос {x['demand']}, возможно партий {x['batches']}.")
        if 'payback' in x:
            # При выборе записывается план BusinessCase, при отказе — конкретные ограничения.
            parts.append(f"Прогноз запуска через {x['ready']} тиков, окупаемости через {x['payback']}.")
            calc.append(f"Ввод {coins(x['cost'])} мон. · резерв {coins(x['reserve'])} мон. · "
                        f"прирост за 1 000 тиков {coins(x['increment'])} мон.")
        else:
            parts.append(f"Нужно работников {x['staff']}, свободно в городе {x['workers']}.")
            calc.append(f"Ввод {coins(x['capital'])} мон. · оборотный запас {coins(x['working'])} мон. · "
                        f"маржа партии {coins(x['margin'])} мон. · время владельца {coins(x['ownerMinor'])} мон.")
    elif action=='DecisionReview':
        parts.append('Первым указан выбранный вариант. Оценки полезности служат для сравнения действий.')
        calc.append(f"Доступно {coins(x['cash'])} мон. · резерв {coins(x['reserve'])} мон.")
        for alt in x['alternatives']:
            calc.append(f"{ACTIONS.get(alt['goal'],alt['goal'])} · {alt['duration']} тиков · риск {alt['riskPercent']}%")
    elif action=='ShopReview':
        parts.append(f"В лавке №{x['shop']} занято {x['occupied']} из {x['slots']} позиций. "
                     f"Запас {x['stock']}, свободно {x['free']}. Оценка спроса {x['demand']}, периодов {x['periods']}.")
        if not x['currentRecipe']:
            parts.append('Этот товар сейчас не выпускаю.')
        calc.append(f"Расширение {coins(x['cost'])} мон. · свободно {coins(x['funds'])} мон. · "
                    f"ожидаемый эффект {coins(x['gain'])} мон. до риска {x['risk']}% · путь {x['travel']} тиков")
    elif action=='PersonalTravel':
        parts.append(f"Цель — {ACTIONS.get(x['goal'],x['goal'])}. Груз занимает {x['volume']} из {x['capacity']}.")
        calc.append(f"Пешком {x['walk']} тиков · машин на заданиях {x['delegated']}")
        if 'car' in x:
            calc.append(f"Лучший вариант с автомобилем {x['car']} тиков")
    elif action in ('Capacity','FollowUp'):
        h=x.get('history') or {}
        if h.get('samples'):
            calc.append(f"Из {h['samples']} наблюдений работа шла в {h['running']}, не хватало сырья в {h['starved']}, "
                        f"выход был заполнен в {h['full']}.")
        if action=='Capacity':
            parts.append(f"Оценка спроса {x['demand']}, учтённая мощность {x['capacity']} ед. за 1000 тиков.")
            calc.append(f"Возможная потеря маржи при переключении {coins(x['lost'])} мон.")
        else:
            parts.append(f"Завершено партий {x['completedBatches']}. Продано товара в окне {x['paid']}, остаток {x['held']}.")
    elif action=='Location':
        if x.get('choices'):
            parts.append(f"Из {x['available']} участков подробно сравнил {x['detailed']}. "
                         f"Выбрал №{x['choices'][0]['plot']}.")
            for c in x['choices']:
                inputs=', '.join(ITEMS.get(s['item'],s['item'])+f" ({s['position']['x']}, {s['position']['z']})"
                                 for s in c['sources'])
                calc.append(f"№{c['plot']} · {inputs} · вручную {c['manualTicks']} тиков, "
                            f"частично {c['mixedTicks']}, с транспортом {c['freightTicks']}. "
                            f"Оценка {coins(c['scoreMinor'])} мон.")
        elif 'selected' in x:
            parts.append(f"Перешёл с участка №{x['previous']} на №{x['selected']}.")
            if 'deltaMinor' in x:
                calc.append('Изменение ожидаемых расходов · '+coins(x['deltaMinor'])+' мон.')
    if x.get('exposure'):
        parts.append(f"За {x['exposure']} тиков провёл в пути {100*x['travel']/x['exposure']:.1f}% времени. "
                     f"На 1000 тиков потребуется ещё {x['attendance']}, доступно {x['spare']}.")
        calc.append('Прирост с учётом конкуренции до затрат на ввод · '+coins(x['net'])+' мон.')
    if action=='OwnerTime':
        parts.append(f"За {x['ticks']} тиков в дороге {x['travel']}, доступно {x['available']}, "
                     f"ожидание или блокировка {x['blocked']}.")
    if action=='Assets':
        parts.append(f"Предприятий {len(x['lines'])}, машин для добычи {len(x['mines'])}, "
                     f"назначенных грузовиков {x['trucks']}.")
    if action=='Bottleneck':
        parts.append(f"На входе {x['stock']} шт., у машин {x['remote']} из {x['capacity']}.")
        if x['cycles']:
            calc.append(f"Циклов {x['cycles']}, среднее заполнение по доставке {x['fillPercent']}%.")
    if action=='ExtraMachine':
        parts.append(f"Оценка прироста за горизонт планирования — {x['extraBatches']} партий.")
        calc.append(f"Ввод за {x['ready']} тиков, вложения {coins(x['priceMinor'])} мон.")
    if action=='Collection':
        parts.append(f"Оцениваю {x['quantity']} шт. из {x['capacity']}. "
                     f"Вместе {x['combinedTicks']} тиков, раздельно {x['directTicks']}.")
    if action=='Tour':
        parts.append(f"Маршрут №{x['route']}, машина №{x['vehicle']}, остановка {x['stop']}. "
                     f"Объём груза {x['occupied']} из {x['capacity']}.")
    if action=='Sourcing':
        for k, label in [('local','Лавка'),('import','Столица')]:
            if q:=x.get(k):
                calc.append(f"{label} · {q['units']} шт. за {coins(q['price']*q['units'])} мон. "
                            f"с получением за {q['ticks']} тиков.")
    if action=='PickupCost':
        calc.append(f"С получением за {x['ticks']} тиков · {coins(x['landedMinor'])} мон. за шт.")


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

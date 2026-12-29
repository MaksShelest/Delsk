/* Конструктор обычных миров. Состояние хранится независимо от открытой панели. */
'use strict';
window.designLab=(()=>{
 $('city-back').onclick=()=>{$('city-form').hidden=true;document.querySelector('[data-city-form]').focus();};
 const names={Disabled:'Отключён',Recovery:'Для восстановления',Always:'Постоянно',
  glass_box:'Коробки из стекла',plastic_box:'Коробки из пластика',steel:'Сталь',wire:'Проволока',copper:'Медь',motor:'Двигатель',plank:'Доски',gravel:'Щебень',cheese:'Сыр',coke:'Кокс',flour:'Мука',metallurgy:'Металлургия',machinery:'Машиностроение',chemical:'Химический завод',electronics:'Электроника',coal:'Уголь',oil:'Нефть',quartz:'Кварц',bauxite:'Бокситы',
  box:'Коробка',spare:'Запчасти',chip:'Микросхема',prochip:'Промышленная микросхема',drive:'Высокоточный привод',make_prochip:'Выпуск промышленных микросхем',assemble_drive:'Сборка высокоточных приводов',board:'Плата',controller:'Блок управления',aluminum:'Алюминий',plastic:'Пластик',lubricant:'Масло','reference-v1':'Эталон · v1','Medium+LLM':'Medium + LLM',custom:'Пользовательский',
  economic:'По окупаемости',DevelopEnterprise:'Расширить предприятие',BuyStrategicEquipment:'Механизировать добычу',
  BuyStrategicTransport:'Купить транспорт',woodworking:'Деревообработка',food:'Пища',materials:'Стройматериалы',dairy:'Молочная отрасль',
  saw_planks:'Распиловка досок',extract_forest:'Лесозаготовительная техника',extract_mine:'Горная техника',extract_field:'Полевая техника',extract_dairy:'Молочная техника',
  wood:'Древесина',stone:'Камень',grain:'Зерно',milk:'Молоко',beet:'Свёкла',sand:'Песок',iron_ore:'Железная руда',copper_ore:'Медная руда',
  'continuous-production-v1':'Непрерывное производство','demand-liquidity-v2':'Спрос и ликвидность','strategic-medium-v1':'Стратегия E3',
  Dirt:'Грунтовая',OldRoad:'Старая дорога',Improved:'Улучшенная',Highway:'Шоссе',true:'Да',false:'Нет'};
 const titles={
  maximumPopulation:'Мест жилья на участника',contracts:'Доступность подряда',recoveryMinor:'Порог восстановления, сотых',
  shiftTicks:'Длительность смены, тиков',shiftNetMinor:'Чистая оплата смены, сотых',payFactor:'Оплата жителей, % базовой ставки',
  dynamicEmployment:'Переходы с удалённой работы',remoteRefillTicks:'Пополнение внешних мест, тиков',
  migration:'Изменение населения',smoothingTicks:'Окно благополучия, тиков',crisisTicks:'Порог долгого кризиса, тиков',
  minimumEmployment:'Занятость для роста, %',minimumSupply:'Покрытие питания для роста, %',
  durableWait:'Ожидание крупной покупки, тиков',localTicks:'Срок местной поставки, тиков',
  socialShare:'Компенсация учреждениям, %',technicalShare:'Компенсация коммунальным службам, %',
  localPercent:'Предел местной цены, % базы',importLimit:'Предел импортной цены, % базы',
  infrastructureWeight:'Рост на этап дороги, базисных пунктов',welfareWeight:'Вес обеспеченности, %',
  budgetMinor:'Бюджет экспорта, сотых монеты',populationWeight:'Вес населения в лимите, %',
  referenceOwners:'Базовое число предпринимателей',kits:'Комплект автоматизации',
  durableBudgetMinor:'Лимит на 200 жителей, сотых',durablePeriod:'Период крупных покупок, тиков',
  primaryShare:'Начальная доля бюджета, %',unitsPerHundred:'Единиц на 100 жителей',interval:'Период, сотен тиков',
  officePercent:'Администрация, %',
  utilityPercent:'Коммунальные службы, %',
  socialPercent:'Образование и медицина, %',
  officeRate:'Администрация, сотых за 100 тиков',
  utilityRate:'Коммунальные службы, сотых за 100 тиков',
  socialRate:'Образование и медицина, сотых за 100 тиков',
  remotePercent:'Удалённые работники, %',
  remoteRate:'Оплата из столицы, сотых за 100 тиков',
  bread:'Хлеб, %',
  dairy:'Молочные продукты, %',
  pastry:'Выпечка, %',
  furniture:'Мебель, %',
  electronics:'Бытовая электроника, %',
  foodCarry:'Перенос бюджета еды, периодов',
  durableCarry:'Накопление на крупные покупки, периодов',
  renewalTicks:'Срок замены покупки, тики',
  aidPerThousand:'Предел субсидии на 114 жителей за 1000 тиков, сотые',
  reserveMinor:'Неснижаемый резерв',
  cityPurchases:'Заказы из налогов прошлого периода, %',
  foodOrders:'Доля питания, %',
  materialOrders:'Доля материалов, %',
  equipmentOrders:'Доля оснащения, %',
  businessTax:'Налог B2B, %',staples:'Основное питание, тиков',fresh:'Свежие продукты, тиков',
  household:'Бытовые товары, тиков',building:'Стройматериалы, тиков',durable:'Долговечные товары, тиков',
  enterpriseTax:'Налог на выручку, %',incomeTax:'Налог на заработок, %',substitution:'Предел замещения, %',
  householdPeriod:'Интервал бытовых покупок, периодов',repairPeriod:'Интервал ремонта, периодов',otherPeriod:'Интервал прочих покупок, периодов',
  salesTax:'Налог с продаж, %',
  plantUse:'Расход завода, % нормы',
  vehicleUse:'Расход автомобиля, % нормы',
  mineUse:'Расход добывающей техники, % нормы',
  truckDistance:'Пробег на комплект, клетки',
  machineTicks:'Работа на комплект, тики',
  warningTicks:'Предупреждение до износа, тики',
  wearTicks:'До полного износа под нагрузкой, тики',
  repairTicks:'На полное восстановление, тики',
  packaging:'Упаковка со II уровня',
  pilotFactories:'Подготовленный старт с тремя заводами на карте v3',
  rawBuy:'Сырьё · экспорт от базы, %',
  rawSell:'Сырьё · импорт от базы, %',
  buildingBuy:'Стройматериалы · экспорт от базы, %',
  buildingSell:'Стройматериалы · импорт от базы, %',
  foodBuy:'Продукты · экспорт от базы, %',
  foodSell:'Продукты · импорт от базы, %',
  metalBuy:'Металлы · экспорт от базы, %',
  metalSell:'Металлы · импорт от базы, %',
  partsBuy:'Компоненты · экспорт от базы, %',
  partsSell:'Компоненты · импорт от базы, %',
  techBuy:'Технологии · экспорт от базы, %',
  techSell:'Технологии · импорт от базы, %',
  shopPaybackTicks:'Предел окупаемости лавочки, тики',
  logisticsPercent:'Оценка перевозки от стоимости, %',
  mainRoadSurface:'Покрытие магистрали',ticks:'Продолжительность работ',cityPlanning:'Планирование городской экономики',
  wagePercent:'Доля зарплат на покупки, %',dynamicShare:'Доля по доходу на жителя',aidPercent:'Доля свободной казны, %',
  reserveLimit:'Максимум порций в резерве',targetedAid:'Адресная помощь',pricePercent:'Цена для жителей, % от базовой',
  peoplePerPortion:'Жителей на порцию',dairyPercent:'Доля молочных продуктов, %',aidPricePercent:'Цена помощи, % от базовой',
  targetBatches:'Целевой запас в партиях',reviewTicks:'Период пересмотра',safetyBatches:'Страховой запас в партиях',
  dispatchLoadPercent:'Заполнение для отправки, %',localOrders:'Местные заявки на пополнение',
  enabled:'Изменение условий импорта',shortagePeriods:'Периодов дефицита',cyclePeriods:'Длина цикла поставок',
  priceSwingPercent:'Изменение цены, %',volumeSwingPercent:'Изменение объёма, %',spreadPercent:'Размер надбавки, %',
  retentionTicks:'Удержание без оплаты',attritionTicks:'Срок усиленного оттока',migrationEmploymentPercent:'Порог занятости для роста, %',
  useCalendarGrowth:'Рост населения по календарю',investmentHorizonTicks:'Горизонт вложений, тики',strategicHorizonTicks:'Горизонт вложений стратегии E3, тики',
  industry:'Стартовая отрасль',npcCount:'Число NPC',industrialPlanning:'Планирование снабжения 1.2',useLegacyInvestment:'Выбор инвестиций 1.1',
  cartEnabled:'Продажа ручных тележек',cartPriceMinor:'Цена тележки',cartCapacity:'Общая вместимость с тележкой',
  startBatches:'Партии сырья при вводе',replenish:'Упреждающее снабжение',mechanization:'Автоматизация добычи и рейсов',invest:'Инвестиции в механизацию и расширение',
  startingCashMinor:'Начальный капитал',population:'Население на участника',personalInventoryCapacity:'Вместимость рюкзака',harvestTicksPerUnit:'Ручная добыча, тиков на единицу',
  stepTicks:'Шаг рынка труда',salaryChangeDelayTicks:'Задержка смены ставки',mobilityNumerator:'Найм и уход · числитель',mobilityDenominator:'Найм и уход · знаменатель',
  growthPeriodTicks:'Период роста',growthPerPeriod:'Прирост населения',playerWageStepMinor:'Шаг ставки',wageAttractionExponent:'Сила влияния зарплаты',
  basePriceMinor:'Базовая цена',purchasePriceMinor:'Цена участка',leasePriceMinor:'Аренда',leaseTicks:'Срок аренды',package:'Объём поставки',refreshTicks:'Период пополнения',
  unitVolume:'Объём единицы груза',capacity:'Предел запаса',regenerationQuantity:'Восстановление за период',regenerationTicks:'Период восстановления',
  requiredStaff:'Работники при полной загрузке',unitPriceMinor:'Цена единицы',cyclePercent:'Длительность партии, % (100, 125, 150)',baseFullStaffTicks:'Цикл до применения коэффициента',fullStaffTicks:'Цикл при полном штате',outputQuantity:'Выпуск за цикл',energyPerBatchMinor:'Энергия на партию',minimumStaff:'Минимум работников',
  quantity:'Количество',plotPriceMinor:'Цена клетки · 6 клеток в участке',shopSitePriceMinor:'Торговый участок',landReservationTicks:'Бронь земли',priceMinor:'Цена',
  constructionTicks:'Длительность стройки',inputCapacity:'Вместимость приёмки',outputCapacity:'Вместимость выпуска',wageMinor:'Ставка',cycleQuantity:'Добыча за цикл',
  cycleTicks:'Длительность цикла',storageCapacity:'Вместимость техники',minimumCrew:'Минимальный экипаж',crewCapacity:'Мест в экипаже',ticks:'Длительность',
  xpPerUnit:'XP на единицу',xp:'Порог расширения, XP',starterExpansionXp:'Особый порог XP (0 — общий)',capacityVolume:'Вместимость',speed:'Скорость',handlingMax:'Предел погрузки',
  supplyTicks:'Поставка',minimumStockTicks:'Минимальный срок в продаже',purchaseWindowTicks:'Окно покупки',personalVolumePerTick:'Личная погрузка за тик',
  workerVolumePerTick:'Погрузка работника за тик',reservationFeeBasisPoints:'Сбор за бронь',serviceMinorPerFullTick:'Обслуживание цеха за тик',
  responseTicks:'Срок ответа',minimumFeeMinor:'Минимум за услугу',fixedFeeMinor:'Фиксированная плата',blockFeeMinor:'Стоимость блока',volumeBlock:'Блок объёма',
  distanceBlock:'Блок расстояния',costMarkupBasisPoints:'Коэффициент стоимости',driverWageMinor:'Ставка водителя',invoicePeriod:'Период счёта, тики',
  graceTicks:'Льготный срок',penaltyPeriod:'Период штрафа, тики',penaltyBasisPoints:'Штраф',cityShareBasisPoints:'Доля города',lightIncrementMinor:'Сбор за проезд',
  periodTicks:'Период спроса',bootstrapBaseBudgetMinor:'Стартовый бюджет',demandNumerator:'Спрос · числитель',demandDenominator:'Спрос · знаменатель',
  orderTtlTicks:'Срок заказа',priceScaleBasisPoints:'Масштаб цены',starterOrderQuantity:'Стартовый заказ',productionBudgetPercent:'Бюджет на выпуск, %',
  maximumBudgetMultiplier:'Предел бюджета, ×',auctionRoundTicks:'Длительность раунда',auctionRounds:'Раунды',minimumRaiseMinor:'Шаг торгов',pickupTtlTicks:'Срок получения',
  pickupFineBasisPoints:'Штраф за невывоз',contractTtlTicks:'Срок договора',fineBasisPoints:'Неустойка',offerTtlTicks:'Срок предложения'};
 const ranges={startBatches:[1,3],population:[1,60],wageAttractionExponent:[1,5],productionBudgetPercent:[0,100],starterOrderQuantity:[1,10],maximumBudgetMultiplier:[1,10],
  demandNumerator:[1,100],demandDenominator:[1,100],priceScaleBasisPoints:[1000,30000],costMarkupBasisPoints:[10000,100000],handlingMax:[10,100],
  speed:[1,60],capacityVolume:[1,100000],minimumStaff:[1,5],starterExpansionXp:[0,600],serviceMinorPerFullTick:[0,10000],playerWageStepMinor:[1,10000],
  retentionTicks:[0,1000000],migrationEmploymentPercent:[1,100],growthPerPeriod:[0,1000000],
  purchaseWindowTicks:[1,100],responseTicks:[1,1000],invoicePeriod:[1,100000],supplyTicks:[1,100000],lightIncrementMinor:[1,100000]};
 const goals=['economic','BuyStrategicEquipment','BuyStrategicTransport','DevelopEnterprise'];
 const groups=['Специализация и ресурсы','Производство и снабжение','Финансовая стратегия','Строительство и развитие','Механизация и транспорт','Найм и зарплаты','Торговля и переговоры','Политика','Планирование и ИИ'];
 const npcFields=[
  [0,'industry','Стартовая отрасль',[''],''],[0,'preferredInput','Предпочитаемое сырьё',['','wood','stone','grain','milk','beet','sand','iron_ore','copper_ore'],''],
  [1,'productionWeight','Производство'],[1,'batchQuantity','Размер партии',[1,1000]],[1,'reference.stableBatches','Партий до инвестиций',[0,10000],1],
  [2,'cashReserveMinor','Резерв',[0,1e9]],[2,'cashWeight','Денежный доход'],[2,'savingWeight','Накопление капитала'],
  [2,'reference.initialCapitalMinor','Капитал до первой стройки',[0,1e9],0],[2,'reference.investmentCapitalMinor','Капитал до инвестиций',[0,1e9],0],
  [3,'reference.target','Цель инвестиций',goals,'economic'],[3,'reference.maximumLevel','Предельный уровень',[1,5],5],[3,'reference.furtherBusiness','Открывать новые предприятия',null,true],
  [3,'constructionWeight','Строительство'],[3,'upgradeWeight','Улучшение предприятия'],[3,'expansionWeight','Общий вес развития'],
  [4,'equipmentWeight','Покупка добывающей техники'],[4,'transportWeight','Покупка транспорта'],[4,'logisticsEnabled','Логистика'],
  [5,'baseWageMinor','Целевая ставка',[1,10000]],[5,'maximumWageMinor','Предел ставки',[1,10000]],[5,'wageRaiseMinor','Прибавка',[0,10000]],[5,'wageReviewTicks','Пересмотр ставки',[20,1000000]],
  [6,'tradeEnabled','Торговля'],[6,'futureContractsEnabled','Будущие поставки'],[6,'negotiationsEnabled','Переговоры',null,true],[6,'marketLotQuantity','Объём лота',[1,1000]],
  [6,'maximumBuyPriceBasisPoints','Предел покупки',[1000,30000]],[6,'sellPriceBasisPoints','Цена продажи',[1000,30000]],
  [7,'politicsEnabled','Участие в политике'],[7,'politicalBudgetMinor','Бюджет',[0,1e9],5000],[7,'supportPricePerVoteMinor','Цена голоса',[1,1e6]],[7,'politicalHorizonTicks','Горизонт выборов',[10,1e6]],
  [7,'ownVictoryWeight','Собственная победа'],[7,'humanDefeatWeight','Проигрыш человека'],
  [8,'decisionIntervalTicks','Интервал решений',[1,100]],[8,'blockedRetryTicks','Пауза после отказа',[1,1e6]],[8,'difficulty','Алгоритм',['Easy','Medium','Hard'],'Medium'],
  [8,'productionPolicy','Производственная политика',['','continuous-production-v1','demand-liquidity-v2','strategic-medium-v1'],''],
  [8,'planning.maxCandidates','Число кандидатов',[2,32],12],[8,'planning.depth','Глубина поиска',[1,3],2],[8,'planning.horizonTicks','Горизонт поиска',[20,600],120],
  [8,'planning.maxEvaluations','Бюджет оценок',[2,96],32],[8,'planning.capitalOpportunityBasisPoints','Цена капитала',[0,10000],1000]];
 let actors=[],balance={},balanceName='',explicitDesign=false,axes=[],selected=0,schema=null,loaded='',opened=false;
 const panels=new Map();
 function panel(k){
  const key=k==='actor'?'npc'+selected:k;
  if(!panels.has(key))panels.set(key,{open:new Set(),pages:new Map(),search:new Map(),hidden:new Set()});
  return panels.get(key);
 }
 for(const id of ['expand-city','fold-city'])bind(id,()=>{
  document.querySelectorAll('#city-form .design-group').forEach(d=>d.open=id==='expand-city');
 });
 const help={
  'city-model-profile':'Подставляет сохранённые адрес, ID и тайм-аут. Ручная правка отвязывает копию.',
  'city-provider':'Выберите протокол сервера. От него зависят адрес списка и формат запроса.',
  'city-endpoint':'Только локальный сервер, без пути и ключей. Пустое поле использует стандартный порт провайдера.',
  'city-model':'Точный ID из списка или вручную. Смена модели меняет условия сравнения.',
  'city-model-timing':'Синхронно мир ждёт ответа на границе решения. Консультант отвечает параллельно, совет может устареть.',
  'city-model-timeout':'Секунды на один запрос. Короткий срок повышает риск замены решения.',
  'city-fallback':'Продолжение отмечает замены в отчёте. Для строгого опыта выберите остановку.',
  'city-seed':'Задаёт последовательность случайных событий мира. Для парного сравнения повторите те же числа.',
  'city-seed-count':'Добавляет соседние значения seed. Больше значений помогает оценить разброс.',
  'city-repeats':'Повторяет каждую комбинацию с тем же seed. Ответы живой модели могут различаться.',
  'rs-memoryMiB':'Общий запас для одновременно работающих миров, включая пики записи и экспорта. Указывается в МиБ.',
  'rs-worlds':'Максимум независимых миров, работающих одновременно. Для одного прогона достаточно одного.',
  'rs-workers':'Включая основной поток. Для проверок длинной истории доступны 1, 2 или 4 работника. Предел 3 даёт 2.',
  'rs-cpu':'Общий бюджет работников миров и резерв для собственных серверов нейросетей.',
  'single-changes':'Меняет один фактор относительно первого значения. Иначе проверяются все сочетания.',
  'limit-enabled':'Выключено — прогон идёт до цели в тиках. Срок ответа нейросети задаётся отдельно.',
  'city-limit':'Лимит активного времени одной попытки. Включает ожидание модели и сохранение. Подтверждённая ручная пауза исключается.',
  'city-inspection-interval':'Шаг точек просмотра в тиках. Меньший шаг занимает больше места.',
  'city-recovery-interval':'Как часто сохранять мир для продолжения. Частая запись замедляет опыт.',
  'city-recording':'Подробные кадры увеличивают объём файлов и время записи.',
  'city-measurement':'Срез на заданном тике позволяет сопоставить прогоны одинаковой длины.',
  'city-management':'Гибрид передаёт часть решений модели. Алгоритмический режим не требует сервера.',
  'city-profile':'Выбирает базовые ставки, цены и рецепты до индивидуальных изменений.',
  'city-human':'Определяет, принимает ли первый участник экономические решения.',
  'city-difficulty':'Задаёт общую стратегию NPC до индивидуальной настройки.',
  'city-npcs':'Добавляет конкурентов за ресурсы и рабочую силу. Состав влияет на стоимость тика.',
  'city-industry':'Задаёт специализацию старта и доступные производственные цепочки.',
  'city-map':'Размеры, ресурсы и расстояния влияют на затраты времени в пути.',
  'city-trace':'Записывает варианты выбора NPC за указанный диапазон. Требует дополнительного места.',
  'city-continue':'После победы открывается песочница. Сравнивайте её отдельно.',
  'city-auto':'Без автоматического голоса мир может остановиться на выборах.',
  'city-candidate':'Кому отдавать голос при отсутствии обязательной договорённости.',
  'city-ticks':'Горизонт мира в тиках. Больше тиков требует больше времени и места на диске.'
 };
 function hint(text){
  return '<span class="hint" tabindex="0" role="note" aria-label="'+esc(text)+'">?<span>'+esc(text)+'</span></span>';
 }
 for(const [id,text] of Object.entries(help)){
  const el=$(id);if(!el)continue;
  el.insertAdjacentHTML('beforebegin',hint(text));
 }
 const effects={
  targetBatches:'Ноль поручает расчёт запаса программе. Положительное число задаёт число партий.',
  localOrders:'Разрешает повторный заказ недостающего сырья с резервом оплаты.',
  wagePercent:'В местный бюджет поступает только доля фактически выплаченной зарплаты.',
  dynamicShare:'Вместо фиксированной доли использует доход на жителя за последний период.',
  aidPercent:'Предел расходов на продовольствие из имеющихся свободных денег. Ноль отключает помощь.',
  targetedAid:'Разрешает раздачу сверх пополнения ограниченного резерва.',
  reserveLimit:'Ноль отключает накопление дополнительного продовольственного запаса.',
  shortagePeriods:'Число периодов без пополнения. Ограничение относится к конкретному товару.',
  spreadPercent:'Масштаб надбавки столицы. Сто процентов сохраняют исходную надбавку.',
  industry:'Меняет стартовую производственную цепочку участника.',preferredInput:'Направляет выбор сырья при добыче и закупке.',
  cashReserveMinor:'Защищает часть денег от необязательных покупок.',batchQuantity:'Более крупная партия дольше занимает склад и связывает деньги.',
  decisionIntervalTicks:'Больший интервал снижает частоту пересмотра действий.',blockedRetryTicks:'Откладывает повтор после отказа.',
  productionPolicy:'Меняет порядок выбора производства и инвестиций.',difficulty:'Выбирает алгоритм и глубину планирования.',
  baseWageMinor:'Более высокая ставка привлекает работников и увеличивает расходы.',maximumWageMinor:'Ограничивает рост расходов при нехватке работников.',
  'reference.target':'Задаёт приоритет вложений после выполнения условий накопления.',
  'reference.maximumLevel':'Ограничивает последующие расширения предприятия.',
  'reference.initialCapitalMinor':'До достижения порога участник откладывает первую стройку.',
  'reference.investmentCapitalMinor':'Накопления, после которых разрешены дальнейшие вложения.',
  'reference.stableBatches':'Сколько партий требуется до перехода к инвестициям.',
  'reference.furtherBusiness':'Разрешает вкладывать деньги в дополнительные предприятия.',
  startingCashMinor:'Определяет, на какие покупки хватит денег сразу после старта.',population:'Больше жителей расширяет предложение труда.',
  cyclePercent:'Коэффициент применяется один раз. Ставка производства на 100 тиков уменьшается пропорционально.',
  baseFullStaffTicks:'Базовая длительность при полном штате. Время в игре зависит от коэффициента.',
  fullStaffTicks:'Увеличение замедляет выпуск при полной укомплектованности.',outputQuantity:'Увеличивает выпуск одной партии и загрузку склада.',
  mobilityNumerator:'Увеличение ускоряет переход работников за один шаг.',mobilityDenominator:'Увеличение замедляет смену занятости.',
  retentionTicks:'Сколько тиков короткого простоя сохранять работников без оплаты.',
  useCalendarGrowth:'При календарном росте население увеличивается с заданным периодом независимо от занятости.',
  attritionTicks:'После этого срока длительного простоя отток усиливается. Укажите больше срока удержания.',
  migrationEmploymentPercent:'При меньшей доле занятых приток жителей ограничен. На рост также влияют оплачиваемые вакансии.',
  useLegacyInvestment:'Проверяет прежний порядок выбора вложений с сохранением новых цен.',
  demandNumerator:'Увеличение расширяет объём заказов.',demandDenominator:'Увеличение сдерживает объём заказов.',
  speed:'Более быстрое движение сокращает время в пути.',xpPerUnit:'Чем больше опыта за выпуск, тем раньше доступно расширение.'
 };
 function explain(r){
  const k=r.key;
  return effects[k]??(k.endsWith('Weight')?'Повышает приоритет этой цели при выборе действия. Ноль убирает вклад оценки.':
   k.startsWith('planning.')?'Увеличивает охват поиска и время обдумывания вариантов.':
   k.endsWith('Enabled')?'Разрешает NPC учитывать эти действия при принятии решений.':
   k.endsWith('BasisPoints')?'Масштабирует расчётную величину. 100 базисных пунктов равны одному проценту.':
   /price|fee|wage|minor/i.test(k)?'Большая сумма увеличивает потребность в деньгах при оплате.':
   /capacity|crew|staff/i.test(k)?'Ограничивает доступный объём или число мест при работе.':
   /ticks|period|window/i.test(k)?'Увеличение растягивает соответствующий этап или срок действия в мире.':
   /xp/i.test(k)?'При большем пороге требуется больше опыта для перехода.':
   'Меняет количество на один цикл и потребность в ресурсах.');
 }
 const count=()=>Math.min(10,Math.max(+$('city-npcs').min,Number($('city-npcs').value)||3));
 const profile=cityBase;
 const fresh=i=>({actorId:i+2,template:$('city-difficulty').value,settings:{}});
 const active=()=>actors.slice(0,count());
 const get=(a,path)=>path.split('.').reduce((x,k)=>x?.[k],a);
 const title=x=>Object.hasOwn(names,x)?names[x]:x||'Автоматически';
 const options=(values,current)=>values.map(v=>'<option value="'+esc(v)+'" '+(current===v?'selected':'')+'>'+esc(title(String(v)))+'</option>').join('');
 const changes=a=>Object.values(a.settings).reduce((n,x)=>n+(typeof x==='object'?Object.keys(x).length:1),a.industry?1:0);
 const actor=()=>actors[selected];
 const editor=k=>k==='actor'?$('actor-editor').querySelector('[data-member="'+selected+'"] .person-body')??$('actor-editor'):$('balance-editor');
 function memberHeading(a){
  const llm=$('city-management').value==='hybrid'&&$('city-roster').querySelector('[value="'+a.actorId+'"]:checked');
  return '№'+a.actorId+' · NPC · '+(llm?'LLM':'Алгоритм')+' · '+title(a.template)+' · '+title(a.industry)+(changes(a)?' · изменено '+changes(a):' · стандарт');
 }
 function showMembers(){
  const passive=$('city-human').value==='ballot-only';
  $('first-summary').textContent='№1 · Ваш персонаж · '+(passive?'Только голосование':'Алгоритм · Medium')+
   ' · '+($('city-industry').disabled?'Автовыбор':$('city-industry').selectedOptions[0].textContent)+(passive||$('city-industry').value!=='woodworking'||!$('city-auto').checked||$('city-candidate').value!=='self'?' · изменено':' · стандарт');
  $('actor-editor').querySelectorAll('[data-member]').forEach(row=>{
   const a=actors[Number(row.dataset.member)];
   if(a)row.querySelector('summary').textContent=memberHeading(a);
  });
 }
 function rows(k,a=actor()){
  if(k==='balance')return Object.entries(schema.fields).map(([path,f])=>{
   const range=f.range??ranges[f.key]??[/^(startingCashMinor|salaryChangeDelayTicks|growthPerPeriod|fixedFeeMinor|blockFeeMinor|reservationFeeBasisPoints|cityShareBasisPoints|energyPerBatchMinor)$/.test(f.key)?0:1,
    /BasisPoints$/.test(f.key)?10000:/Ticks$/.test(f.key)?1000000:100000000];
   const caption=path==='logistics.purchasePriceMinor'?'Стоимость линии':titles[f.key];
   const label=f.label?.split(' · ').filter(Boolean).map(title).join(' · ');
   return {path,key:f.key,production:f.production,group:f.group,label:(label?label+' · ':'')+caption,range,base:f.value,value:balance[path]??f.value};
  });
  return npcFields.filter(([,p])=>p.startsWith('planning.')?a.template==='Hard':p.startsWith('reference.')?a.template==='reference-v1':
    ['difficulty','productionPolicy'].includes(p)?a.template==='custom':!(a.template==='Easy'&&['equipmentWeight','transportWeight'].includes(p)))
   .map(([g,path,label,range=[0,1000],d])=>{
    const base=d??schema.npc[path]??100;
    return {path,key:path,group:groups[g],label,range:path==='industry'?['',...industries()]:range,base,value:(path==='industry'?a.industry:get(a.settings,path))??base};
   });
 }
 function invalid(r){
  if(r.key==='cyclePercent')return ![100,125,150].includes(r.value);
  if(typeof r.base==='boolean')return typeof r.value!=='boolean';
  if(typeof r.base==='string')return !r.range.includes(r.value);
  return !Number.isInteger(r.value)||r.value<r.range[0]||r.value>r.range[1];
 }
 function set(k,r,v){
  if(k==='balance')balanceName='';
  let obj=balance,key=r.path;
  if(k==='actor'){
   obj=key==='industry'?actor():actor().settings;
   if(key.includes('.')){
    const [parent,field]=key.split('.');
    obj[parent]??={};
    if(v===r.base)delete obj[parent][field];else obj[parent][field]=v;
    if(!Object.keys(obj[parent]).length)delete obj[parent];
    return;
   }
  }
  if(v===r.base)delete obj[key];else obj[key]=v;
 }
 function unit(key){
  if(/wage.*Minor$/i.test(key))return 'монет / 100 тиков';
  if(key.endsWith('Weight'))return 'вес · 100 = ×1';
  if(key.endsWith('Minor'))return 'сотых монеты';
  if(key.endsWith('BasisPoints'))return 'б.п. · 10 000 = 100%';
  if(/ticks$/i.test(key))return 'тики';
  return '';
 }
 function payScale(r){
  return r.production?(balance['rules.workshops.cyclePercent']??schema.fields['rules.workshops.cyclePercent']?.value??(schema.fields['rules.workshops.wagePercent']?150:100)):100;
 }
 function displayed(r,n){
  return payScale(r)===100?n:Math.round(n*10000/payScale(r))/100;
 }
 function field(r){
  const n=typeof r.base==='number',weight=r.key.endsWith('Weight'),label=esc(r.label);
  const control=n?'<input type="number" step="'+(r.production?'0.01':r.key==='cyclePercent'?25:1)+'" min="'+displayed(r,r.range[0])+'" max="'+displayed(r,r.range[1])+'" value="'+esc(displayed(r,r.value))+'"':
   typeof r.base==='boolean'?'<input type="checkbox" '+(r.value?'checked':''):'<select ';
  return '<div class="setting '+(r.value!==r.base?'edited':'')+'" data-path="'+esc(r.path)+'"><div><strong>'+label+'</strong>'+hint(explain(r))+'<small>'+
   (n?(unit(r.key)?unit(r.key)+' · ':'')+r.range.map(x=>displayed(r,x)).join('–')+' · ':'')+'Исходно '+esc(typeof r.base==='boolean'?r.base?'да':'нет':title(String(displayed(r,r.base))))+'</small><small class="issue"></small></div>'+
   '<div class="setting-input">'+(weight?'<input aria-label="'+label+' · ползунок" type="range" min="0" max="1000" value="'+esc(r.value)+'">':'')+
   control+' data-value aria-label="'+label+'">'+(typeof r.base==='string'?options(r.range,r.value)+'</select>':'')+'</div>'+
   '<button data-reset aria-label="Сбросить '+label+'" title="Сбросить">↺</button>'+
   (n||typeof r.base==='boolean'||r.key==='industry'?'<button data-axis title="Сравнить значения" aria-label="Сравнить '+label+'">±</button>':'')+'</div>';
 }
 function saveFile(data,name){
  const link=document.createElement('a');link.href=URL.createObjectURL(new Blob([JSON.stringify(data,null,2)],{type:'application/json'}));
  link.download=name+'.json';link.click();setTimeout(()=>URL.revokeObjectURL(link.href),1000);
 }
 function toolbar(k){
  return '<div class="design-tools"><button data-save>Сохранить копию</button><select data-load aria-label="Загрузить сохранённую копию"><option value="">Мои '+(k==='actor'?'шаблоны':'профили')+'</option>'+
   profiles.filter(p=>p.kind===k).map(p=>'<option value="'+esc(p.id)+'">'+esc(p.name)+'</option>').join('')+'</select><button data-export>Экспорт</button><button data-import>Импорт</button><input type="file" hidden accept=".json" data-file><button data-clear>Сбросить</button></div>';
 }
 function draw(k){
  const root=$(k+'-editor');
  if(!schema||loaded!==profile()){root.textContent=profile()==='historical'?'Историческая конфигурация сохранена без изменений.':'Загружаю каталог…';return;}
  if(k!=='actor')return drawPanel(k);
  const previous=selected;
  const opened=new Set([...root.querySelectorAll('details[data-member][open]')].map(d=>Number(d.dataset.member)));
  root.replaceChildren();
  active().forEach((a,i)=>{
   const row=document.createElement('details');
   row.className='person';row.dataset.member=i;
   row.innerHTML='<summary>'+esc(memberHeading(a))+'</summary><div class="person-body"></div>';
   root.append(row);
   row.ontoggle=()=>{
    if(!row.isConnected||!row.open||row.querySelector('section'))return;
    selected=i;drawPanel(k);
   };
   if(opened.has(i)){selected=i;row.open=true;drawPanel(k);}
  });
  selected=previous;
 }
 function drawPanel(k){
  const box=editor(k),ui=panel(k),a=actor();
  box.innerHTML=(k==='actor'?
   '<section class="npc-block"><h3>NPC '+a.actorId+' · '+esc(title(a.template))+'</h3><div class="design-tools"><label>Шаблон '+'<select data-template>'+options(schema.templates,a.template)+'</select></label><button data-all>Всем NPC</button><select data-copy aria-label="Копировать от участника"><option value="">Копировать из…</option>'+active().map((x,i)=>i===selected?'':'<option value="'+i+'">NPC '+x.actorId+'</option>').join('')+'</select><button data-template-axis>Сравнить шаблоны</button></div>':'')+
   toolbar(k)+'<div class="design-tools">'+(k==='actor'?'Группы NPC '+a.actorId:'Группы экономики')+' <button data-fold="open">Раскрыть всё</button><button data-fold="close">Свернуть всё</button></div><input type="search" data-find aria-label="Поиск по настройкам" placeholder="Поиск по настройкам…" value="'+esc(ui.query??'')+'"><div class="categories"></div>'+(k==='actor'?'</section>':'');
  categories(k);
 }
 function categories(k){
  const member=selected;
  const ui=panel(k),q=(ui.query??'').trim().toLowerCase();
  const matches=rows(k).filter(r=>[r.label,r.path,r.group].join(' ').toLowerCase().includes(q));
  const cats=[...new Set(matches.map(r=>r.group))];
  editor(k).querySelector('.categories').innerHTML=cats.map((g,i)=>{
   const list=matches.filter(r=>r.group===g),open=q?!ui.hidden.has(g):ui.open.has(g);
   return '<details data-group="'+esc(g)+'" '+(open?'open':'')+'><summary>'+esc(g)+'<span>'+list.length+'</span></summary><div class="items"></div></details>';
  }).join('')||'<p>Совпадений нет</p>';
  editor(k).querySelectorAll('[data-group]').forEach(d=>{
   const render=()=>{
    if(!d.open)return;
    const g=d.dataset.group,list=matches.filter(r=>r.group===g),offset=Math.min((q?ui.search:ui.pages).get(g)??0,8*Math.floor((list.length-1)/8));
    const note=g===groups[3]&&actor().template==='reference-v1'?'Цель без фильтра окупаемости сохраняет проверки денег, прав и ресурсов.':
     g==='Население и рынок труда'?'Доля мест за один шаг ограничивает и найм, и уход. Задайте числитель не больше знаменателя.':
     g==='Производство и рецепты'?'Производные версии рецепта пересчитывает Core.':
     g==='Налоги, услуги и сборы'?'Отдельного налога на прибыль в Core нет. Здесь действующие сборы и тарифы.':'';
    d.querySelector('.items').innerHTML='<div class="design-tools"><button data-reset-group>Сбросить раздел</button>'+
     (list.length>8?'<button data-prev '+(!offset?'disabled':'')+'>←</button>'+(offset+1)+'–'+Math.min(offset+8,list.length)+' из '+list.length+'<button data-next '+(offset+8>=list.length?'disabled':'')+'>→</button>':'')+'</div>'+
     (note?'<p>'+note+'</p>':'')+list.slice(offset,offset+8).map(field).join('');
   };
   d.ontoggle=()=>{
    if(!d.isConnected)return;
    if(k==='actor')selected=member;
    const set=q?ui.hidden:ui.open;
    set[(q?!d.open:d.open)?'add':'delete'](d.dataset.group);
    if(d.open&&!d.querySelector('[data-path]')){render();mark(k);}
   };
   if(d.open)render();
  });
  mark(k);
 }
 function mark(k){
  const all=rows(k);
  editor(k).querySelectorAll('[data-path]').forEach(div=>{
   const r=all.find(f=>f.path===div.dataset.path);
   if(!r)return;
   div.classList.toggle('edited',r.value!==r.base);
   const msg=invalid(r)?'Проверьте диапазон':r.path==='baseWageMinor'&&r.value>all.find(f=>f.path==='maximumWageMinor').value?'Выше предела ставки':'';
   div.querySelector('.issue').textContent=msg;
   div.querySelector('[data-value]').setAttribute('aria-invalid',String(!!msg));
  });
 }
 function actorModel(){
  const ids=active().filter(x=>x.template==='Medium+LLM').map(x=>x.actorId);
  if(ids.length){
   $('city-management').value='hybrid';if(!$('city-provider').value)$('city-provider').value='ollama';
   syncCityRoster(count(),new Set(ids));
  }
 }
 function replace(a){
  if(!a||!schema.templates.includes(a.template)||!a.settings||typeof a.settings!=='object'||Array.isArray(a.settings)||Object.values(a.settings).includes(null))throw Error('Проверьте шаблон NPC');
  actors[selected]={...clone(a),actorId:selected+2};actorModel();draw('actor');refreshCity();
 }
 function snapshot(k){
  if(k==='actor')return clone(actor());
  return {profile:profile(),changes:clone(balance),
   ...(!$('city-motion').hidden&&$('city-speed').value?{movementSpeedMultiplier:Number($('city-speed').value)}:{}),...(balanceName?{name:balanceName}:{})};
 }
 const designProfiles=()=>catalog.city.profiles.filter(p=>p.choice!=null||p.status==='research'||p.status==='diagnostic').map(p=>p.key);
 async function use(k,data,name){
  if(k==='actor')return replace(data);
  if(!data?.changes||typeof data.changes!=='object'||!designProfiles().includes(data.profile))throw Error('Проверьте профиль экономики');
  $('city-profile').value=data.profile;balance=clone(data.changes);
  $('city-speed').value=data.movementSpeedMultiplier==null?'':Number(data.movementSpeedMultiplier).toFixed(2);
  balanceName=name??(typeof data.name==='string'?data.name.trim():'');
  refreshCity();await open();
 }
 function addAxis(path,label,values,choices){
  if(axes.some(a=>a.path===path))throw Error('Фактор уже выбран');
  if(axes.length>=6)throw Error('Доступно до 6 факторов');
  axes.push({path,label,values,choices});renderAxes();$('group-factors').open=true;refreshCity();
 }
 const industries=()=>enabledIndustries().map(i=>i.industryId);
 const surfaces=['Dirt','OldRoad','Improved','Highway'];
 function renderAxes(){
  const labels=new Map(schema?rows('balance').map(r=>['world.'+r.path,r.label+(unit(r.key)?' · '+unit(r.key):'')]):[]);
  function axisName(a){
   if(a.path==='map.mainRoadSurface')return titles.mainRoadSurface;
   if(a.path==='profile')return 'Экономический профиль';
   if(a.path==='ordinary.npcCount')return 'Число NPC · первые участники из списка';
   if(labels.has(a.path))return labels.get(a.path);
   const [,id,key]=a.path.split('.');
   return a.label??(a.path.startsWith('actor.')?'NPC '+id+' · '+(titles[key]??key):a.path);
  }
  $('axes').innerHTML=axes.map((a,i)=>'<div data-i="'+i+'" data-axis="'+esc(a.path)+'"><strong>'+esc(axisName(a))+'</strong>'+
   (a.choices?'<div class="design-tools">'+a.choices.map(v=>'<label class="inline"><input type="checkbox" value="'+esc(v)+'" '+(a.values.includes(v)?'checked':'')+'>'+esc(a.path==='profile'?profileLabel(v):title(String(v)))+'</label>').join('')+'</div>':
    '<label>Целые значения через запятую<input value="'+esc(a.values.join(', '))+'"></label>')+'<button>Удалить ось</button></div>').join('');
 }
 bind('compare-profile',()=>{
  const keys=designProfiles(),other=keys.find(k=>k!==profile());
  addAxis('profile','Экономический профиль',[profile(),other],keys);
 });
 bind('compare-road',()=>addAxis('map.mainRoadSurface',titles.mainRoadSurface,[...surfaces],surfaces));
 bind('compare-count',()=>addAxis('ordinary.npcCount',null,[...new Set([3,count()])]));
 $('axes').onclick=e=>{if(e.target.matches('button')){axes.splice(+e.target.parentElement.dataset.i,1);renderAxes();refreshCity();}};
 $('axes').oninput=e=>{
  const div=e.target.closest('[data-i]'),a=axes[+div.dataset.i];
  if(a.choices){
   const value=a.choices.find(v=>String(v)===e.target.value);
   a.values=e.target.checked?[...a.values,value]:a.values.filter(v=>v!==value);
  }else a.values=e.target.value.split(',').map(v=>v.trim()===''?NaN:Number(v));
 };
 for(const k of ['actor','balance']){
  const box=$(k+'-editor');
  function choose(e){
   const row=e.target.closest('[data-member]');
   if(row)selected=Number(row.dataset.member);
  }
  box.oninput=e=>{
   choose(e);
   const el=e.target;
   if(el.matches('[data-find]')){const ui=panel(k);ui.query=el.value;ui.search.clear();ui.hidden.clear();categories(k);return;}
   const div=el.closest('[data-path]');if(!div)return;
   const r=rows(k).find(f=>f.path===div.dataset.path);
   const v=el.type==='checkbox'?el.checked:typeof r.base==='number'?el.value===''?'':Number(el.value):el.value;
   set(k,r,r.production&&v!==''?Math.round(v*payScale(r)/100):v);
   if(el.type==='range')div.querySelector('[data-value]').value=v;
   else if(div.querySelector('[type=range]'))div.querySelector('[type=range]').value=v;
   mark(k);
   if(k==='actor')showMembers();
  };
  box.onchange=async e=>{
   choose(e);
   const el=e.target;
   try{
    const key=el.closest('[data-path]')?.dataset.path;
    if(k==='balance' && (key==='rules.workshops.cyclePercent'||schema.fields[key]?.production))drawPanel(k);
    if(el.matches('[data-template]'))replace({template:el.value,settings:{}});
    if(el.matches('[data-copy]')&&el.value!=='')replace(actors[+el.value]);
    if(el.matches('[data-load]')&&el.value){
     const copy=profiles.find(p=>p.id===el.value);
     await use(k,copy.value,copy.name);
    }
    if(el.matches('[data-file]')&&el.files[0])await use(k,JSON.parse(await el.files[0].text()));
   }catch(error){alertError(error);}
  };
  box.onclick=async e=>{
   choose(e);
   const button=e.target.closest('button');if(!button)return;
   const d=button.dataset,ui=panel(k);
   try{
    if('fold' in d){
     editor(k).querySelectorAll('[data-group]').forEach(group=>group.open=d.fold==='open');
     return;
    }
    else if('all' in d){const a=clone(actor());active().forEach((_,i)=>actors[i]={...clone(a),actorId:i+2});actorModel();}
    else if('clear' in d){if(k==='actor')return replace(fresh(selected));balance={};balanceName='';}
    else if('save' in d){
     const name=prompt('Название копии');if(!name)return;
     const value=snapshot(k);
     if(k==='balance')value.name=name.trim();
     await api('/api/profiles',{name,kind:k,value});
     if(k==='balance')balanceName=value.name;
     await loadProfiles();notice('Копия сохранена');
    }else if('export' in d)return saveFile(snapshot(k),k);
    else if('import' in d)return editor(k).querySelector('[data-file]').click();
    else if('templateAxis' in d)return addAxis('actor.'+actor().actorId+'.template','NPC '+actor().actorId+' · шаблон',['Medium','Strategic E3'],schema.templates.filter(x=>x!=='Medium+LLM'));
    else if('prev' in d||'next' in d){
     const pages=ui.query?.trim()?ui.search:ui.pages,g=button.closest('details').dataset.group;
     pages.set(g,Math.max(0,(pages.get(g)??0)+('next' in d?8:-8)));
    }
    else if('resetGroup' in d)rows(k).filter(r=>r.group===button.closest('details').dataset.group).forEach(r=>set(k,r,r.base));
    else{
     const r=rows(k).find(x=>x.path===button.closest('[data-path]').dataset.path);
     if('axis' in d){
      const choices=typeof r.base==='boolean'?[r.value,!r.value]:r.key==='industry'?industries():null;
      return addAxis((k==='actor'?'actor.'+actor().actorId+'.':'world.')+r.path,(k==='actor'?'NPC '+actor().actorId+' · ':'')+r.label+(/wage.*Minor$/i.test(r.key)?' · базовая сетка, монет / 100 тиков':''),choices?[...choices]:[r.value],choices);
     }
     set(k,r,r.base);
    }
    draw(k);refreshCity();
   }catch(error){alertError(error);}
  };
 }
 function errorText(){
  if(!opened)return '';
  if(profile()==='historical')return axes.length||Object.keys(balance).length||active().some(a=>changes(a)||a.template!==$('city-difficulty').value)?'Для исторической партии сбросьте изменения конструктора.':'';
  if(!schema||loaded!==profile())return 'Ожидание каталога';
  const bad=rows('balance').find(invalid);
  if(bad)return bad.label+' · проверьте диапазон';
  for(const a of active()){
   const list=rows('actor',a),bad=list.find(invalid);
   if(bad)return 'NPC '+a.actorId+' · '+bad.label;
   if(a.template==='custom'&&a.settings.productionPolicy&&a.settings.productionPolicy!=='continuous-production-v1'&&(a.settings.difficulty??'Medium')!=='Medium')return 'NPC '+a.actorId+' · данная политика требует Medium';
   if((a.settings.baseWageMinor??schema.npc.baseWageMinor)>(a.settings.maximumWageMinor??schema.npc.maximumWageMinor))return 'NPC '+a.actorId+' · ставка выше предела';
   if((a.settings.planning?.maxCandidates??12)>(a.settings.planning?.maxEvaluations??32))return 'NPC '+a.actorId+' · недостаточно оценок';
   if(a.template==='Medium+LLM'&&($('city-management').value!=='hybrid'||!$('city-roster').querySelector('[value="'+a.actorId+'"]:checked')))return 'Подключите NPC '+a.actorId+' к модели';
  }
  const value=path=>balance[path]??schema.fields[path]?.value;
  if(schema.fields['rules.industry.remotePercent']){
   const total=keys=>keys.split(' ').reduce((n,k)=>n+value('rules.industry.'+k),0);
   if(total('remotePercent officePercent utilityPercent socialPercent')>100)return 'Для занятости доступно не более 100% жителей';
   const policy='rules.industry.city.policy.';
   if(schema.fields[policy+'contracts']){
    if([0,1,2,3,5,6].reduce((n,i)=>n+value(policy+'shares.'+i),0)!==100)return 'Сумма долей корзины должна быть 100%';
    if(value(policy+'durablePeriod')%100||value(policy+'smoothingTicks')%100)return 'Периоды покупок и сглаживания кратны 100 тикам';
   }else if(total(schema.fields['rules.industry.city.incomeTax']?'bread dairy pastry':'bread dairy pastry furniture electronics')!==100)return 'Распределите ровно 100% потребительской корзины';
   if(total('foodOrders materialOrders equipmentOrders')!==100)return 'Распределите ровно 100% муниципальных заказов';
  }
  if(value('labor.mobilityNumerator')>value('labor.mobilityDenominator'))return 'Рынок труда · числитель выше знаменателя';
  if(value('labor.growthPeriodTicks')<value('labor.stepTicks'))return 'Рынок труда · период роста короче шага рынка';
  if(value('labor.industrial.attritionTicks')<=value('labor.industrial.retentionTicks'))return 'Рынок труда · срок оттока должен превышать срок удержания';
  if(axes.some(a=>a.path==='map.mainRoadSurface')&&!catalog.city.maps.find(m=>m.path===$('city-map').value)?.preview.main)
   return 'Выберите карту с выделенной магистралью или удалите сравнение покрытий';
  const counts=axes.find(a=>a.path==='ordinary.npcCount')?.values;
  if(counts?.some(n=>n<3||n>count()))return 'В каждом варианте нужно от 3 до '+count()+' NPC. Состав меняется в разделе «Участники и NPC».';
  if(counts&&axes.some(a=>a.path.startsWith('actor.')&&Number(a.path.split('.')[1])>Math.min(...counts)+1))return 'Изменяемый NPC должен участвовать в каждом варианте';
  if(Object.keys(balance).some(path=>!Object.hasOwn(schema.fields,path)))return 'Неизвестный параметр профиля';
  for(const a of axes.filter(a=>a.path.startsWith('world.'))){
   const field=schema.fields[a.path.slice(6)];
   if(!field)return 'Параметр сравнения отсутствует в профиле · '+a.path;
   if(field.range&&a.values.some(v=>v<field.range[0]||v>field.range[1]))return (titles[field.key]??field.key)+' вне диапазона '+field.range.join('–');
  }
  if(axes.some(a=>!a.values.length||a.values.length>32||new Set(a.values).size!==a.values.length||!a.choices&&a.values.some(v=>!Number.isSafeInteger(v)||v<0)))return 'Проверьте значения факторов';
  if(combinations()>64||runs()>10000)return 'Лимит 64 комбинации и 10 000 прогонов';
  return '';
 }
 const single=()=>$('single-changes').checked;
 const combinations=()=>{
  const base=axes.reduce((n,a)=>single()?n+a.values.length-1:n*a.values.length,1);
  if(!$('generation-pair').checked)return base;
  return single()?base+1:base*2;
 };
 const runs=()=>combinations()*(window.v18lab?.active()&&$('v18-pair').checked?2:1)*Number($('city-seed-count').value)*Number($('city-repeats').value);
 function details(){
  return {name:balanceName,changed:Object.keys(balance).length||axes.some(a=>a.path.startsWith('world.')),
   profiles:axes.find(a=>a.path==='profile')?.values,counts:axes.find(a=>a.path==='ordinary.npcCount')?.values,
   templates:[...new Set(active().map(a=>title(a.template)))]};
 }
 function summary(){
  if(!opened)return;
  showMembers();
  const sum=(k,v)=>$('sum-'+k).textContent=v;
  sum('general',Number($('city-ticks').value).toLocaleString('ru-RU')+' тиков · '+$('city-seed-count').value+' seed');
  sum('map',$('city-map').selectedOptions[0]?.textContent+(profile()==='historical'?'':' · '+title($('city-industry').value)));
  sum('economy',(balanceName||profileLabel($('city-profile').value))+(Object.keys(balance).length?' · изменено '+Object.keys(balance).length:''));
  $('compare-profile').disabled=profile()==='historical';
  $('compare-road').hidden=!catalog?.city.maps.find(m=>m.path===$('city-map').value)?.preview.main;
  $('compare-road').disabled=axes.some(a=>a.path==='map.mainRoadSurface');
  $('compare-count').disabled=$('single-changes').disabled=profile()==='historical';
  $('factor-method').textContent=single()?'Контроль · '+axes.map(a=>a.path==='profile'?profileLabel(a.values[0]):title(String(a.values[0]??'—'))).join(' / ')+'. Каждый следующий вариант меняет один параметр.':'Будут проверены все сочетания значений.';
  sum('actors',(count()+1)+' всего · '+count()+' NPC · шаблонов '+new Set(active().map(a=>a.template)).size);
  sum('model',$('city-management').selectedOptions[0].textContent);
  sum('factors',combinations()+' комб. · '+runs()+' прог.');
  sum('record',$('city-recording').selectedOptions[0].textContent.split(' — ')[0]);
  sum('extra','seed '+$('city-seed').value+' · ×'+$('city-repeats').value);
  $('world-count').textContent=runs()>1?runs()+' прог. · всего '+(runs()*Number($('city-ticks').value)).toLocaleString('ru-RU')+' тиков':'';
  const error=errorText();
  $('design-error').textContent=error||$('design-error').dataset.runner||'';
  if(error)$('start-city').disabled=$('queue-city').disabled=true;
 }
 // При смене профиля импорт должен дождаться той же загрузки, что и форма.
 let ready=Promise.resolve();
 function open(){
  ready=loadDesign();
  return ready;
 }
 async function loadDesign(){
  opened=true;
  while(actors.length<10)actors.push(fresh(actors.length));
  const requested=profile();selected=Math.min(selected,count()-1);
  try{
   if(requested!==loaded&&requested!=='historical'){
    const next=await api(query('/api/design',{profile:requested}));
    if(requested!==profile())return;
    schema=next;loaded=requested;
    catalog.city.guides={...catalog.city.guides,...next.guides};
    for(const plan of (next.plans??[]).slice().reverse()){
     if(catalog.city.comparisons.some(p=>p.id===plan.id))continue;
     catalog.city.comparisons.unshift(plan);
     $('city-comparison').add(new Option(plan.title, plan.id),1);
    }
   }
   draw('actor');draw('balance');renderAxes();refreshCity();
  }catch(e){alertError(e);$('design-error').textContent=e.message;}
 }
 function restore(plan){
  drafts.clear();
  explicitDesign=Boolean(plan.design);
  actors=plan.design?clone(plan.design.actors):[];selected=0;balance=clone(plan.design?.economy??{});balanceName=plan.economyName??'';
  axes=clone(plan.factors??[]);panels.clear();
  $('single-changes').checked=plan.design?.oneAtATime??false;
  for(const a of axes)a.choices=a.path==='map.mainRoadSurface'?surfaces:a.path==='profile'?designProfiles():typeof a.values[0]==='boolean'?[false,true]:a.path.endsWith('.industry')?industries():a.path.endsWith('.template')?['Easy','Medium','Hard','Strategic E3','reference-v1','custom']:null;
 }
 function apply(plan){
  if(!opened)return plan;
  const error=errorText();if(error)throw Error(error);
  if(balanceName)plan.economyName=balanceName;
  if(profile()!=='historical'&&(explicitDesign||axes.length||Object.keys(balance).length||active().some(a=>changes(a)||a.template!==plan.ordinaryDifficulty))){
   plan.design={version:1,actors:clone(active()),economy:clone(balance)};
   if(single())plan.design.oneAtATime=true;
   plan.factors=axes.map(({path,values})=>({path,values}));
  }
  return plan;
 }
 $('city-form').addEventListener('input',()=>{delete $('design-error').dataset.runner;},true);
 $('city-map').addEventListener('change',()=>{selected=Math.min(selected,count()-1);draw('actor');});
 $('city-npcs').addEventListener('input',()=>{selected=Math.min(selected,count()-1);draw('actor');});
 $('city-difficulty').addEventListener('change',()=>{actors.forEach((a,i)=>{if(!changes(a)&&['Easy','Medium','Hard'].includes(a.template))actors[i]=fresh(i);});draw('actor');refreshCity();});
 // Индексы рецептов и поля режимов зависят от профиля. При переключении
 // на 1.15 или обратно сохраняем черновик отдельно от загружаемого плана.
 const drafts=new Map();
 $('city-profile').addEventListener('change',()=>{
  if(loaded!==profile()&&[loaded,profile()].some(x=>x?.startsWith('real-economy-v1-15'))){
   drafts.set(loaded,{balance,axes});
   ({balance,axes}=drafts.get(profile())??{balance:{},axes:axes.filter(a=>!a.path.startsWith('world.'))});
  }
  balanceName='';open();
 });
 bind('export-design',()=>saveFile(buildCityPlan(),'delsk-plan'));
 $('import-design').onchange=async e=>{
  try{const data=JSON.parse(await e.target.files[0].text());if(!setCityForm(data))throw Error('Используйте расширенный импорт JSON');await open();}
  catch(error){alertError(error);}
 };
 bind('run-bench',async()=>{
  const btn=$('run-bench'),out=$('bench-report');btn.disabled=true;out.textContent='Выполняются команды Core…';
  try{
   const report=await api('/api/bench',{rate:Number($('time-rate').value)});
   out.innerHTML='<p>Деньги после вложений, в монетах. Оценка времени показана отдельно.</p>'+report.rows.map(r=>
    '<details><summary>'+esc(r.name)+' · '+r.units+' ед. · '+money(r.cashAfterSetup)+' мон.</summary><p>Тиков '+r.ticks+' · занято '+r.busy+' · оплачено единиц '+r.paid+' · вложения '+money(r.invested)+' · списания в окне '+money(r.costs)+' · окупилось '+(r.recovered===null?'—':r.recovered?'да':'нет')+
    (r.savedTicks===null?'':' · свободно тиков Δ '+r.savedTicks+' · оценка '+money(r.timeValueMinor))+'</p><p>Пик штата '+r.peak+' · в конце '+r.retained+' · человеко-тиков '+r.workerTicks+'</p><pre>'+esc(JSON.stringify(r,null,2))+'</pre></details>').join('')+'<button>Скачать результаты</button>';
   out.querySelector('button').onclick=()=>saveFile(report,'diagnostics');
  }catch(e){out.textContent=e.message;}finally{btn.disabled=false;}
 });
 function contrast(before,after){
  return Object.keys(after).filter(path=>before[path]!==after[path]).map(path=>{
   const key=path.split('.').pop();
   const label=path==='profile'?'Профиль':path==='world.logistics.purchasePriceMinor'?'Стоимость линии':
    path.startsWith('world.equipmentTypes.')&&key==='priceMinor'?'Цена добывающей техники':
    path.startsWith('world.rules.fleet.models.')&&key==='priceMinor'?'Цена автомобиля':
    titles[key]??npcFields.find(row=>row[1]===key)?.[2]??path;
   const value=x=>path==='profile'?profileLabel(x):key.endsWith('Minor')?money(x)+' мон.':title(String(x));
   return label+' · '+value(before[path])+' → '+value(after[path]);
  }).join(', ');
 }
 // Полный каталог доступен даже при закрытых группах и постраничном выводе.
 // Редактор открывает исходное поле только по просьбе пользователя.
 function quickFields(accept){
  if(!opened||!schema||loaded!==profile()||profile()==='historical')return;
  function add(k,a,i,r){
   const key=(a?'npc:'+a.actorId:'balance')+':'+r.path;
   const editorRow=()=>a?$('actor-editor').querySelector('[data-member="'+i+'"]'):$('balance-editor');
   const template=r.path==='@template';
   const source=()=>template?editorRow()?.querySelector('[data-template]'):
    editorRow()?.querySelector('[data-path="'+CSS.escape(r.path)+'"] [data-value]');
   accept({key,label:(a?'NPC '+a.actorId+' · ':'')+r.label,group:(a?'NPC '+a.actorId+' / ':'Экономика / ')+r.group,
    unit:unit(r.key),invalid:!template&&invalid(r),changed:r.value!==r.base,source,
    control(){
     const div=document.createElement('div');
     div.innerHTML=template?'<select data-value>'+options(schema.templates,a.template)+'</select>':field(r);
     return div.querySelector('[data-value]');
    },
    write(input,event){
     if(a&&active()[i]?.actorId!==a.actorId)return;
     if(a)selected=i;
     const el=source();
     if(el){
      el.value=input.value;el.checked=input.checked;
      el.dispatchEvent(new Event(event,{bubbles:true}));return;
     }
     if(template){if(event==='change')replace({template:input.value,settings:{}});return;}
     if(event==='input'){
      const v=input.type==='checkbox'?input.checked:typeof r.base==='number'?input.value===''?'':Number(input.value):input.value;
      set(k,r,r.production&&v!==''?Math.round(v*payScale(r)/100):v);
      delete $('design-error').dataset.runner;clearOpening();refreshCity();
     }else if(r.key==='cyclePercent'||r.production)drawPanel(k);
    },
    jump(){
     if(a){selected=i;editorRow().open=true;}
     const ui=panel(k);
     ui.query='';ui.open.add(r.group);
     const pos=rows(k).filter(item=>item.group===r.group).findIndex(item=>item.path===r.path);
     ui.pages.set(r.group,8*Math.floor(Math.max(0,pos)/8));
     drawPanel(k);
     return source();
    }});
  }
  for(const r of rows('balance'))add('balance',null,0,r);
  active().forEach((a,i)=>{
   add('actor',a,i,{path:'@template',key:'template',label:'Шаблон',group:'Общие',value:a.template,base:$('city-difficulty').value});
   for(const r of rows('actor',a))add('actor',a,i,r);
  });
 }
 function marketSummary(){
  if(!schema||loaded!==profile())return '';
  const get=path=>{
   const full='rules.industry.city.'+path;
   return axes.find(a=>a.path==='world.'+full)?.values.join('/')??balance[full]??schema.fields[full]?.value;
  };
  if(get('businessTax')==null)return '';
  const terms=['staples','fresh','household','building','durable'].map(k=>get('consumer.windows.'+k));
  const modes=get('policy.contracts')==null?'':' · подряд '+title(get('policy.contracts'))+
   ' · переходы '+title(String(get('policy.dynamicEmployment')))+' · миграция '+title(String($('city-trial').hidden?get('policy.migration'):$('city-migration').checked));
  const extra=get('policy.exchange.budgetMinor')==null?'':' · экспорт '+get('policy.exchange.budgetMinor')+
   ' сотых · комплект '+title(String(get('policy.exchange.kits')))+' · местное ожидание '+get('policy.institutions.localTicks')+' / '+get('policy.durableWait')+' тиков';
  return modes+extra+' · B2B '+get('businessTax')+'% · сроки заявок '+terms.join(' / ')+' тиков';
 }
 return {marketSummary,quickFields,open,get ready(){return ready;},restore,apply,summary,details,runs,contrast,title,loadBalance:p=>use('balance',p.value,p.name)};
})();

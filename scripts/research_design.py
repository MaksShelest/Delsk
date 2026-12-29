"""E4. Описание доступных полей проекции. Формулы и проверка мира остаются в Runner."""
import copy
import re
from research_catalog import IDS

TEMPLATES = ['Easy', 'Medium', 'Hard', 'Strategic E3', 'reference-v1', 'Medium+LLM', 'custom']
GROUPS = ['Население и рынок труда', 'Ресурсы и цены', 'Производство и рецепты', 'Здания и развитие',
          'Транспорт и оборудование', 'Налоги, услуги и сборы', 'Спрос и торговля']


INDUSTRY_GROUPS = {
    'Население и занятость': 'officePercent utilityPercent socialPercent officeRate utilityRate socialRate',
    'Внешние доходы жителей': 'remotePercent remoteRate',
    'Потребление населения': 'bread dairy pastry furniture electronics foodCarry durableCarry renewalTicks',
    'Муниципальный бюджет': 'aidPerThousand reserveMinor cityPurchases foodOrders materialOrders equipmentOrders',
    'Налоги': 'salesTax',
    'Эксплуатационные материалы': 'plantUse vehicleUse mineUse truckDistance machineTicks',
    'Износ и восстановление': 'warningTicks wearTicks repairTicks',
    'Промышленность и производство': 'packaging pilotFactories',
    'Торговля со столицей': 'rawBuy rawSell buildingBuy buildingSell foodBuy foodSell metalBuy metalSell partsBuy partsSell techBuy techSell',
    'Внутренний рынок': 'shopPaybackTicks logisticsPercent',
}


def industry_fields(rows, policy):
    for group, names in INDUSTRY_GROUPS.items():
        for key in names.split():
            value = policy[key]
            row = dict(group=group, label='', key=key, value=value)
            if type(value) is int:
                low, high = 0, 100
                if key.endswith('Buy'):
                    low = 1
                elif key.endswith('Sell'):
                    low, high = 101, 300
                elif key.endswith(('Carry', 'Ticks', 'Distance')):
                    low, high = (0, 100000) if key == 'warningTicks' else (1, 1000000)
                elif key.endswith('Use'):
                    high = 1000
                elif key.endswith(('Rate', 'Minor', 'Thousand')):
                    high = 10000000
                row['range'] = [low, high]
            rows['rules.industry.'+key] = row
    for name in ('dynamicShare','aidPercent','reserveLimit','targetedAid','dairyPercent'):
        rows.pop('rules.cityDemand.'+name, None)
    for name in ('wagePercent','periodTicks','peoplePerPortion','pricePercent'):
        rows['rules.cityDemand.'+name]['group'] = 'Потребление населения'
    if city:=policy.get('city'):
        for field in ('industry.salesTax','industry.furniture','industry.electronics','industry.renewalTicks','cityDemand.wagePercent'):
            rows.pop('rules.'+field,None)
        for key in ('enterpriseTax','incomeTax','substitution','householdPeriod','repairPeriod','otherPeriod'):
            group='Налоги' if key.endswith('Tax') else 'Потребление населения'
            rows['rules.industry.city.'+key]=dict(group=group,label='',key=key,value=city[key],
                range=[1,10000] if key.endswith('Period') else [0,100])
        if 'businessTax' in city:
            rows['rules.industry.city.businessTax']=dict(group='Налоги',label='',key='businessTax',
                value=city['businessTax'],range=[0,5])
        for key,duration in ((city.get('consumer') or {}).get('windows') or {}).items():
            rows['rules.industry.city.consumer.windows.'+key]=dict(group='Сроки заявок жителей',label='',
                key=key,value=duration,range=[0,rows['rules.cityDemand.periodTicks']['value']])
    rows['rules.cityDemand.aidPricePercent']['group'] = 'Муниципальный бюджет'
    for k in list(rows):
        if k.startswith('rules.productionContent.imports.') and k.endswith('.unitPriceMinor'):
            del rows[k]


def city_fields(rows, world, policy):
    city = 'rules.industry.city.'
    group = 'Занятость и переселение'
    work = 'Муниципальный подряд'
    savings = 'Покупки из сбережений'
    regular = 'Регулярные покупки'
    def field(path, key, value, section, bounds=None, name=''):
        rows[path] = dict(group=section, label=name, key=key, value=value)
        if bounds:
            rows[path]['range'] = bounds

    for path in ('labor.growthPeriodTicks','labor.growthPerPeriod','labor.industrial.migrationEmploymentPercent',
                 'labor.industrial.useCalendarGrowth','rules.cityDemand.periodTicks','rules.cityDemand.peoplePerPortion',
                 'rules.workshops.cyclePercent','rules.industry.packaging','rules.industry.bread','rules.industry.dairy',
                 'rules.industry.pastry',city+'substitution',city+'householdPeriod',city+'repairPeriod',city+'otherPeriod'):
        rows.pop(path, None)
    if supply:=world['rules']['industry'].get('supply'):
        rows.pop('rules.industry.plantUse',None)
        for key,bounds,name in [('serviceTicks',[1,100000],'Нормативных тиков на комплект'),
                               ('bayCapacity',[1,100000],'Вместимость сервисного отсека'),
                               ('receiptTicks',[1,100000],'Срок до напоминания о выкупе'),
                               ('maxTerm',[2,1000000],'Предельный срок договора')]:
            field('rules.industry.supply.'+key,key,supply[key],'Снабжение и опт',bounds,name)
        for i,box in enumerate(supply['boxes']):
            field(f'rules.industry.supply.boxes.{i}.units','units',box['units'],'Добровольная упаковка',
                  [1,1000],box['item']+' · штук на коробку')
    field('labor.maximumPopulation','maximumPopulation',world['labor']['maximumPopulation'],group,[1,100000])
    for key, section, bounds in [
        ('contracts',work,['Disabled','Recovery','Always']), ('recoveryMinor',work,[0,10000000]),
        ('shiftTicks',work,[1,100000]), ('shiftNetMinor',work,[1,10000000]),
        ('dynamicEmployment',group,None), ('remoteRefillTicks',group,[1,100000]),
        ('migration',group,None), ('smoothingTicks',group,[100,100000]), ('crisisTicks',group,[0,100000]),
        ('minimumEmployment',group,[0,100]), ('minimumSupply',group,[0,100]),
        ('durableBudgetMinor',savings,[1,10000000]), ('durablePeriod',savings,[100,100000])]:
        field(city+'policy.'+key,key,policy[key],section,bounds)
    if 'durableWait' in policy:
        field(city+'policy.durableWait','durableWait',policy['durableWait'],savings,[0,policy['durablePeriod']-1])
    for section, title, limits in (
        ('institutions','Муниципальные учреждения',dict(localTicks=[1,999],socialShare=[0,100],
            technicalShare=[0,100],localPercent=[1,150],importLimit=[100,300],infrastructureWeight=[0,100],
            welfareWeight=[0,100])),
        ('exchange','Внешние заказы',dict(budgetMinor=[1,10**9],populationWeight=[0,100],
            referenceOwners=[1,1000],kits=None))):
        if section in policy:
            for key,bounds in limits.items():
                field(city+'policy.'+section+'.'+key,key,policy[section][key],title,bounds)
    for i, item in enumerate(policy['durables']):
        field(city+f'policy.durables.{i}.quantity','quantity',item['quantity'],savings,[1,1000],item['item'])
    for i, name in enumerate(('Хлеб','Молочные','Выпечка','Бытовые','','Строительные','Долговечные')):
        if name:
            field(city+f'policy.shares.{i}','primaryShare',policy['shares'][i],regular,[0,100],name)
    rules = world['rules']
    for i,item in enumerate(rules['industry']['city']['consumer']['basket']):
        for key in ('unitsPerHundred','interval'):
            field(city+f'consumer.basket.{i}.'+key,key,item[key],regular,[1,1000],item['item'])
    field('rules.workshops.wagePercent','payFactor',rules['workshops']['wagePercent'],group,[100,200])
    for i,item in enumerate(rules['workshops']['schedule']):
        field(f'rules.workshops.schedule.{i}.ticks','fullStaffTicks',item['ticks'],GROUPS[2],[1,100000],item['id'])
    for path in list(rows):
        if path.endswith('.baseFullStaffTicks'):
            del rows[path]


def economy_fields(profile):
    w = profile['world']
    rows = {}

    def add(group, prefix, fields, label=''):
        obj = w
        for key in prefix.split('.') if prefix else []:
            obj = obj[int(key)] if isinstance(obj, list) else obj[key]
        for field in fields.split():
            if field not in obj:
                continue
            path = (prefix+'.' if prefix else '')+field
            rows[path] = dict(group=GROUPS[group], label=label, key=field, value=obj[field])

    add(0, '', 'startingCashMinor population personalInventoryCapacity harvestTicksPerUnit')
    add(0, 'labor', 'stepTicks salaryChangeDelayTicks mobilityNumerator mobilityDenominator growthPeriodTicks growthPerPeriod')
    if w['labor'].get('industrial'):
        add(0, 'labor.industrial', 'retentionTicks attritionTicks migrationEmploymentPercent useCalendarGrowth')
        # Необязательные переключатели отсутствуют в проекции при значении false.
        rows.setdefault('labor.industrial.useCalendarGrowth',
                        dict(group=GROUPS[0], label='', key='useCalendarGrowth', value=False))
    add(0, 'rules', 'playerWageStepMinor wageAttractionExponent')
    if 'enterpriseSupply' in w['rules']:
        add(4, 'rules.enterpriseSupply', 'cartEnabled cartCapacity cartPriceMinor startBatches replenish invest mechanization industrialPlanning cityPlanning useLegacyInvestment investmentHorizonTicks strategicHorizonTicks', 'Снабжение')
        if w['rules']['enterpriseSupply'].get('industrialPlanning'):
            rows.setdefault('rules.enterpriseSupply.useLegacyInvestment',
                            dict(group=GROUPS[4], label='Инвестиции', key='useLegacyInvestment', value=False))
    industry=w["rules"].get("industry") or {}
    trade=((industry.get("city") or {}).get("policy") or {}).get("exchange")
    for section, label, ranges in [
        ('cityDemand', 'Бюджет жителей и помощь', dict(
            wagePercent=(0, 100), dynamicShare=None, periodTicks=(10, 10000), aidPercent=(0, 25),
            reserveLimit=(0, 1000), targetedAid=None, pricePercent=(50, 175 if trade else 150), peoplePerPortion=(1, 100),
            dairyPercent=(1, 100), aidPricePercent=(50, 120))),
        ('enterpriseSupply.continuous', 'Непрерывное снабжение', dict(
            targetBatches=(0, 12), reviewTicks=(1, 240), safetyBatches=(0, 4), dispatchLoadPercent=(0, 100), localOrders=None)),
        ('productionContent.trade', 'Столица', dict(
            enabled=None, shortagePeriods=(0, 2), cyclePeriods=(3, 24), priceSwingPercent=(0, 20),
            volumeSwingPercent=(0, 80), spreadPercent=(25, 250))),
    ]:
        node = w['rules']
        for field in section.split('.'):
            node = (node or {}).get(field)
        if node:
            prefix = 'rules.' + section
            add(6, prefix, ' '.join(ranges), label)
            for key, bounds in ranges.items():
                if key in node and bounds:
                    rows[prefix+'.'+key]['range'] = list(bounds)
    for i, item in enumerate(w['items']):
        add(1, f'items.{i}', 'basePriceMinor unitVolume', item['id'])
    for i, item in enumerate(w['resources']):
        add(1, f'resources.{i}.private', 'purchasePriceMinor leasePriceMinor leaseTicks', item['itemId'])
        for area, label in [('public', 'Общий участок'), ('private', 'Частный участок')]:
            if area in item:
                add(1, f'resources.{i}.{area}', 'capacity regenerationQuantity regenerationTicks', label+' · '+item['itemId'])
    content = w['rules']['productionContent']
    for i, item in enumerate(content['imports']):
        add(1, f'rules.productionContent.imports.{i}', 'package refreshTicks unitPriceMinor', 'Импорт · '+item['itemId'])
    add(2, 'rules.workshops', 'cyclePercent')
    if 'rules.workshops.cyclePercent' in rows:
        rows['rules.workshops.cyclePercent']['range'] = [100, 150]
    base = {r['recipeId'] for r in content['versions'] if r['version'] == 1}
    for i, r in enumerate(w['recipes']):
        if r['id'] not in base:
            continue
        workshops = w['rules']['workshops']
        staffing = workshops.get('recipeStaffing')
        fields = 'requiredStaff' if staffing else 'energyPerBatchMinor minimumStaff'
        if staffing and workshops.get('staffLimit'):
            fields += ' minimumStaff'
        duration = 'baseFullStaffTicks' if 'baseFullStaffTicks' in r else 'fullStaffTicks'
        add(2, f'recipes.{i}', duration+' outputQuantity '+fields, r['id'])
        if staffing:
            for key in fields.split():
                rows[f'recipes.{i}.{key}']['range'] = [1, workshops.get('staffLimit', 5)]
        for j, ingredient in enumerate(r.get('inputs', [])):
            add(2, f'recipes.{i}.inputs.{j}', 'quantity', r['id']+' ← '+ingredient['itemId'])
    add(3, '', 'plotPriceMinor shopSitePriceMinor landReservationTicks')
    for section, group, keys in [('buildingTypes', 3, 'priceMinor constructionTicks inputCapacity outputCapacity wageMinor'),
                                 ('equipmentTypes', 4, 'priceMinor cycleQuantity cycleTicks storageCapacity minimumCrew crewCapacity wageMinor')]:
        for i, kind in enumerate(w[section]):
            for j, level in enumerate(kind['levels']):
                title = kind['id']+' · ур. '+str(j+1)
                path = f'{section}.{i}.levels.{j}'
                outputs = level.get('outputByResource', [])
                add(group, path, ' '.join(k for k in keys.split() if level.get(k) and not (outputs and k == 'cycleQuantity')), title)
                if section == 'buildingTypes' and kind.get('kind') == 'Production' and level.get('wageMinor'):
                    rows[path+'.wageMinor']['production'] = True
                for n, material in enumerate(outputs):
                    add(group, path+f'.outputByResource.{n}', 'quantity', title+' → '+material['itemId'])
                for n, material in enumerate(level.get('materials', [])):
                    add(group, path+f'.materials.{n}', 'quantity', title+' ← '+material['itemId'])
    for i, upgrade in enumerate(content['modernizations']):
        title = 'Модернизация '+str(upgrade['version'])
        path = f'rules.productionContent.modernizations.{i}'
        add(3, path, 'priceMinor ticks', title)
        for j, item in enumerate(upgrade['materials']):
            add(3, path+f'.materials.{j}', 'quantity', title+' ← '+item['itemId'])
    dev = w['rules']['development']
    for i, industry in enumerate(dev['industries']):
        for j, item in enumerate(industry['products']):
            add(3, f'rules.development.industries.{i}.products.{j}', 'xpPerUnit', item['recipeId'])
    for i, threshold in enumerate(dev.get('expansionXp', [600, 3000, 12000, 40000])):
        rows[f'rules.development.expansionXp.{i}'] = dict(group=GROUPS[3], label='Уровень '+str(i+2), key='xp', value=threshold)
    rows['rules.development.starterExpansionXp'] = dict(group=GROUPS[3], label='Стартовые отрасли II', key='starterExpansionXp', value=dev.get('starterExpansionXp', 0))
    for i, model in enumerate(w['rules']['fleet']['models']):
        if 'equipmentTypeId' not in model:
            add(4, f'rules.fleet.models.{i}', 'priceMinor capacityVolume speed handlingMax', model['name'])
    add(4, 'rules.fleet', 'wageMinor supplyTicks minimumStockTicks purchaseWindowTicks', 'Парк')
    add(4, 'logistics', 'purchasePriceMinor wageMinor', 'Автоматическая линия')
    add(4, 'rules.roads', 'wageMinor', 'Дорожные работы')
    if w['rules'].get('cityDemand'):
        for i, stage in enumerate(w['rules']['roads']['stages']):
            add(4, f'rules.roads.stages.{i}', 'priceMinor ticks', 'Покрытие · ступень '+str(stage['level']))
    add(4, 'rules.handling', 'personalVolumePerTick workerVolumePerTick')
    add(5, 'rules', 'reservationFeeBasisPoints')
    add(5, 'rules.workshops', 'serviceMinorPerFullTick')
    add(5, 'rules.services', 'responseTicks minimumFeeMinor fixedFeeMinor blockFeeMinor volumeBlock distanceBlock costMarkupBasisPoints driverWageMinor')
    add(5, 'rules.billing', 'invoicePeriod graceTicks penaltyPeriod penaltyBasisPoints cityShareBasisPoints lightIncrementMinor')
    add(6, 'capitalDemand', 'periodTicks bootstrapBaseBudgetMinor demandNumerator demandDenominator orderTtlTicks priceScaleBasisPoints')
    if 'allocation' in w['capitalDemand']:
        add(6, 'capitalDemand.allocation', 'starterOrderQuantity productionBudgetPercent maximumBudgetMultiplier')
    add(6, 'market', 'auctionRoundTicks auctionRounds minimumRaiseMinor pickupTtlTicks pickupFineBasisPoints')
    add(6, 'delivery', 'contractTtlTicks fineBasisPoints offerTtlTicks', 'Доставка')
    if policy := w['rules'].get('industry'):
        industry_fields(rows, policy)
        if settings := (policy.get('city') or {}).get('policy'):
            city_fields(rows,w,settings)
    return rows


def apply_design(plan, combination, economy, controllers, model):
    from research_lab import ROOT, fields, integer, read
    design = copy.deepcopy(plan['design'])
    fields(design, ['version', 'actors', 'economy', 'oneAtATime'], ['version', 'actors', 'economy'])
    actors, changes = design['actors'], design['economy']
    if (design['version'] != 1 or not isinstance(changes, dict) or not isinstance(actors, list)
            or len(actors) != plan['ordinaryNpcCount']):
        raise ValueError('Проверьте версию конфигурации и число NPC')
    for i, actor in enumerate(actors, 2):
        fields(actor, ['actorId', 'template', 'industry', 'settings'], ['actorId', 'template', 'settings'])
        if actor['actorId'] != i or not isinstance(actor['settings'], dict):
            raise ValueError(f'Проверьте настройки NPC {i}')
    if 'ordinary.npcCount' in combination:
        # Один порядок участников во всех плечах. Индивидуальные условия общих NPC сохраняются.
        actors = actors[:combination['ordinary.npcCount']]
    for path, value in combination.items():
        if path.startswith('world.'):
            changes[path[6:]] = value
        elif path.startswith('actor.'):
            match = re.fullmatch(r'actor\.(\d{1,2})\.([A-Za-z]+(?:\.[A-Za-z]+)?)', path)
            if not match or not 2 <= int(match[1]) <= len(actors)+1:
                raise ValueError('Неверный фактор NPC')
            row = actors[int(match[1])-2]
            key = match[2]
            if key == 'template':
                row['template'] = value
            elif key == 'industry':
                if value not in IDS:
                    raise ValueError('Неизвестная стартовая отрасль')
                row['industry'] = value
            elif '.' in key:
                parent, field = key.split('.')
                if not isinstance(row['settings'].setdefault(parent, {}), dict):
                    raise ValueError('Конфликт настроек NPC')
                row['settings'][parent][field] = value
            else:
                row['settings'][key] = value
    for actor in actors:
        if actor['template'] not in TEMPLATES or actor['template'] == 'Medium+LLM' and (
                plan['mode'] != 'hybrid' or actor['actorId'] not in (model.get('hybridActors') or range(2, len(actors)+2))):
            raise ValueError('Шаблон Medium + LLM требует подключения выбранного NPC к модели')
    controllers.update(npcs=read(ROOT/'scenarios/baseline-controllers.json')['npcs'], researchActors=actors)
    if not changes:
        return
    catalog = economy_fields(economy)
    if economy['id'] not in ('real-economy-v1-15','real-economy-v1-15-trade','real-economy-v1-15-supply','real-economy-v1-16','real-economy-v1-17','real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'):
        economy['id'] = 'vnext-lab-custom-1'
    for path, value in changes.items():
        if path == 'rules.workshops.cyclePercent' and value not in (100, 125, 150):
            raise ValueError('Для длительности партии доступны 100, 125 и 150 процентов')
        row = catalog.get(path)
        if not row or type(value) is not type(row['value']) or (
                type(value) is str and value not in row['range'] or
                type(value) is int and not integer(value,0,10**9)):
            raise ValueError('Неизвестный параметр или значение экономики: '+path)
        if type(value) is int and path.startswith('rules.industry.') and 'range' in catalog[path] and not integer(value,*catalog[path]['range']):
            raise ValueError('Значение вне диапазона 1.7 · '+path)
        obj = economy['world']
        if path.startswith('rules.development.expansionXp.'):
            obj['rules']['development'].setdefault('expansionXp', [catalog[f'rules.development.expansionXp.{i}']['value'] for i in range(4)])
        *parts, last = path.split('.')
        for part in parts:
            obj = obj[int(part)] if isinstance(obj, list) else obj[part]
        obj[int(last) if isinstance(obj, list) else last] = value
    if policy := economy['world']['rules'].get('industry'):
        def total(keys):
            return sum(policy[k] for k in keys.split())
        if total('remotePercent officePercent utilityPercent socialPercent') > 100:
            raise ValueError('Занятость превышает 100%')
        if spec := (policy.get('city') or {}).get('policy'):
            if sum(spec['shares']) != 100 or spec['durablePeriod'] % 100 or spec['smoothingTicks'] % 100:
                raise ValueError('Сумма долей должна быть 100%, интервалы покупок и сглаживания кратны 100')
        if total('bread dairy pastry furniture electronics') != 100 or total('foodOrders materialOrders equipmentOrders') != 100:
            raise ValueError('Доли корзины и доли заказов должны отдельно составлять 100%')
        if policy['pilotFactories'] and not plan['scenario'].endswith('long-tract-v3.json'):
            raise ValueError('Подготовленные заводы требуют карты v3')

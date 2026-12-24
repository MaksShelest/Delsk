"""Потребность, физическое потребление и фактический расчёт. Денежная единица — сотая монеты."""
from collections import Counter

GROUPS=('Хлеб','Молочные','Выпечка','Бытовые','Здоровье','Ремонт','Прочие')
ITEMS=('bread','cheese','curd','cream','pastry','furniture','box','plank','wood','cement','glass','window','electronics','spare')
CATEGORIES=(0,1,1,1,2,3,3,5,5,5,5,5,6,6)
CAUSES=('noShelf','noStock','price','money','noProduct','closed','noProducer')
PREMIUM=(0,3,5,10,15,20,30,50,100,None)


def ratio(value,total):
    return round(value/total,5) if total else None


def describe(settings,sample,diag,*,speed=None,receipts=None,initial=None):
    world=(settings.get('economy') or {}).get('world') or {}
    rules=world.get('rules') or {}
    demand=rules.get('cityDemand') or {}
    industry=rules.get('industry') or {}
    policy=industry.get('city') or {}
    entries=diag.get('community') or []
    city=entries[-1]['city'] if entries else sample.get('community')
    if not city or not industry or 'income' not in city or not city.get('data'):
        return {}
    tick=entries[-1]['tick'] if entries else sample.get('tick')
    data=city['data']
    a=data.get('living') or {}
    tax=city['income']*policy.get('incomeTax',0)//100
    net=city['income']-tax
    funding=city['funded']
    speed=settings.get('movementSpeedMultiplier') or speed or (rules.get('movement') or {}).get('movementPercent',100)/100
    settings_row=dict(tick=tick,profile=settings['economy'].get('id'),movementSpeedMultiplier=speed,
                      enterpriseTax=city['taxPercent'],incomeTax=policy.get('incomeTax',0),
                      budgetPercent=demand.get('wagePercent'),savingsPercent=100-demand['wagePercent'] if policy else None,
                      portions=[industry.get(k) for k in ('bread','dairy','pastry')] if policy else None,
                      period=demand.get('periodTicks'),priceLimit=demand.get('pricePercent'),policy=policy)
    income=dict(gross=city['income'],withheld=tax,net=net,budget=funding,spent=city['paid'],
                spentShare=ratio(city['paid'],net),unspent=net-city['paid'],wallet=sum(data['wallet']),
                reserve=a.get('reserve'),fromReserve=a.get('fromReserve'),savings=a.get('savings'),
                expired=data['expired'],pendingOrOutside=net-funding-a.get('savings',0))
    payments=Counter()
    for p in diag.get('payments') or []:
        if p['to']=='Treasury' and p['reason'].split(':')[0] in ('SalesTax','EnterpriseIncomeTax','ResidentIncomeTax'):
            payments[p['reason']]+=p['minor']
    result=dict(settings=settings_row,income=income,taxBySource=dict(payments),taxTotal=city['tax'],
                enterprisePaid=city['tax']-tax,treasury=city['treasury'],categories=[],items=[],competition={},pairs=[])
    if stats:=diag.get('experiment'):
        from research_catalog import catalog
        version=next((r['version'] for r in catalog('economy-catalog.json') if r['id']==settings_row['profile']),None)
        settings_row.update(profileVersion=version,projectionPayloadSha256=(settings['economy'].get('vNext') or {}).get('projectionPayloadSha256'))
        facts=data.get('facts') or {}
        added=facts.get('durablePaid',0)
        result['experiment']=dict(stats)
        result['experiment']['durables']=facts.get('purchases',[])
        result['experiment']['sectors']=[
            dict(role=name,jobs=data['jobs'][i],salary=data['salary'][i],paidTicks=facts['civicTicks'][i] if facts else None)
            for i,name in enumerate(('Remote','Office','Utility','Social'))]
        result['experiment']['lines']=[dict(actor=x['actor'],line=x['id'],active=x['advancedTicks'],
            observed=x['lastTick']-x['firstTick']+1,load=ratio(x['advancedTicks'],x['lastTick']-x['firstTick']+1),
            idle=x['idle']['byReason']) for x in diag['units'] if x['kind']=='workshop' and x.get('idle')]
        income.update(durablePaid=added,unspent=net-city['paid']-added,privatePay=stats['privatePay'],
                      paidTicks=stats.get('paidTicks'),fte=stats.get('fte'))
        if facts:
            settings_row['portions']=policy['policy']['shares']
            income['pendingOrOutside']+=data['expired']-added
    if not a:
        return result
    from research_consumer import enterprises, flows, household_market
    consumer=data.get('consumers')
    items=ITEMS+('milk',) if consumer else ITEMS
    categories=CATEGORIES+(1,) if consumer else CATEGORIES
    imported=sum(r['importMinor'] for r in consumer['totals']) if consumer else 0
    income.update(residents=city['residents'],employed=city['residents']-city['unemployed'],
                  private=city['privateJobs'],unused=funding-city['paid'],imports=imported,local=city['paid']-imported)
    if consumer:
        result['consumerMarket']=list(household_market(consumer,receipts))
        result['signals']=[dict({k:v for k,v in x.items() if k!='sales'},**{'pending':0,**x['sales']})
                           for x in diag.get('consumerSignals') or []]
        income['unmet']=sum(row['unmet'] for row in result['consumerMarket'])
    if diag.get('payments') and not diag.get('legacyThrough'):
        result['flows']=flows(city,diag['payments'],(diag.get('experiment') or {}).get('commerce'))
        if receipts and (diag.get('industrial') or {}).get('windows'):
            result['businesses']=list(enterprises(settings,diag,initial or {},receipts))
            if consumer and world.get('recipes') and rules.get('productionContent',{}).get('versions'):
                from research_market_audit import market_report
                result['audit']=market_report(settings,diag,receipts,result['businesses'])
            result['receipts']=[dict(actor=k[0],item=k[1],channel=k[2],**v) for k,v in sorted(receipts.sales.items())]
    for i,name in enumerate(GROUPS):
        rows=[j for j,k in enumerate(categories) if k==i]
        result['categories'].append(dict(category=name,required=a['needs'][i],allocated=a['allocated'][i],
            wallet=data['wallet'][i],charged=data['spend'][i],met=a['covered'][i],municipal=a['public'][i],
            unmet=data['unmet'][i]+data['demand'][i],substituted=a['substituted'][i] if i<3 else 0,
            **{key:sum(a[key][j] for j in rows) for key in ('offered','listed','units','portions','purchases','cost')},
            **dict(zip(CAUSES,a['misses'][7*i:7*i+7]))))
    for j,item in enumerate(items):
        result['items'].append(dict(item=item,category=GROUPS[categories[j]],low=a['low'][j] or None,
            high=a['high'][j] or None,mean=ratio(a['priceSum'][j],a['listed'][j]),
            paidMean=ratio(a['cost'][j],a['units'][j]),
            **{k:a[k][j] for k in ('offered','stocked','listed','units','portions','purchases','cost')}))
    result['competition']=dict(cheapestShare=ratio(a['cheapest'],a['contested']),
        other=a['contested']-a['cheapest'],meanSellers=ratio(a['sellers'],a['contested']),
        **{k:a[k] for k in ('sole','contested','cheapest','premium','tied','soldOut','empty','priceRejected')})
    result['pairs']=[dict(upperPremiumPct=v,units=n,higher=q,higherShare=ratio(q,n) if v!=0 else None)
                     for v,n,q in zip(PREMIUM,a['pairs'],a['dear'])]
    return result


def markdown(d,table):
    if not d:
        return []
    p,i=d['settings'],d['income']
    lines=['## Потребление и движение','',
           f"Профиль {p['profile']} · тик {p['tick']} · движение ×{p['movementSpeedMultiplier']:.2f} · "
           f"налог с выручки {p['enterpriseTax']}% · с заработка {p['incomeTax']}% · бюджет {p['budgetPercent']}%.",
           '', 'Суммы в сотых монеты. Доля расходов рассчитана от чистого дохода.', '']
    if p.get('projectionPayloadSha256'):
        lines+=[f"Версия {p.get('profileVersion') or p['profile']}, SHA-256 проекции `{p['projectionPayloadSha256']}`.",'']
    lines+=table(['Начислено','Удержано','Чистый доход','Бюджет','Оплачено','Доля','Кошельки','Резерв','Накопления','Осталось'],
                 [[i[k] for k in ('gross','withheld','net','budget','spent','spentShare','wallet','reserve','savings','unspent')]])
    if d['categories']:
        lines+=[f"В сбережения направляются {p['savingsPercent']}% чистого дохода. "
                f"{'Начальные доли групп' if p['policy'].get('policy') else 'Доли пищевого бюджета' if d.get('consumerMarket') else 'Доли порций'} {' / '.join(map(str,p['portions']))}%. "
                f"Ожидает распределения {i['pendingOrOutside']} сотых монеты.",
                '', 'Предложения, единицы, сделки и суммы с полок относятся к местным товарам. Покрытие включает импорт.'
                if d.get('consumerMarket') else 'Замещение учитывается по исходной потребности. Покупки и расходы относятся к фактическому товару.', '']
        lines+=table(['Потребность','Нужно','Бюджет','Предложения','Единицы','Сделки','Покрыто','Заменено','Дефицит','Расход'],
                     [[row[k] for k in ('category','required','allocated','listed','units','purchases','met','substituted','unmet','cost')]
                      for row in d['categories']])
        lines+=table(['Товар','Полок с запасом','Мин.','Средняя','Макс.','Цена покупки','Ед.','Порции','Сумма'],
                     [[row[k] for k in ('item','stocked','low','mean','high','paidMean','units','portions','cost')] for row in d['items']])
        lines+=table(['Дефицит','Нет полки','Пусто','Цена','Деньги','Нет товара','Закрыто','Нет производителя'],
                     [[row[k] for k in ('category',*CAUSES)] for row in d['categories']])
        c=d['competition']
        lines+=[f"Единиц у единственного продавца {c['sole']}, при конкуренции {c['contested']}. "
                f"По минимальной цене при конкуренции {c['cheapest']}, дороже {c['other']}. "
                f"Случаев исчерпания дешёвого запаса при остатке спроса {c['soldOut']}.", '']
        lines+=table(['Верхняя граница наценки, %','Единиц при двух предложениях','Дороже','Доля'],
                     [[r[k] for k in ('upperPremiumPct','units','higher','higherShare')] for r in d['pairs']])
    if d.get('consumerMarket'):
        lines+=['## Покупки жителей по каналам','',
                f"Местные расходы {i['local']}, импорт {i['imports']}, свободный остаток лимита и высвобожденные деньги {i['unused']}. "
                "Лекарств в каталоге нет. Доля здоровья доступна для питания. Спрос оценён по базовой цене. "
                "Отказы приведены до муниципальной помощи. Доли рассчитаны от новых потребностей в упаковках.",'']
        lines+=table(['Товар','Спрос','Оценка','Продавцы','Чеки местн.','Ед. местн.','Сумма','Чеки имп.','Ед. имп.','Сумма имп.','Покрытие','Доля имп.'],
                     [[row[k] for k in ('item','demand','demandMinor','sellers','localDeals','localUnits','localMinor','importDeals',
                                        'importUnits','importMinor','paidShare','importShare')] for row in d['consumerMarket']])
        lines+=table(['Товар','Средняя местная','Средняя импортная','Осталось','Нет поставки','Цена','Деньги'],
                     [[row[k] for k in ('item','meanLocal','meanImport','unmet','noStock','tooDear','noMoney')]
                      for row in d['consumerMarket']])
    for block in experiment_tables(d):
        lines+=['### '+block['title'],'',block['note'],'']
        lines+=table(block['headers'],block['rows'])
    if f:=d.get('flows'):
        lines+=['## Торговый баланс','',
                f"Экспорт {f['exports']}, импорт предпринимателей {f['businessImports']}, импорт жителей {f['consumerImports']}. "
                f"Сальдо {f['trade']}. Все внешние поступления {f['externalIn']}, выбытия {f['externalOut']}. "
                f"В городе без нерассчитанных средств заказов столицы {f['localMoney']}. "
                f"Местный товарооборот {f['localTurnover']}, из него между предпринимателями {f['npcTurnover']}.",'']
    if d.get('businesses'):
        lines+=['Оценка переработки учитывает изменение запаса продукции по базовым ценам. '
                'Капитальные вложения показаны отдельно. Ручные пополнения считаются по командам выгрузки в действующие лавки.', '']
        lines+=table(['NPC','Капитал в начале','В конце','Изменение','Оценка переработки','Жители','NPC','Столица','Импорт','Загрузка','Выгрузки','С рейса','Остаток'],
                     [[r[k] for k in ('actor','initialCapital','capital','change','processingEstimate','residents','npc','capitalSales',
                                      'imports','busy','storeTransfers','routeUnloads','freeShopUnits')] for r in d['businesses']])
    if audit:=d.get('audit'):
        exchange=audit['exchange']
        lines+=['## Предприятия и заявки','',
                f"Сделки B2B {exchange['deals']}, платежи {exchange['payments']}, единицы {exchange['units']}, "
                f"оборот {exchange['turnover']}, пар {exchange['pairs']}, экономия налога при тех же чеках {exchange['relief']}.",
                'В b2b сравнение с терминалом и нейтральной ценой вывоза дано до стоимости поездки. '
                'Показатель cashChangeExGrants включает вложения и изменения залогов. '
                'В production-chains факт оплаты труда и энергии относится к завершённым партиям. '
                'Сырьё оценивается по средним закупкам и базе. Выручка за весь товар не приписывается каждой технологии. '
                'Окупаемость условна при сохранении оплаченного темпа продаж.', '']
        if audit['orders']:
            lines+=table(['Товар','Заявки','Спрос','Оплатимо','Выкуплено здесь','По сроку','Импорт','Открыто единиц','Ожидание'],
                         [[r[k] for k in ('item','opened','demand','payable','local','expired','imported','pending','meanWait')]
                          for r in audit['orders']])
    if d['taxBySource']:
        lines+=table(['Источник налога','Поступления'],sorted(d['taxBySource'].items()))
    return lines


def experiment_tables(model):
    """Единые колонки для карточки опыта и Markdown. В CSV остаются точные значения."""
    if not (x:=model.get('experiment')):
        return []
    tables=[]
    def add(title,note,headers,rows,keys):
        if not rows:
            return
        def display(v):
            if isinstance(v,dict):
                return ', '.join(f'{k} {n}' for k,n in v.items()) or '—'
            return round(v,4) if type(v) is float else v
        tables.append(dict(title=title,note=note,headers=headers.split('|'),
                           rows=[[display(r.get(k)) for k in keys.split()] for r in rows]))
    if t:=x.get('commerce'):
        if t.get('supply'):
            add('Снабжение и эксплуатация','Для закрытых заданий указаны перевезённый объём и зарплата в сотых монеты. Для опта учитывается только выдача.','Событие|Число|Количество|Сотых монеты',
                t['supply'],'kind cases units minor')
        labels=dict(residents='Жителям',municipality='Муниципалитету',b2b='Между предпринимателями',
            ordinary='Обычный экспорт',technology='Комплекты',residentImports='Импорт жителей',
            municipalImports='Импорт учреждений',ownerImports='Импорт предпринимателей',
            internal='Внутренний оборот',exports='Весь экспорт',npc='Весь оборот предпринимателей')
        add('Оплаченный товарооборот','Продажи до налога. Импорт указан отдельно. Комплекты учтены после полной поставки.',
            'Канал|Монет|Штук',[dict(channel=labels[k],**v) for k,v in t['turnover'].items()],'channel coins units')
        add('Структура продаж','Доли по стоимости. Высокие технологии включают также обычные заказы этой группы.',
            'Внутри страны, % оборота|Внутренний к экспорту, %|Высокие технологии, % экспорта',[t],
            'internalShare internalToExports highTechShare')
        buyers=dict(School='Школа',Hospital='Больница',TownHall='Ратуша',Utilities='Коммунальные службы')
        add('Муниципальные учреждения','Заявки и платежи накоплены с начала игры. Обеспеченность дана за последний закрытый период. Деньги в монетах.',
            'Учреждение|Заявок|Полных|Частичных|Отказов|Истекло|Спрос|Местных|Импорт|Расход|Компенсация|Из казны|Обеспеченность, %',
            [dict(f,name=buyers[f['buyer']],cost=f['paid']/100,grant=f['reimbursed']/100,own=(f['paid']-f['reimbursed'])/100)
             for f in t.get('facilities') or []],
            'name published filled partial refused expired demand local imported cost grant own coverage')
        add('Комплекты промышленной автоматизации','В списке участников отражены все принявшие заказ. Движение партий и расчёт по каждому поставщику сохранены в архиве.',
            'Открыт|Срок|Участники|Состояние|Причина|Оплачено, монет',
            [dict(k,members=', '.join(map(str,k['participants'])) or '—',coins=k['paid']/100,
                  state=dict(KitCompleted='Выполнен',KitExpired='Истёк',KitCancelled='Отмена',Open='Открыт')[k['status']],
                  why=dict(NoParticipants='Нет участников',Incomplete='Недокомплект',Withdrawn='Отказ').get(k['reason'],'—'))
             for k in t.get('kits') or []],'opened expires members state why coins')
        add('Бюджет экспорта','Монеты. Включено открытое окно на последнем тике. Отозванная бронь возвращается в свободный лимит.',
            'С тика|Жителей|Лимит|Обычные заявки|Комплект|Оплачено|Использовано, %',
            [dict(w,**{k:w[k]/100 for k in ('limit','ordinary','kit','paid')}) for w in t.get('windows') or []],
            'starts population limit ordinary kit paid use')
        if orders:=t.get('orders'):
            counts=Counter(o['status'] for o in orders)
            add('Обычные заявки столицы','Статус определён по оплаченным поставкам. Объём и сроки каждой заявки доступны в CSV.',
                'Опубликовано|Исполнено|Частично|Истекло|Открыто',
                [dict(total=len(orders),**{k:counts[k] for k in ('Filled','Partial','Expired','Open')})],
                'total Filled Partial Expired Open')
        reasons=dict(NoProducer='Нет производства',OtherRecipe='Другая рецептура',Idle='Линии простаивают',
            NoInputs='Не хватает сырья',NoStaff='Не хватает работников',NoListing='Нет открытой полки',
            StockOffShelf='Запас вне лавки',Volume='Мало на полке',Price='Дороже предела',Reserved='Есть резерв',
            VehicleCargo='Груз в пути или в машине',BudgetAtQuote='Не хватает денег по оценке',Transport='Задержка доставки',
            Unresolved='Причина не установлена')
        add('Дефицит местного предложения','Признаки одного случая могут пересекаться. Запас вне лавки сам по себе не доказывает задержку доставки.',
            'Покупатель|Товар|Основание|Признак|Случаев|Штук',
            [dict(g,buyer=dict(regular='Жители',durable='Крупные покупки',municipal='Учреждения')[g['channel']],
                why=reasons.get(g['code'],g['code']),kind='Наблюдение' if g['evidence']=='Observed' else 'Гипотеза')
             for g in t.get('gaps') or []],'buyer itemId kind why cases units')
    i=model['income']
    add('Доходы и оплаченный труд','Суммы в сотых монеты. Полная занятость равна оплаченным человеко-тикам, делённым на длительность мира.',
        'Чистый доход|Зарплаты бизнеса|Регулярные покупки|Из сбережений|Сбережения|Оплачено, чел.-тиков|Полная занятость',
        [i],'net privatePay spent durablePaid savings paidTicks fte')
    add('Занятость по секторам','Число занятых на конец периода. Прочерк означает отсутствие измерения.',
        'Сектор|Занято|Оплачено, чел.-тиков|Зарплата сектора',x['sectors']+x['privateJobs'],'role jobs paidTicks salary')
    for key,title,note in [('consumerMarket','Регулярные покупки','В ожидании остаются только открытые заявки.'),
                           ('durables','Крупные покупки','Отдельный лимит прежних сбережений. В регулярное покрытие не входят.')]:
        add(title,note,'Товар|Нужно|Местных|Импорт|Расход здесь|За границей|Ожидание|Нет товара|Цена|Деньги',
            model.get(key) if key=='consumerMarket' else x[key],
            'item demand localUnits importUnits localMinor importMinor pending noStock tooDear noMoney')
    add('Причины недопоставки','В итоговый отказ входят только строки final. Наблюдения observation относятся к местному предложению и сроку до импорта.',
        'Корзина|Этап|Товар|Причина|Случаев|Единиц',x['misses'],'basket stage item reason cases units')
    add('Денежный поток собственников','Сотые монеты за вычетом денежных грантов. За 60 тиков и на единицу стартовых денег показан поток после вложений. Запасы и материалы оценены отдельно в ценах 1.15.',
        'Участник|Гранты|Вложения|До вложений|После|Личных тиков|За минуту мира|За личную минуту|На стартовый капитал|Капитал|В ценах 1.15',
        x['owners'],'actor cashGrants investment beforeInvestment afterInvestment personalTicks worldMinute personalMinute returnOnInitialCash capital comparableCapital')
    add('Выпуск по рецептам','Только завершённые партии.',
        'Участник|Линия|Рецепт|Продукт|Партий|Единиц',x['production'],'actor line recipe item batches units')
    add('Линии и простои','Загрузка по тикам с продвижением. Переполненный выход сам по себе не доказывает отсутствие сбыта.',
        'Участник|Линия|Работа|Наблюдений|Загрузка|Простой, тиков',x['lines'],'actor line active observed load idle')
    add('Баланс товаров','Товар, купленный жителями за рубежом и сразу потреблённый, не попадает на склады.',
        'Товар|Старт|Импорт|Помощь|Добыча|Выпуск|Правки|Расход|Жителям|Вывоз|Стройки|Потери|Возврат|Наличие|Ошибка',
        x['goods'],'itemId initial imported provincialSupplied harvested produced adjustment recipeInput finalUse exported constructionInput lost constructionRecovered stock error')
    return tables

"""Потребность, физическое потребление и фактический расчёт. Денежная единица — сотая монеты."""
from collections import Counter

GROUPS=('Хлеб','Молочные','Выпечка','Бытовые','Здоровье','Ремонт','Прочие')
ITEMS=('bread','cheese','curd','cream','pastry','furniture','box','plank','wood','cement','glass','window','electronics','spare')
CATEGORIES=(0,1,1,1,2,3,3,5,5,5,5,5,6,6)
CAUSES=('noShelf','noStock','price','money','noProduct','closed','noProducer')
PREMIUM=(0,3,5,10,15,20,30,50,100,None)


def ratio(value,total):
    return round(value/total,5) if total else None


def describe(settings,sample,diag,*,speed=None):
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
    if not a:
        return result
    for i,name in enumerate(GROUPS):
        rows=[j for j,k in enumerate(CATEGORIES) if k==i]
        result['categories'].append(dict(category=name,required=a['needs'][i],allocated=a['allocated'][i],
            wallet=data['wallet'][i],charged=data['spend'][i],met=a['covered'][i],municipal=a['public'][i],
            unmet=data['unmet'][i]+data['demand'][i],substituted=a['substituted'][i] if i<3 else 0,
            **{key:sum(a[key][j] for j in rows) for key in ('offered','listed','units','portions','purchases','cost')},
            **dict(zip(CAUSES,a['misses'][7*i:7*i+7]))))
    for j,item in enumerate(ITEMS):
        result['items'].append(dict(item=item,category=GROUPS[CATEGORIES[j]],low=a['low'][j] or None,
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
    lines+=table(['Начислено','Удержано','Чистый доход','Бюджет','Оплачено','Доля','Кошельки','Резерв','Накопления','Осталось'],
                 [[i[k] for k in ('gross','withheld','net','budget','spent','spentShare','wallet','reserve','savings','unspent')]])
    if d['categories']:
        lines+=[f"Долгосрочные накопления составляют {p['savingsPercent']}% чистого дохода. "
                f"Потребность в порциях распределяется как {' / '.join(map(str,p['portions']))}%. "
                f"Ожидает распределения {i['pendingOrOutside']} сотых монеты.",
                '', 'Замещение учитывается по исходной потребности. Покупки и расходы относятся к фактическому товару.', '']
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
    if d['taxBySource']:
        lines+=table(['Источник налога','Поступления'],sorted(d['taxBySource'].items()))
    return lines

"""Журнал исследователя. Одна строка результата на обсуждение, расчёты только по приёмке."""
from collections import Counter, defaultdict
from statistics import mean

from research_catalog import INDUSTRIES

REASONS = dict(Busy='уже есть работа по заказу', OwnUse='сырьё нужно своему производству',
               NoSupply='нет подтверждённого источника', Deadline='не подходит срок', Cost='не покрыты затраты',
               SmallerLot='доступна меньшая партия', Price='не подходит цена', Reserve='нужен денежный резерв',
               Covered='потребность уже покрыта', Withdrew='предложение отозвано', Disabled='приём отключён',
               NoRoom='недостаточно места', Unreachable='слишком долгий путь', NoAgreement='условия не согласованы',
               Input='сырьё', Materials='материалы проекта', Maintenance='обслуживание')
STATUS = dict(Proposed='Ожидается ответ', Accepted='Подготовка', Packed='Груз готов', Unloading='Разгрузка',
              PartiallyDelivered='Частично исполнен', Fulfilled='Исполнен', Breached='Нарушен',
              Expired='Время ответа истекло', Rejected='Отказ', Withdrawn='Отозвано')
ACTIVE = {'Proposed','Accepted','Packed','Unloading','PartiallyDelivered'}
INDUSTRY = {x['industryId']:x['name'] for x in INDUSTRIES}
ITEMS = dict(plank='доски',gravel='щебень',stone='камень',copper='медь',copper_ore='медная руда',
             iron_ore='железная руда',wood='древесина',steel='сталь',milk='молоко',grain='зерно',
             beet='свёкла',flour='мука',bread='хлеб',cheese='сыр',box='коробки',coke='кокс',
             spare='запчасти',chip='микросхемы',prochip='промышленные микросхемы',drive='высокоточные приводы',wire='проволока',oil='нефть',coal='уголь',sand='песок',
             quartz='кварц',lubricant='масло',sugar='сахар',glass='стекло',plastic='пластик')


def coin(minor):
    return ('−' if minor<0 else '')+f'{abs(minor)//100},{abs(minor)%100:02d}'


def number(value):
    return value.get('value') if isinstance(value,dict) else value


def project(e):
    if 'roster' in e:
        return e
    if n:=e.get('negotiation'):
        if n.get('shelfUnits') is None:
            return None
        r=n['current']
        t=r['terms']
        return dict(tick=e['tick'],kind=n['status'],id=n['id'],actor=number(e['actorId']),
                    version=r['version'],buyer=number(t['buyer']),seller=number(t['seller']),item=t['itemId'],
                    units=t['quantity'],price=t['unitPriceMinor'],lead=t['fulfillmentTicks'],
                    destination=number(t['destination']),position=r.get('position'),expires=n['expiresTick'],
                    shelf=n['shelfUnits'],reason=n.get('reason',''),contract=n.get('contractId',0))
    if e.get('type') in ('DeliveryPacked','DeliveryUnloading','DeliveryReceived','DeliveryTax','DeliveryExpired',
                         'ProductCardChanged','ShopPurchase','GoodsCollected'):
        return dict(tick=e['tick'],kind=e['type'],actor=number(e['actorId']),ref=e['entityId'],item=e['itemId'],
                    units=e['quantity'],minor=e['amountMinor'],reason=e['reasonCode'])


def summarize(events, roster=None, trading=None, sectors=None):
    talks, contracts, cards, published = {}, {}, {}, set()
    market=Counter()
    requested=set()
    for e in events:
        if e is None:
            continue
        if 'roster' in e:
            roster=e['roster']
            continue
        kind=e['kind']
        tick=e['tick']
        if kind=='ProductCardChanged':
            key=e['ref'],e['item']
            if e['reason']=='Removed':
                cards.pop(key,None)
            else:
                market['cardEdits' if key in cards else 'publications']+=1
                published.add(key)
                cards[key]=e['reason']
        elif kind=='ShopPurchase':
            market.update(shops=1,shopUnits=e['units'],shopMinor=e['minor'])
            if e.get('actor') is not None and (e['actor'],e['item']) not in requested:
                market['withoutRequest']+=1
        elif kind=='GoodsCollected':
            market['shopHanded']+=e['units']
        elif 'id' in e:
            key=e['id']
            if kind=='Proposed' and e['version']==1:
                requested.add((e['buyer'],e['item']))
                talks[key]=dict(id=key,buyer=e['buyer'],seller=e['seller'],item=e['item'],start=tick,
                    shelf=e['shelf'],expires=e['expires'],destination=e['destination'],position=e['position'],
                    status=kind,versions=[],events=[],contract=0,delivered=0,paidMinor=0,taxMinor=0,fineMinor=0,
                    response=None,reason='',repeat=False)
            if key not in talks:
                continue
            t=talks[key]
            if kind=='Proposed':
                t['versions'].append({k:e[k] for k in ('tick','actor','version','units','price','lead','reason')})
            elif kind=='Accepted':
                t.update(contract=e['contract'],accepted=tick,deadline=tick+e['lead'])
                contracts[t['contract']]=t
            if t['response'] is None and e['actor']==t['seller']:
                t['response']=tick-t['start']
            t.update(status='Withdrawn' if e['reason']=='Withdrew' else kind,reason=e['reason'],
                     end=tick,actor=e['actor'],units=e['units'],price=e['price'])
        elif (t:=contracts.get(e['ref'])) is not None:
            t['end']=tick
            if kind=='DeliveryTax':
                t['taxMinor']+=e['minor']
                continue
            if kind=='DeliveryReceived':
                t['delivered']+=e['units']
                t['paidMinor']+=e['minor']
                t['status']=e['reason']
            elif kind=='DeliveryExpired':
                t.update(status='Breached',fineMinor=e['minor'],refundMinor=e['units']*t['price'])
            else:
                t['status']='Packed' if kind=='DeliveryPacked' else 'Unloading'
            t['events'].append({k:e[k] for k in ('tick','kind','units','minor')})

    roster=roster or {}
    pairs=defaultdict(Counter)
    rows=sorted(talks.values(),key=lambda t:(t['start'],t['id']))
    for t in rows:
        t['source']=roster.get(str(t['seller']))
        t['destinationIndustry']=roster.get(str(t['buyer']))
        t['resultMinor']=t['paidMinor']-t['taxMinor']-t['fineMinor']
        if t['contract']:
            v=pairs[t['seller'],t['buyer'],t['item']]
            t['repeat']=v['fulfilled']>0 and t['status']=='Fulfilled'
            v.update(contracts=1,fulfilled=int(t['status']=='Fulfilled'),repeats=int(t['repeat']),
                     units=t['delivered'],minor=t['paidMinor'],sellerNetMinor=t['resultMinor'])
    links=[dict(seller=a,buyer=b,item=item,source=roster.get(str(a)),destination=roster.get(str(b)),**v)
           for (a,b,item),v in sorted(pairs.items())]
    def average(values):
        return round(mean(values),2) if values else None
    status=Counter(t['status'] for t in rows)
    volume=sum(t['delivered'] for t in rows)
    gross=sum(t['paidMinor'] for t in rows)
    total=volume+market['shopHanded']
    s=dict(cards=len(published),publications=market['publications'],cardEdits=market['cardEdits'],
           accepting=sum(m=='Preorder' for m in cards.values()),listed=len(cards),
           requests=len(rows),initiators=len({t['buyer'] for t in rows}),suppliers=len({t['seller'] for t in rows}),
           pairs=len({(t['buyer'],t['seller']) for t in rows}),responses=sum(t['response'] is not None for t in rows),
           counters=sum(len(t['versions'])-1 for t in rows),refusals=status['Rejected'],
           reasons=dict(Counter(t['reason'] or 'Unknown' for t in rows if t['status']=='Rejected')),
           contracts=len(contracts),fulfilled=status['Fulfilled'],expired=status['Expired'],cancelled=status['Withdrawn'],
           partial=sum(0<t['delivered']<t['units'] for t in rows),breached=status['Breached'],
           active=sum(status[k] for k in ACTIVE),fromEmpty=sum(t['shelf']==0 for t in rows),
           fulfilledFromEmpty=sum(t['shelf']==0 and t['status']=='Fulfilled' for t in rows),
           meanResponse=average([t['response'] for t in rows if t['response'] is not None]),
           meanDelivery=average([t['end']-t['accepted'] for t in rows if t['status']=='Fulfilled']),
           paidMinor=gross,delivered=volume,sellerNetMinor=sum(t['resultMinor'] for t in rows),
           repeats=sum(t['repeat'] for t in rows),shopOrders=market['shops'],shopHanded=market['shopHanded'],
           shopPaidMinor=market['shopMinor'],preorderPct=round(100*volume/total,2) if total else None,
           shelfPct=round(100*market['shopHanded']/total,2) if total else None)
    s['prepared']=sum(any(e['kind']=='DeliveryPacked' for e in t['events']) for t in rows)
    s['receipts']=sum(e['kind']=='DeliveryReceived' for t in rows for e in t['events'])
    s['buyerLocalMinor']=gross+s['shopPaidMinor']
    if trading and 'imports' in trading:
        s['sourcingMinor']=trading['imports']+s['buyerLocalMinor']
    if sectors and (detail:=sectors.get('rows')) and all(r.get('lineTicks') is not None for r in detail):
        s['withoutInputs']=sum(r['idle'].get('NoInputs',0) for r in detail)
    s['withoutRequest']=market['withoutRequest']
    s['later']=sum(t['versions'][-1]['lead']>t['versions'][0]['lead'] for t in contracts.values())
    s['onTime']=sum(t['status']=='Fulfilled' and t['end']<=t['deadline'] for t in contracts.values())
    s['meanLead']=average([t['deadline']-t['accepted'] for t in contracts.values()])
    return dict(summary=s,links=links,talks=rows)


def dialogue(t):
    buyer,seller=t['buyer'],t['seller']
    lines=[]
    def add(at,who,text):
        lines.append(dict(tick=at,actor=who,text=text))
    item=ITEMS.get(t['item'],t['item'])
    for r in t['versions']:
        ask='Нужна поставка' if r['version']==1 else {
            'SmallerLot':'Могу поставить меньшую партию','Price':'Предлагаю другую цену',
            'Deadline':'Предлагаю другой срок'}.get(r['reason'],'Предлагаю другие условия')
        add(r['tick'],r['actor'],f"{ask} — {item}, {r['units']} ед. по {coin(r['price'])}. Срок {r['lead']} тиков.")
    if t['contract']:
        add(t['accepted'],t['actor'],f"Договорились. Доставка до тика {t['deadline']}.")
    elif t['status']=='Expired':
        add(t['end'],None,'Срок ответа истёк.')
    elif t['status'] in ('Rejected','Withdrawn'):
        reason=REASONS.get(t['reason'])
        text='Отзываю предложение.' if t['status']=='Withdrawn' else 'Отклоняю предложение'+(' — '+reason if reason else '')+'.'
        add(t['end'],t['actor'],text)
    for e in t['events']:
        q=e['units']
        if e['kind']=='DeliveryPacked':
            add(e['tick'],seller,f'Груз готов, {q} ед. закреплено за заказом.')
        elif e['kind']=='DeliveryUnloading':
            add(e['tick'],seller,f'Начинаю разгрузку {q} ед.')
        elif e['kind']=='DeliveryReceived':
            add(e['tick'],buyer,f"Получено {q} ед. Оплачено {coin(e['minor'])} мон.")
        elif e['kind']=='DeliveryExpired':
            add(e['tick'],None,f"Срок нарушен. Не доставлено {q} ед., возврат {coin(t['refundMinor'])} мон., штраф {coin(e['minor'])} мон.")
    return lines


def page(data,args):
    def integer(name):
        return max(0,int(args.get(name) or 0))
    actor,peer=integer('actor'),integer('peer')
    lo,hi=integer('from'),integer('to')
    industry,item,status=(args.get(k,'') for k in ('industry','item','status'))
    def wanted(t):
        party=(t['seller'],t['buyer'])
        return ((not actor or actor in party) and (not peer or peer in party) and
                (not industry or industry in (t['source'],t['destinationIndustry'])) and
                (not item or item==t['item']) and (t['status'] in ACTIVE or t['end']>=lo) and (not hi or t['start']<=hi) and
                (not status or t['status']==status or status=='active' and t['status'] in ACTIVE or
                 status=='closed' and t['status'] not in ACTIVE))
    rows=sorted(filter(wanted,data['talks']),key=lambda t:(-t['end'],-t['id']))
    offset=integer('offset')
    links=sorted(data['links'],key=lambda x:-x['minor'])
    return dict(total=len(rows),summary=data['summary'],links=links[:24],linkCount=len(links),offset=offset,
        items=sorted({t['item'] for t in data['talks']}),industries=INDUSTRY,
        rows=[dict(**t,label=STATUS[t['status']],dialogue=dialogue(t)) for t in rows[offset:offset+12]])


def journal(lab,args):
    from research_automation import _folder, _tail, _LOCK
    folder=_folder(lab,args)
    with _LOCK:
        events=list(_tail(folder,'commerce.jsonl',project))
        if not events:
            events=list(_tail(folder,'events.jsonl',project))
    return page(summarize(events),args)


def tables(data):
    s=data['summary']
    return [dict(title='Переговоры и поставки',headers=['Показатель','Значение'],
        rows=[['Опубликовано карточек за период',s['cards']],['Позиции под заказ сейчас',s['accepting']],
              ['Запросы / ответы / встречные',f"{s['requests']} / {s['responses']} / {s['counters']}"],
              ['Инициаторы / адресаты / пары',f"{s['initiators']} / {s['suppliers']} / {s['pairs']}"],
              ['Отказы / отзывы / истечение',f"{s['refusals']} / {s['cancelled']} / {s['expired']}"],
              ['Договоры / исполнено / нарушено',f"{s['contracts']} / {s['fulfilled']} / {s['breached']}"],
              ['Средний согласованный срок, тики',s['meanLead']],
              ['Позднее пожелания / в срок',f"{s['later']} / {s['onTime']}"],
              ['Покупки без прежнего запроса покупателя на этот товар',s['withoutRequest']],
              ['Причины отказа',', '.join(REASONS.get(k,k)+' × '+str(v) for k,v in sorted(s['reasons'].items())) or '—'],
              ['Упаковано договоров / приёмок',f"{s['prepared']} / {s['receipts']}"],
              ['Частично исполнено',s['partial']],['Исполнено с пустой полки',s['fulfilledFromEmpty']],
              ['Повторные исполнения',s['repeats']],['Среднее время ответа, тики',s['meanResponse']],
              ['Средний срок исполнения, тики',s['meanDelivery']],['Принято единиц',s['delivered']],
              ['Оплачено по договорам, мон.',coin(s['paidMinor'])],['После налога и штрафов, мон.',coin(s['sellerNetMinor'])],
              ['Запросы при пустой полке',s['fromEmpty']],
              ['Доля поставок в выданных единицах, %',s['preorderPct']],
              ['Доля полок, %',s['shelfPct']],['Местные закупки, мон.',coin(s['buyerLocalMinor'])],
              ['С импортом, мон.',coin(s['sourcingMinor']) if 'sourcingMinor' in s else '—'],
              ['Без сырья, тики линий',s.get('withoutInputs','—')]],
        note='Резерв и залог не считаются оплатой. Затраты производства и рейса не вычтены. Частичное исполнение может закончиться нарушением. Для изменения простоев и оценки замещения импорта нужен парный контроль.'),
        dict(title='Связи по договорам',headers=['Продавец','Покупатель','Товар','Договоры','Повторы','Передано','Оплата, мон.'],
             rows=[[r['seller'],r['buyer'],ITEMS.get(r['item'],r['item']),r['contracts'],r['repeats'],r['units'],coin(r['minor'])]
                   for r in data['links']], note='Повтор означает вторую и последующие полностью исполненные поставки того же товара в том же направлении.')]

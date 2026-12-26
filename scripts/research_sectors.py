"""Срез E6.4. Товар, тип предприятия и старт владельца имеют независимые ключи."""
from collections import Counter, defaultdict
from statistics import median

import research_activity
from research_catalog import BASIC, INDUSTRIES, IDS, LEGACY
from research_trading import Receipts, market_summary, trading_tables

CHANNEL = {'CapitalSaleSettled': 'capitalSales', 'ProvincialOutputPurchased': 'regional',
           'DurablePurchase':'residents', 'ResidentPurchase': 'residents', 'MunicipalFood': 'municipal',
           'WholesaleSale':'local', 'ShopRevenue': 'local', 'PurchaseCollected': 'local', 'DeliveryReceived': 'delivery'}
GRANTS = {'ProvincialOperatingReserve', 'ProvincialParcelGrant', 'ProvincialConstructionGrant'}


def ident(x):
    return x.get('value') if isinstance(x, dict) else x


class Sectors:
    """События поступают из существующего прохода по журналу. Размер ограничен каталогом мира."""
    def __init__(self, scenario, state):
        rules = scenario.get('economy') or {}
        self.start = {a['actorId']: a['industryId'] for a in scenario.get('startingSpecializationRoster') or []}
        opening = rules.get('startingSpecializations') or {}
        self.enabled = opening.get('available') or (BASIC if opening.get('basicSupport') else IDS if opening.get('industrialOpening') else LEGACY)
        self.ready = bool(self.start and opening.get('opening') and state)
        if not self.ready:
            return
        self.state = state
        supply=(rules.get('industry') or {}).get('supply') or {}
        self.activity=research_activity.Activity(scenario,state) if supply.get('living') and 'tick' in state else None
        self.by_product = defaultdict(set)
        for group in (rules.get('development') or {}).get('industries', []):
            for product in group['products']:
                self.by_product[product['itemId']].add(group['id'])
        self.receipts = defaultdict(Counter)
        self.goods = defaultdict(Counter)
        self.first = defaultdict(dict)
        self.plants = {ident(b['id']): b['typeId'] for b in self.state.get('buildings', [])}
        self.closed = Counter()
        self.delivery = {d['id']:ident(d['buyer']) for d in self.state.get('deliveryContracts', []) if d.get('buyer') is not None}
        self.sellers = {a['id']:ident(a['seller']) for a in self.state.get('marketAllocations', [])}
        self.stalls = {str(b['id']):b['ownerId'] for b in scenario.get('buildings') or []}
        self.stalls.update({str(ident(b['id'])):ident(b['ownerId']) for b in self.state.get('buildings', [])})
        self.links = Counter()
        self.trading = Receipts()
        self.imports = Counter()
        self.by_item = Counter()
        self.unknown = Counter()

    def observe(self, event):
        if not self.ready:
            return
        if self.activity:
            self.activity.observe(event)
        kind, entity = event.get('type'), event.get('entityId')
        if kind == 'BuildingConstructed':
            self.plants[entity] = event['reasonCode']
            if event['reasonCode']=='shop':
                self.stalls[str(entity)]=ident(event['actorId'])
        elif kind == 'BuildingDemolished':
            self.closed[self.plants.get(entity, event.get('reasonCode'))] += 1
        self.trading.observe(event,self.stalls,ident(event.get("actorId")))
        # Для лавки матрицу строим по покупке, отраслевую выручку по парному событию продавца.
        if event.get('amountMinor',0)>0 and (kind in ('ShopPurchase','PurchaseCollected','WholesaleSale') or
                                              kind=='DeliveryReceived' and entity in self.delivery):
            actor=ident(event['actorId'])
            seller,buyer=(actor,int(event['reasonCode'])) if kind=='WholesaleSale' else (actor,self.delivery[entity]) if kind=='DeliveryReceived' else (
                self.stalls.get(str(event.get('reasonCode'))) if kind=='ShopPurchase' else self.sellers.get(entity),actor)
            self.links[self.start.get(seller,'unknown'),self.start.get(buyer,'unknown')]+=event['amountMinor']
        if kind not in CHANNEL and kind not in ('ProductionCompleted', 'ImportPurchased'):
            return
        item = event['itemId']
        minor = event.get('amountMinor', 0)
        if kind == 'ImportPurchased':
            self.imports[ident(event['actorId'])] += minor
            self.by_item[item] += minor
            return
        if len(self.by_product[item]) != 1:
            if kind in CHANNEL:
                self.unknown[item] += minor
            return
        sector, = self.by_product[item]
        if kind == 'ProductionCompleted':
            self.goods[sector][item] += event['quantity']
            self.first[sector].setdefault('firstOutput', event['tick'])
        elif minor > 0:
            channel = 'local' if kind == 'DeliveryReceived' and entity in self.delivery else CHANNEL[kind]
            self.receipts[sector][channel] += minor
            self.first[sector].setdefault('firstPaid', event['tick'])

    def report(self, diag, opening, complete, participants=()):
        if not self.ready or not complete or not self.by_product:
            return {}
        tick=self.state.get('tick')
        if tick is None:
            return {}
        if diag.get('tick') != tick:
            diag={}
        windows = (diag.get('industrial') or {}).get('windows', [])
        full = bool(windows) and diag.get('startingTick') == 0 and diag.get('observedTicks') == diag['tick'] and not diag.get('legacyThrough')
        support = {p['actorId']: p for p in (opening or {}).get('people', [])} if opening.get('tick') == tick else {}
        capitals = {p['actor']: p['capital']['totalMinor'] for p in diag.get('participants', []) if p.get('capital')}
        for person in participants:
            capitals.setdefault(person['actor'], person.get('capitalMinor'))
        grants = Counter()
        for payment in diag.get('payments') or []:
            if payment['reason'] in GRANTS:
                grants[payment['to']] += payment['minor']
        owners, sectors = [], []
        for actor, start in sorted(self.start.items()):
            stats = Counter()
            for window in windows:
                amounts = window['actors'].get(str(actor), {})
                for key in ('incomeMinor','spendingMinor','investmentMinor','machineUnits','importsMinor','productSalesMinor'):
                    stats[key] += amounts.get(key, 0)
            aid = support.get(actor, {})
            cash = grants['actor-'+str(actor)] if diag.get('payments') and full else aid.get('grantCashMinor')
            material = aid.get('grantGoodsMinor')
            capital = capitals.get(actor)
            owners.append(dict(actor=actor, start=start, capitalMinor=capital, importMinor=self.imports[actor],
                               investmentMinor=stats['investmentMinor'] if full else None,
                               machineUnits=stats['machineUnits'] if full else None, cashSupportMinor=cash, goodsSupportMinor=material,
                               operatingMinor=stats['incomeMinor']-stats['spendingMinor']+stats['investmentMinor']-cash
                               if full and cash is not None else None,
                               lessSupportMinor=capital-cash-material if None not in (capital, cash, material) else None))
        for row in INDUSTRIES:
            sector = row['industryId']
            plants = [e for e in self.state.get('enterprises', []) if self.plants.get(ident(e['id'])) == sector]
            active = sum(any(w['enabled'] and w['staff'] > 0 for w in e.get('workshops') or [e]) for e in plants)
            jobs = sum(w['staff'] for e in plants for w in e.get('workshops') or [e])
            lines = [u for u in diag.get('units', []) if u['kind']=='workshop' and self.plants.get(u['enterprise']) == sector]
            causes = Counter()
            for u in lines:
                causes.update((u.get('idle') or {}).get('byReason') or {k:v for k,v in u['ticksByReason'].items() if k!='Working'})
            total = sum(sum(u['ticksByReason'].values()) for u in lines)
            work = sum(u['advancedTicks'] for u in lines)
            cohort = [o for o in owners if o['start'] == sector]
            def sum_of(key):
                return sum(o[key] for o in cohort) if all(o[key] is not None for o in cohort) else None
            receipt = self.receipts[sector]
            sectors.append(dict(id=sector, name=row['name'], available=sector in self.enabled, starters=len(cohort),
                plants=len(plants), active=active, stopped=len(plants)-active, closed=self.closed[sector], jobs=jobs,
                output=dict(self.goods[sector]), units=sum(self.goods[sector].values()), salesMinor=sum(receipt.values()),
                channels=dict(receipt), firstOutput=self.first[sector].get('firstOutput'), firstPaid=self.first[sector].get('firstPaid'),
                lineTicks=total if full else None, advanced=work if full else None,
                utilizationPct=round(100*work/total, 2) if total and full else None, idle=dict(causes) if full else None,
                medianMinor=median(o['capitalMinor'] for o in cohort) if cohort and sum_of('capitalMinor') is not None else None,
                **{k:sum_of(k) for k in ('capitalMinor','operatingMinor','importMinor','investmentMinor','cashSupportMinor',
                                          'goodsSupportMinor','machineUnits','lessSupportMinor')}))
        links=[dict(seller=a,buyer=b,paidMinor=v) for (a,b),v in sorted(self.links.items())]
        receipts=self.trading.report(self.start,tick)
        sales=sum(s['salesMinor'] for s in sectors)+sum(self.unknown.values())
        return dict(version=1, tick=tick, **(dict(activity=self.activity.result()) if self.activity else {}), rows=sectors, owners=owners, imports=dict(self.by_item), links=links,
                    otherSales=dict(self.unknown), receipts=receipts, market=diag.get('market'),
                    marketSummary=market_summary(receipts, sales, diag))


def tables(result):
    if not result:
        return []
    def money(value):
        return '—' if value is None else f'{value/100:.2f}'
    product, business, factories = [], [], []
    for r in result['rows']:
        product.append([r['name'], 'да' if r['available'] else 'нет', r['starters'], r['units'], money(r['salesMinor']),
                        *[money(r['channels'].get(k, 0)) for k in ('capitalSales','residents','local','municipal','regional')],
                        r['firstOutput'], r['firstPaid']])
        factories.append([r['name'],r['plants'],r['active'],r['stopped'],r['closed'],r['jobs'],r['utilizationPct'],
                          ', '.join(f'{k} × {v}' for k,v in sorted((r['idle'] or {}).items(), key=lambda p:-p[1])[:3]) or '—'])
        business.append([r['name'],*[money(r[k]) for k in ('importMinor','investmentMinor','operatingMinor','capitalMinor',
                        'medianMinor','cashSupportMinor','goodsSupportMinor','lessSupportMinor')],r['machineUnits']])
    names={r['id']:r['name'] for r in result['rows']}
    links=[[names.get(r['seller'],'—'),names.get(r['buyer'],'—'),money(r['paidMinor'])] for r in result['links']]
    sections=[
        dict(title='Отрасли промышленности · выпуск и оплата', headers=['Отрасль','Старт','Владельцы','Выпуск','Сбыт',
             'Столица','Жители','Бизнес','Город','Регион','Выпуск t','Оплата t'], rows=product,
             note='Отрасль определяется по продукту. Выручка в монетах до налога. Товар с неоднозначным происхождением учитывается отдельно.'),
        dict(title='Производственные предприятия', headers=['Отрасль','Всего','Со штатом','Без работы','Снесено','Занято','Загрузка, %','Простои, тики'], rows=factories,
             note='По типу здания. Действует хотя бы одна включённая линия с персоналом на последнем тике. Загрузка учитывает продвижение всех линий за период.'),
        dict(title='Финансы по стартовой специализации', headers=['Владельцы','Импорт','Вложения','Поток','Капитал','Медиана',
             'Помощь деньгами','Товарами','Капитал за вычетом помощи','Машинная добыча'], rows=business,
             note='Каждый владелец входит один раз. Поток исключает инвестиционные платежи и денежные гранты. Вычет помощи из капитала даёт оценку чувствительности. Суммы в монетах, добыча в единицах.')]
    if links:
        sections.append(dict(title='Оплаченные связи между стартовыми отраслями', headers=['Продавец','Покупатель','Монеты'],
            rows=links, note='По специализации при старте. Отражается оплата, включая ещё не забранный товар.'))
    market=result.get('market')
    if market:
        grouped=Counter()
        for row in market['counts']:
            grouped[row['goal'],row['stage']]+=row['count']
        funnel=[]
        for key,label in (('PublishNeed','Публикация заявки'),('Trial','Пробная партия'),('OpenShelf','Открытие полки'),('StockShelf','Пополнение'),('BuyLocal','Местная закупка'),('BuyImport','Импорт')):
            if not any(k==key for k,_ in grouped):
                continue
            reasons=', '.join(f'{stage} × {count}' for (k,stage),count in sorted(grouped.items())
                              if k==key and stage not in ('Candidate','Chosen','Listed','FreeSlot','Available'))
            funnel.append([label,grouped[key,'Candidate'],grouped[key,'Chosen'],reasons or '—'])
        if funnel:
            sections.append(dict(title='Лавки и закупки · выбор действий', headers=['Действие','Кандидаты','Выбрано','Условия и отказы'],
                rows=funnel, note=f"V2–V5 после t{market['fromExclusive']}. Один выбор может потребовать нескольких команд. "
                    f"Пропущено наблюдений при достижении лимита {market['omitted']}."))
    return research_activity.tables(result.get('activity'))+sections+trading_tables(receipts=result.get("receipts"), traders=(market or {}).get("traders"),
                                   summary=result.get("marketSummary"))

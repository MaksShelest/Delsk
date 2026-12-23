"""Сверка торговли. Для незавершённых опытов доступен последний целый срез Runner."""
from collections import Counter, defaultdict


class Receipts:
    def __init__(self):
        self.by_pair = defaultdict(Counter)
        self.pending = {}
        self.open = set()
        self.offers = self.changes = 0

    def observe(self, event, stalls, actor):
        kind = event.get('type')
        item = event.get('itemId')
        ref = event.get('entityId')
        units = event.get('quantity', 0)
        if kind == 'ShelfChanged':
            key = (ref, item)
            if event.get('reasonCode') == 'Open':
                if key in self.open:
                    self.changes += 1
                else:
                    self.open.add(key)
                    self.offers += 1
            else:
                self.open.discard(key)
        elif kind == 'ShopPurchase' and units > 0:
            seller = stalls.get(str(event.get('reasonCode')))
            pair = seller, actor, item
            self.by_pair[pair].update(paid=event['amountMinor'], units=units, orders=1)
            if ref is not None:
                self.pending[ref] = pair, units, event.get("tick")
        elif kind == 'GoodsCollected' and ref in self.pending:
            pair, remaining, placed = self.pending[ref]
            if actor != pair[1] or item != pair[2] or not 0 < units <= remaining:
                raise ValueError('Выдача не соответствует оплаченному чеку')
            self.by_pair[pair]['collected'] += units
            if placed is not None and event.get('tick') is not None:
                age=event['tick']-placed
                if age<0:
                    raise ValueError('Выдача предшествует покупке')
                c=self.by_pair[pair]
                c['unitTicks']+=age*units
                c['dated']+=units
                c['longest']=max(c['longest'],age)
            if remaining == units:
                del self.pending[ref]
                self.by_pair[pair]['fulfilled'] += 1
            else:
                self.pending[ref] = pair, remaining-units, placed

    def report(self, start, tick=None):
        oldest={}
        for pair,_,placed in self.pending.values():
            if placed is not None and tick is not None:
                oldest[pair]=max(oldest.get(pair,0),tick-placed)
        links = [dict(seller=a, buyer=b, item=item, source=start.get(a), destination=start.get(b),
                      purchases=c['orders'], units=c['units'], minor=c['paid'],
                      collected=c['collected'], fulfilled=c['fulfilled'],
                      waitUnitTicks=c['unitTicks'] if c['dated']==c['collected'] else None,
                      longestWait=c['longest'] if c['dated'] and c['dated']==c['collected'] else None,
                      remaining=c['units']-c['collected'],oldest=oldest.get((a,b,item)))
                 for (a,b,item),c in self.by_pair.items()]
        return dict(links=links, offers=self.offers, changes=self.changes, open=len(self.open),
                    sellers=len({r['seller'] for r in links}), buyers=len({r['buyer'] for r in links}),
                    pairs=len({(r['seller'],r['buyer']) for r in links}))


def snapshot(point):
    if not point or not point.get('trading'):
        return {}
    sample = dict(tick=point['tick'], **point['trading'])
    if point.get('ownerHaul'):
        sample['ownerHaul'] = point['ownerHaul']
    return sample


def market_summary(receipts, sales, diag):
    """События относятся ко всему прогону, выборка полок к указанному окну диагностики."""
    paid = sum(row['minor'] for row in receipts['links'])
    values = dict(offers=receipts['offers'], priceChanges=receipts['changes'],
                  pairs=receipts['pairs'], sellers=receipts['sellers'], buyers=receipts['buyers'],
                  sharePct=round(100*paid/sales, 2) if sales else None)
    if diag.get('shops') is not None:
        shelves = [l for shop in diag['shops'] for l in shop['shelves'] if l['shelf']['open']]
        values.update(shops=len(diag['shops']), opened=len(shelves),
                      stocked=sum(l['units'] > 0 for l in shelves), units=sum(l['units'] for l in shelves))
    market = diag.get('market')
    if market and not market.get('omitted'):
        stock = Counter()
        for row in market['counts']:
            if row['goal'] == 'ShelfSample':
                stock[row['stage']] += row['count']
        if stock.total():
            values.update(sampleStart=market['fromExclusive'], emptyPct=round(100*stock['Empty']/stock.total(), 2),
                          emptyShelfTicks=stock['Empty']*market['interval'])
    return values


def trading_tables(sample=None, receipts=None, traders=None, summary=None):
    sections = []
    if sample:
        headers = [('needs','Заявки'),('funded','С резервом'),('expired','Истекли'),('cancelled','Отменены'),
                   ('purchases','Оплаты'),('units','Куплено, шт.'),('collected','Выдано, шт.'),
                   ('turnover','Оборот'),('imports','Импорт'),('exports','Столица'),('started','Пробы'),
                   ('completed','Завершены'),('success','Успешны'),('result','Эффект проб')]
        sections.append(dict(title='Внутренний рынок · t'+str(sample['tick']),
            headers=[title for _,title in headers],
            rows=[[f"{sample[k]/100:.2f}" if k in ('turnover','imports','exports','result') else sample[k] for k,_ in headers]],
            note='Накоплено к указанному тику. Оборот лавок между владельцами и внешние платежи в монетах. Эффект проб учитывает оценку времени и альтернативного сбыта.'))
    if sample and (h := sample.get('ownerHaul')):
        def ratio(a, b, scale=1):
            return round(scale*h[a]/h[b], 2) if h[b] else '—'
        sections.append(dict(title='Рейсы владельцев · t'+str(sample['tick']), headers=['Показатель','Значение'],
            rows=[['Завершено / несколько операций',f"{h['trips']} / {h['combined']}"],
                  ['Остановки / операции',f"{h['stops']} / {h['tasks']}"],['Операций за рейс',ratio('tasks','trips')],
                  ['С грузом после выдачи / пустые возвраты',f"{h['backhauls']} / {h['emptyReturns']}"],
                  ['Объём при выезде, %',ratio('volume','capacity',100)],['С учётом пути, %',ratio('work','potential',100)],
                  ['Пустой пробег, %',ratio('empty','distance',100)],['Единиц на гружёном плече',ratio('units','loadedLegs')],
                  ['Единиц на всех плечах',h['units']],['Смешанные / менее половины',f"{h['mixed']} / {h['small']}"],
                  ['Движение / погрузка / выгрузка, тики',f"{h['moves']} / {h['loadTicks']} / {h['unloadTicks']}"],
                  ['С открытым договором, тики',h['contractTicks']],['NoPath / перестроения пути',f"{h['noPath']} / {h['replans']}"],
                  ['Отказы команд',', '.join(f'{k} × {v}' for k,v in sorted(h.get('failures',{}).items())) or '—'],
                  ['Рейсы без операций / повтор первой точки',f"{h['tripsWithoutTask']} / {h['repeatedStops']}"]],
            note='Рейс от производства до возвращения. Успешные операции вне предприятия. Груз учитывается на каждом плече, расстояние по осям сетки. Период договора пересекается с движением.'))
    if sample and sample.get('enterprise'):
        rows=sample['enterprise']
        counts=Counter()
        causes=Counter()
        for row in rows:
            counts.update(row['stats'])
            causes.update(row.get('elsewhere') or {})
        eligible=sum(causes[k] for k in ('AtInput','InHand','ReviewHaul'))
        sections.append(dict(title='V8–V9 · Управление предприятием и торговля',
            headers=['Показатель','Значение'],
            rows=[['Владелец свободен, наблюдений',counts['idle']],
                  ['Самый долгий период без прогресса, тики',max(x['stats']['longest'] for x in rows)],
                  ['Эпизоды / пересмотры / возобновление работы',f"{counts['episodes']} / {counts['reviews']} / {counts['recovered']}"],
                  ['Блокировки / ожидание после пересмотра',f"{counts['blocked']} / {counts['waiting']}"],
                  ['Повторные отказы движения',counts['repeated']],
                  ['Ожидают выдачи, чеков / единиц',f"{counts['pending']} / {counts['pendingUnits']}"],
                  ['Наибольший наблюдавшийся возраст покупки',max(x['stats']['maxAge'] for x in rows)],
                  ['Выбрано своих перевозок / пополнений до исчерпания',f"{counts['ownLoads']} / {counts['early']}"],
                  ['Открыто позиций / с товаром',f"{sum(x['open'] for x in rows)} / {sum(x['stocked'] for x in rows)}"],
                  ['Испробовано / регулярных позиций по владельцам',f"{sum(x['tested'] for x in rows)} / {sum(x['regular'] for x in rows)}"],
                  ['Отложено повторов / ротаций',f"{counts['avoidedRepeat']} / {counts['rotations']}"],
                  ['Активных лавок',sum(x['stocked']>0 for x in rows)],
                  ['Повторные пробы / без новых условий',f"{counts['retested']} / {counts['unchanged']}"],
                  ['Успешные пробы / совместные выкладки',f"{counts['promoted']} / {counts['jointLots']}"],
                  ['Встречные сроки при занятости',counts['delayed']],
                  ['Сырьё в другом месте / требуется проверка пути',f"{causes.total()} / {eligible}" if causes else '—']],
            note='Последняя строка относится к текущему промышленному окну до 1000 тиков. Комплект и свободный владелец ещё не доказывают предотвратимость. Прогресс после пересмотра измерен по факту работы или поступления.'))
    if sample and sample.get('adaptive'):
        stats = Counter()
        for row in sample['adaptive']:
            stats.update(row['stats'])
        sold=sum(row.get('shelfSold',0) for row in sample['adaptive'])
        stock=sum(row.get('shelfUnitTicks',0) for row in sample['adaptive'])
        turns=round(sold*sample['tick']/stock,2) if stock else '—'
        def per_sample(key):
            return round(stats[key]/stats['samples'],2) if stats['samples'] else '—'
        sections.append(dict(title='Торговля и логистика V7',headers=['Показатель','Значение'],
            rows=[['Планы с совмещением / доп. задачи / пропуски',f"{stats['combined']} / {stats['extraDone']} / {stats['skipped']}"],
                  ['Перепланирования',stats['replanned']],['Прогноз экономии пути, тики',stats['savedEstimate']],
                  ['Резерв производства / страховой',f"{per_sample('reserve')} / {per_sample('safety')}"],
                  ['Обязательства / развитие / излишек',f"{per_sample('committed')} / {per_sample('development')} / {per_sample('surplus')}"],
                  ['Дефициты в срезах / изменения запаса',f"{stats['lacking']} / {stats['adapted']}"],
                  ['Пустая полка / в наличии, тики',f"{stats['emptyTicks']} / {stats['inStockTicks']}"],
                  ['Пополнения заранее / единицы / затем продано',f"{stats['refilled']} / {stats['placed']} / {stats['soldAfter']}"],
                  ['Остаток без продаж за окно',stats['stale']],
                  ['Оборотов полочного запаса за период ≈',turns],
                  ['Отказ по цене времени, затратам или сроку',stats['declined']],
                  ['Предложено отложить / ускорить',f"{stats['deferredOffers']} / {stats['urgentOffers']}"],
                  ['Предложенная доплата, мон.',f"{stats['urgentPremium']/100:.2f}"],
                  ['Закрытые поставки с оценкой',stats['settled']],
                  ['Прогноз валовой оплаты / получено, мон.',f"{stats['forecastGross']/100:.2f} / {stats['receivedGross']/100:.2f}"],
                  ['Прогноз срока / прошло, тики',f"{stats['expectedTicks']} / {stats['elapsedTicks']}"],
                  ['Оценка стоимости времени, мон.',f"{stats['opportunityMinor']/100:.2f}"]],
            note='Запасы в единицах на срез владельца. Обороты по наблюдаемым позициям равны проданным единицам, делённым на средний остаток по выборке. Сроки и оплата суммируются по сопоставленным заказам. Доплата предложения и стоимость времени не являются проводками.'))
    if summary:
        columns = [('offers','Открытий'), ('priceChanges','Обновлений'), ('pairs','Пар'),
                   ('sellers','Продавцов'), ('buyers','Покупателей'), ('sharePct','Доля сбыта, %'),
                   ('shops','Лавок'), ('opened','Открыто'), ('stocked','С товаром'), ('units','Остаток'),
                   ('emptyPct','Пустых, %'), ('emptyShelfTicks','Без товара, тики ≈')]
        sections.append(dict(title='Доступность товара в лавках',
            headers=[title for _,title in columns],
            rows=[[summary[k] if summary.get(k) is not None else '—' for k,_ in columns]],
            note='Доля покупок предпринимателей в лавках от оплаченного сбыта. Остатки на конец периода. '
                 + (f"Пустые полки оценены по выборке после t{summary['sampleStart']}, время суммируется по полкам."
                    if 'sampleStart' in summary else 'Выборка пустых полок отсутствует или неполна.')))
    if receipts and receipts['links']:
        pairs=receipts['links']
        handed=sum(p['collected'] for p in pairs)
        paid=sum(p['units'] for p in pairs)
        available=handed and all(p.get('waitUnitTicks') is not None for p in pairs)
        mean=round(sum(p['waitUnitTicks'] for p in pairs)/handed,2) if available else '—'
        oldest=max((p['oldest'] for p in pairs if p.get('oldest') is not None),default='—')
        longest=max((p['longestWait'] for p in pairs if p.get('longestWait') is not None),default='—')
        sections.append(dict(title='Получение покупок в лавках',headers=['Показатель','Значение'],
            rows=[['Получено единиц, %',round(100*handed/paid,2) if paid else '—'],
                  ['Среднее ожидание единицы / максимум, тики',f'{mean} / {longest}'],
                  ['Осталось получить / возраст старейшего чека',f'{paid-handed} / {oldest}']],
            note='Возраст при выдаче берётся из событий оплаты и получения. Остатки учтены отдельно.'))
        sections.append(dict(title='Торговля между предпринимателями',
            headers=['От №','К №','Товар','Оплаты','Куплено','Выдано','Закрыто чеков','Монеты'],
            rows=[[r['seller'],r['buyer'],r['item'],r['purchases'],r['units'],r['collected'],r['fulfilled'],
                   f"{r['minor']/100:.2f}"] for r in receipts['links']],
            note=f"Пар {receipts['pairs']}, продавцов {receipts['sellers']}, покупателей {receipts['buyers']}. Платёж учтён один раз. Выдача включает частичные отгрузки."))
    if traders:
        rows = []
        for t in traders:
            s = t['stats']
            rows.append([t['actor'],t['style'],s['restocked'],s['started'],s['completed'],s['success'],s['noSales'],
                         s['trialUnits'],s['trialSold'],s['markdowns'],s['repeat'],s['regular'],s['compared'],s['localBetter'],
                         f"{s['trialResult']/100:.2f}"])
        sections.append(dict(title='Продажи и пробы V5',rows=rows,
            headers=['№','Стиль','Пополнения','Пробы','Итоги','Успех','Без продаж','В пробе','Продано','Уценки',
                     'Повторы','К пополнению','Сравнения','Местный дешевле','Эффект'],
            note='Пополнение подтверждено запасом или продажей. Сравнения учитывают время, доступный объём и оценку перевозки. Эффект в монетах, включая стоимость времени.'))
        def average(stats, field, count, factor=1):
            return f"{stats[field]/(stats[count]*factor):.2f}" if stats[count] else '—'
        sections.append(dict(title='Экономика пополнений и закупок V5',
            headers=['№','До первой продажи, тики','Выручка проб','Затраты проб ≈','Снятия','Прерывания',
                     'Местная цена ≈','Импортная цена ≈'],
            rows=[[t['actor'],average(s,'timeToSale','withSales'),f"{s['trialGross']/100:.2f}",
                   f"{s['trialExpense']/100:.2f}",s['withdrawn'],s['interrupted'],
                   average(s,'localDelivered','compared',100),average(s,'importDelivered','compared',100)]
                  for t in traders for s in [t['stats']]],
            note='Время усреднено по пополнениям с продажей. Выручка и оценка затрат только по закрытым пробам. '
                 'Цены в монетах за единицу с доставкой усреднены по сравнениям доступных вариантов, включая повторные оценки.'))
    return sections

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
                self.pending[ref] = pair, units
        elif kind == 'GoodsCollected' and ref in self.pending:
            pair, remaining = self.pending[ref]
            if actor != pair[1] or item != pair[2] or not 0 < units <= remaining:
                raise ValueError('Выдача не соответствует оплаченному чеку')
            self.by_pair[pair]['collected'] += units
            if remaining == units:
                del self.pending[ref]
                self.by_pair[pair]['fulfilled'] += 1
            else:
                self.pending[ref] = pair, remaining-units

    def report(self, start):
        links = [dict(seller=a, buyer=b, item=item, source=start.get(a), destination=start.get(b),
                      purchases=c['orders'], units=c['units'], minor=c['paid'],
                      collected=c['collected'], fulfilled=c['fulfilled'])
                 for (a,b,item),c in self.by_pair.items()]
        return dict(links=links, offers=self.offers, changes=self.changes, open=len(self.open),
                    sellers=len({r['seller'] for r in links}), buyers=len({r['buyer'] for r in links}),
                    pairs=len({(r['seller'],r['buyer']) for r in links}))


def snapshot(point):
    if not point or not point.get('trading'):
        return {}
    return dict(tick=point['tick'], **point['trading'])


def trading_tables(sample=None, receipts=None, traders=None):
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
    if receipts and receipts['links']:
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
    return sections

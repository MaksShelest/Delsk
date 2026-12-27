"""Экономика E6.11. Сопоставление проводок и событий без сложения двух сторон оплаты."""
from collections import defaultdict, Counter


PAYMENTS = {'ShopPurchase': 'shop', 'WholesalePayment': 'wholesale',
            'PickupPayment': 'pickup', 'DeliveryPayment': 'delivery'}


class BusinessAudit:
    def __init__(self):
        self.events = defaultdict(list)
        self.pairs = defaultdict(Counter)
        self.items = defaultdict(Counter)
        self.substitution = defaultdict(Counter)
        self.contracts = set()
        self.unknown = Counter()
        self.imports = []

    def event(self, row, actor):
        kind = row.get('type')
        if kind not in ('ShopPurchase', 'WholesaleSale', 'ImportPurchased', 'DeliveryReceived',
                        'ProductionCompleted', 'PurchaseCollected') or not actor:
            return
        tick = row['tick']
        bucket = max(0, tick-1)//10000*10000
        item = row.get('itemId')
        qty = row.get('quantity', 0)
        if kind == 'ProductionCompleted':
            self.substitution[bucket, actor, item]['produced'] += qty
            return
        if kind == 'ImportPurchased':
            sub = self.substitution[bucket, actor, item]
            sub.update(imported=qty, importMinor=row['amountMinor'])
            self.imports.append((tick, actor, item, qty, row['amountMinor'], row.get('commandId')))
            return
        if not row.get('amountMinor'):
            return
        code = {'ShopPurchase': 'ShopPurchase', 'WholesaleSale': 'WholesalePayment',
                'DeliveryReceived': 'DeliveryPayment', 'PurchaseCollected': 'PickupPayment'}[kind]
        key = tick, code, actor, row['amountMinor']
        self.events[key].append((item, qty, row.get('entityId'), row.get('reasonCode')))

    def payment(self, row, accounts):
        code = row['reason'].split(':')[0]
        if code not in PAYMENTS or row['amountMinor']<=0:
            return
        buyer = accounts.get(row['debitAccount']['value'])
        seller = accounts.get(row['creditAccount']['value'])
        if not buyer or not seller or buyer == seller:
            return
        tick, minor = row['tick'], row['amountMinor']
        actor = buyer if code in ('ShopPurchase','PickupPayment') else seller
        choices = self.events.get((tick, code, actor, minor), [])
        hit = next((i for i, x in enumerate(choices) if code!='WholesalePayment' or str(buyer)==x[3]), None)
        if hit is None:
            self.unknown[code] += minor
            item, qty, ref = '?', 0, None
        else:
            item, qty, ref, _ = choices.pop(hit)
        interval = max(0, tick-1)//10000*10000
        channel = PAYMENTS[code]
        new = channel=='wholesale' and ref is not None and ref not in self.contracts
        if new:
            self.contracts.add(ref)
        self.pairs[interval, seller, buyer, item, channel].update(
            payments=1, units=qty, minor=minor, firstPaidContracts=int(new))
        self.items[interval, item, channel].update(payments=1, units=qty, minor=minor, firstPaidContracts=int(new))
        self.substitution[interval, buyer, item].update(bought=qty, localMinor=minor)

    def tables(self, sectors):
        def stats(time, item, channel, c):
            return dict(start=time, end=time+10000, item=item, channel=channel,
                        payments=c['payments'], firstPaidContracts=c['firstPaidContracts'],
                        units=c['units'], minor=c['minor'])
        yield 'b2b-by-item', [stats(*key, c) for key, c in sorted(self.items.items())]
        yield 'b2b-by-pair', [
            dict(**stats(time, item, channel, c), seller=seller, buyer=buyer,
                 sellerOpening=sectors.get(seller,''), buyerOpening=sectors.get(buyer,''))
            for (time,seller,buyer,item,channel), c in sorted(self.pairs.items())]
        yield 'import-substitution', [
            dict(start=time, end=time+10000, actor=actor, item=item,
                 produced=c['produced'], bought=c['bought'], imported=c['imported'],
                 localMinor=c['localMinor'], importMinor=c['importMinor'])
            for (time,actor,item), c in sorted(self.substitution.items())]

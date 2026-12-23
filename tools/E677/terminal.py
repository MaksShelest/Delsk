"""Восстановление цены и свободного остатка импорта в момент оплаченной покупки."""
from collections import Counter


def offer(seed, rule, trade, basis, tick):
    # Та же целочисленная последовательность, что в Simulation.Core/CapitalTrade.cs.
    mask = (1 << 64)-1
    phase = seed ^ 14695981039346656037
    for ch in rule['itemId']:
        phase = ((phase ^ ord(ch))*1099511628211) & mask
    period = tick//rule['refreshTicks']
    closed = period > 0 and (period+phase) % trade['cyclePeriods'] < trade['shortagePeriods']
    draw = (phase+period*0x9E3779B97F4A7C15) & mask
    draw = ((draw ^ (draw >> 30))*0xBF58476D1CE4E5B9) & mask
    draw = ((draw ^ (draw >> 27))*0x94D049BB133111EB) & mask
    index = (draw ^ (draw >> 31)) % 201-100
    change = -((abs(index)*trade['priceSwingPercent'])//100)*(1 if index>0 else -1)
    markup = ((rule['unitPriceMinor']-basis)*trade['spreadPercent']+99)//100
    price = max(basis+1, ((basis+markup)*(100+change)+99)//100)
    return closed, price


class Terminal:
    def __init__(self, scenario, case, rows):
        self.case = case
        self.seed = int(case.split('-')[-1])
        rules = scenario['economy']['productionContent']
        self.trade = rules['trade']
        self.price = {x['id']:x['basePriceMinor'] for x in scenario['items']}
        self.goods = {x['itemId']:x for x in rules['imports']}
        self.left = Counter({k:v['package'] for k,v in self.goods.items()})
        self.rows = rows

    def observe(self,e):
        kind = e['type']
        if kind not in ('ImportRestocked','ImportStockRecalled','ImportPurchased','ShopPurchase'):
            return
        i = e['itemId']
        if i not in self.goods:
            assert kind == 'ShopPurchase'
            return
        q = e['quantity']
        closed, price = offer(self.seed, self.goods[i], self.trade, self.price[i], e['tick'])
        if kind=='ImportRestocked':
            assert closed == (e['reasonCode']=='ImportShortage')
            self.left[i] += q
        elif kind=='ImportStockRecalled':
            assert closed and self.left[i] == q
            self.left[i] = 0
        elif kind=='ImportPurchased':
            assert not closed and price*q==e['amountMinor'] and q<=self.left[i]
            self.left[i] -= q
        else:
            enough = not closed and self.left[i]>=q
            self.rows.append(dict(run=self.case,tick=e['tick'],seller=e['reasonCode'],buyer=e['actorId']['value'],
                item=i,units=q,gross=e['amountMinor'],available=self.left[i],closed=closed,price=price,
                avoided=price*q-e['amountMinor'] if enough else None))

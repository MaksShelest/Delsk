"""Сценарные калькуляции для экспортированного профиля DELSK. Суммы в сотых."""
from collections import Counter, defaultdict
from dataclasses import dataclass
from math import ceil
import csv
import json
from pathlib import Path

PACK = dict(bread=50, cheese=20, curd=20, cream=20, pastry=20, glass=20,
            spare=10, chip=10, board=5, controller=5, electronics=5)
GROUPS = dict(raw='wood milk grain beet stone sand iron_ore copper_ore bauxite quartz coal oil limestone',
              building='plank gravel glass concrete asphalt window cement bitumen',
              food='bread curd cheese cream pastry sugar flour', metal='copper wire steel steel_sheet beam aluminum',
              tech='chip board controller electronics')
TIERS = {1: (75, 85), 2: (100, 115), 3: (130, 140)}
SUPPLY = ('local', 'capital', 'gather', 'integrate', 'mixed')


def tier(item):
    if item in ('electronics', 'controller', 'motor', 'conveyor', 'board'):
        return 3
    if item in ('bread', 'milk', 'cheese', 'cream', 'curd', 'flour', 'sugar', 'gravel', 'plank',
                'coke', 'steel', 'copper', 'lubricant', 'bitumen'):
        return 1
    return 2


def pct(n, d):
    return round(100*n/d, 3) if d else None


def write(path, rows):
    with open(path, 'w', newline='') as f:
        rows = iter(rows)
        first = next(rows)
        writer = csv.DictWriter(f, fieldnames=first.keys(), lineterminator='\n')
        writer.writeheader()
        writer.writerow(first)
        writer.writerows(rows)


@dataclass
class Load:
    cash: float
    owner: float = 0
    alternative: float = 0
    route: str = ''
    machine: float = 0


class Chains:
    def __init__(self, profile, *, utilization=0.75, leg=12, shadow=2, cart=True):
        self.world = w = profile['world']
        rules = w['rules']
        self.industry = p = rules['industry']
        self.city = p['city']
        self.basket = {x['item']: x for x in self.city['consumer']['basket']}
        self.u, self.leg, self.shadow = utilization, leg, shadow
        self.price = {x['id']: x['basePriceMinor'] for x in w['items']}
        self.volume = {x['id']: x['unitVolume'] for x in w['items']}
        self.raw = {x['itemId'] for x in w['resources']}
        content = rules['productionContent']
        self.imports = {x['itemId']: x['unitPriceMinor'] for x in content['imports']}
        self.versions = {x['recipeId']: x for x in content['versions']}
        self.upgrades = content['modernizations']
        self.interval = rules['cityDemand']['periodTicks']
        self.wage = profile.get('npc', {}).get('baseWageMinor', w['logistics']['wageMinor'])
        supply=rules.get('enterpriseSupply') or {}
        with_cart=cart and supply.get('cartEnabled',False)
        self.capacity=supply['cartCapacity'] if with_cart else w['personalInventoryCapacity']
        self.cart=supply['cartPriceMinor'] if with_cart else 0
        self.hand = rules['handling']['personalVolumePerTick']
        self.products = defaultdict(list)
        self.next = defaultdict(list)
        self.plant = {}
        for plant in w['buildingTypes']:
            for level in plant['levels']:
                for key in [level['recipeId'], *level.get('additionalRecipeIds', [])]:
                    self.plant.setdefault(key, (plant, level))
        for r in w['recipes']:
            self.products[r['outputItem']].append(r)
            for x in r['inputs']:
                self.next[x['itemId']].append(r)

    def installation(self, r):
        v = self.versions[r['id']]
        plant, level = self.plant[v['baseRecipe']]
        return plant, level, v

    def invest(self, stages):
        return sum(x['priceMinor'] + sum(i['quantity']*self.price[i['itemId']] for i in x['materials'])
                   for x in stages)

    def operations(self, r):
        _, level, _ = self.installation(r)
        cycle = self.world['rules']['workshops']['cyclePercent']
        rate = (self.wage*10000 + cycle//2)//cycle
        t = r['fullStaffTicks']
        payroll = (rate*r['requiredStaff']*t+99)//100
        item = r['outputItem']
        k = level['level']
        pack = 0
        if self.industry['packaging'] and k >= 2 and item in PACK:
            pack = ceil(r['outputQuantity']*self.price['box']/PACK[item])
        parts = 0 if not self.industry['plantUse'] else sum(max(0, k-i)*self.price[x] for i, x in enumerate(('plank', 'steel', 'lubricant', 'spare')))
        wear = ceil(parts*t*(160+20/self.u)*self.industry['plantUse']/10000000)
        return payroll, r['energyPerBatchMinor'], pack, wear

    def trip(self, quantity, item):
        # Упаковки неделимы. Обработка округляется при каждой погрузке.
        size=self.volume[item]
        limit=self.capacity//size
        if not limit:
            raise ValueError(f'Товар {item} не помещается в грузовой инвентарь')
        trips,tail=divmod(quantity,limit)
        work=trips*ceil(limit*size/self.hand)+ceil(tail*size/self.hand)
        return 2*(trips+bool(tail))*self.leg, 2*work

    def source(self, item, q, mode, seen=()):
        """Сопоставляем альтернативы серийного выпуска. Дробные партии только в средней смете."""
        if item in seen or item not in self.volume or self.volume[item]>self.capacity:
            return None
        choices = []
        time = sum(self.trip(q, item))
        if mode in ('mixed', 'local') or (mode == 'gather' and item not in self.raw) or (
                mode == 'integrate' and item not in self.products):
            if item in self.price:
                choices.append(Load(self.price[item]*q, time, route='local'))
        if mode in ('mixed', 'capital') and item in self.imports:
            choices.append(Load(self.imports[item]*q, time, route='capital'))
        if mode in ('mixed', 'gather') and item in self.raw:
            choices.append(Load(0, time+q*self.world['harvestTicksPerUnit'], route='gather'))
        if mode in ('mixed', 'integrate'):
            for r in self.products.get(item, []):
                parts = self.components(r, mode, (*seen, item))
                if parts is None:
                    continue
                scale = q/r['outputQuantity']
                cash = (sum(self.operations(r)) + sum(x.cash for x in parts))*scale
                owner = sum(x.owner for x in parts)*scale + time
                choices.append(Load(cash, owner, q*self.bid(item)*(100-self.city['enterpriseTax'])/100,
                                    r['id']+'('+','.join(x.route for x in parts)+')',
                                    (r['fullStaffTicks']+sum(x.machine for x in parts))*scale))
        return min(choices, key=lambda x:x.cash+x.owner*self.shadow, default=None)

    def components(self, r, mode, seen):
        parts = [self.source(i['itemId'], i['quantity'], mode, seen) for i in r['inputs']]
        return None if None in parts else parts

    def bid(self, item):
        key = next((name for name, group in GROUPS.items() if item in group.split()), 'parts')
        return max(1, self.price[item]*self.industry[key+'Buy']//100)

    def channels(self, item):
        base = self.price[item]
        yield 'export', self.bid(item), self.city['enterpriseTax']
        if item in self.basket and item in self.imports:
            door = ceil(self.imports[item]*(100+self.industry['logisticsPercent'])/100)
            yield 'resident', min((base+door)//2,base*self.world['rules']['cityDemand']['pricePercent']//100), self.city['enterpriseTax']
        for channel in ('shop', 'direct'):
            yield channel, base, self.city.get('businessTax', self.city['enterpriseTax'])
        if self.next[item]:
            yield 'reuse', base, 0

    def rows(self, observed=None):
        for r in self.world['recipes']:
            plant, level, version = self.installation(r)
            stages = plant['levels'][:level['level']]
            opening = self.invest(stages)
            machinery = self.invest([x for x in self.upgrades if x['version']<=version['version']])
            fixed = opening + machinery + self.cart + self.world['plotPriceMinor']*len(level.get('footprint', plant['footprint']))
            pay, energy, pack, wear = self.operations(r)
            item, q = r['outputItem'], r['outputQuantity']
            k = tier(item)
            for mode in SUPPLY:
                parts = self.components(r, mode, (item,))
                if parts is None:
                    continue
                material = sum(x.cash for x in parts)
                process = pay+energy+pack+wear+material
                busy = r['fullStaffTicks']+sum(x.machine for x in parts)
                for channel, price, rate in self.channels(item):
                    if channel!='reuse' and self.volume[item]>self.capacity:
                        continue
                    route, handling = self.trip(q, item) if channel != 'reuse' else (0, 0)
                    owner = sum(x.owner for x in parts)+route+handling
                    duration = max(busy/self.u, owner)
                    time_cost = owner*self.shadow
                    cost = process+time_cost
                    gross = q*price
                    tax = gross*rate//100
                    cash = gross-tax-process
                    margin = cash-time_cost
                    # Окупаемость только при подтверждённом объёме. Распределение рынка не гарантировано.
                    sales = (observed or {}).get((item, channel), 0)
                    sold = min(sales, 1000*q/duration)
                    gain = margin*sold/q
                    variable=(process+(owner-route-handling)*self.shadow)/q
                    reuse=channel=='reuse'
                    minimum=None if reuse else next((n for n in range(1,q+1)
                        if n*price-n*price*rate//100>n*variable+sum(self.trip(n,item))*self.shadow),None)
                    yield dict(recipe=r['id'], item=item, industry=plant['id'], tier=k, version=version['version'],
                               level=level['level'], technology=version['technologyLevel'], capacity=level['outputCapacity'],
                               slots=level['workshopSlots'], opening=opening, equipment=machinery, cart=self.cart,
                               carry=self.capacity, fixed=fixed, supply=mode,
                               inputs='+'.join(f"{i['quantity']} {i['itemId']}" for i in r['inputs']),
                               path='+'.join(x.route for x in parts), inputCost=round(material,2),
                               foregone=round(sum(x.alternative for x in parts),2), payroll=pay, energy=energy,
                               boxes=pack, maintenance=wear, ticks=r['fullStaffTicks'], duration=round(duration,2),
                               idle=round(duration-busy,2), units=q, base=self.price[item], terminal=self.imports.get(item),
                               channel=channel, price=price, handling=handling, travel=route, owner=round(owner,2),
                               freightCash=0, timeCost=round(time_cost,2), working=round(process,2),
                               unit=round(process/q,3), full=round(cost/q,3), gross=0 if reuse else gross, tax=tax,
                               cashProfit=None if reuse else round(cash,2), productionPct=None if reuse else pct(cash,process),
                               profit=None if reuse else round(margin,2), fullPct=None if reuse else pct(margin,cost),
                               salesPct=None if reuse else pct(margin,gross), capitalPct=None if reuse else pct(margin,fixed+process),
                               per1000=None if reuse else round(margin*1000/duration,2),
                               per100=None if reuse or not owner else round(margin*100/owner,2),
                               breakEven=ceil(cost*100/(q*(100-rate))), minLot=None if reuse else minimum,
                               sellToCover=ceil(cost*100/(price*(100-rate))), observedPer1000=round(sales,3),
                               paybackFloor=ceil(1000*fixed/gain) if gain>0 and not reuse else None,
                               avoidedPurchase=round(gross-cost,2) if reuse else None)


def generate(profile, sales, target, *, prefix='market-13-fast-', seeds=(42,100,101), ticks=6000):
    target=Path(target)
    target.mkdir(exist_ok=True,parents=True)
    observed = Counter()
    channels = dict(DeliveryReceived='direct', PurchaseCollected='direct', ShopRevenue='shop', CapitalSaleSettled='export', DurablePurchase='resident', ResidentPurchase='resident')
    with open(sales) as f:
        for x in csv.DictReader(f):
            if x['run'] in {f'{prefix}{s}' for s in seeds} and x['channel'] in channels:
                observed[x['item'],channels[x['channel']]] += int(x['units'])*1000/(ticks*len(seeds))
    data=json.loads(Path(profile).read_text())
    model=Chains(data)
    rows=list(model.rows(observed))
    manual={x['recipe']:x for x in Chains(data,cart=False).rows(observed)
            if x['channel']=='export' and x['supply']=='local'}
    write(target/'delivery.csv',(dict(recipe=x['recipe'],units=x['units'],handPct=manual.get(x['recipe'],{}).get('fullPct'),
        handTicks=manual.get(x['recipe'],{}).get('owner'),cartTicks=x['owner'],cartPct=x['fullPct'],fixed=x['fixed'],
        exportPayback=x['paybackFloor']) for x in rows if x['channel']=='export' and x['supply']=='local'))
    write(target/'standard.csv', (x for x in rows if x['channel']=='direct' and x['supply']=='local'))
    write(target/'paths.csv', (dict(recipe=x['recipe'],source=x['supply'],path=x['path'],unit=x['unit'],
                                     full=x['full'],foregone=x['foregone'],owner=x['owner'],exportPct=x['fullPct'],
                                     paybackFloor=x['paybackFloor']) for x in rows if x['channel']=='export'))
    write(target/'channels.csv', (dict(recipe=x['recipe'],channel=x['channel'],price=x['price'],gross=x['gross'],
            tax=x['tax'],profit=x['profit'],fullPct=x['fullPct'],minLot=x['minLot'],observed=x['observedPer1000'],
            paybackFloor=x['paybackFloor'],avoidedPurchase=x['avoidedPurchase']) for x in rows if x['supply']=='local'))


if __name__ == '__main__':
    import sys
    generate(*sys.argv[1:3], Path(sys.argv[3]))

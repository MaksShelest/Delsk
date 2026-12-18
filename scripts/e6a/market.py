"""E6.A. Проверка M1–M6 на полных экспортах Runner. Не запускает симуляцию."""
import argparse
import csv
import json
from collections import Counter, defaultdict
from pathlib import Path

# Только режим 1.7–1.8 с FreeTrade, без наследуемых аукционов и договоров.
TAXABLE = {'CapitalSettlement', 'ResidentPurchase', 'ShopPurchase', 'ProvincialOutputPurchase',
           'DeliveryPayment', 'PickupPayment'}
INFLOW = {'ShopPurchase', 'HarvestCompleted', 'EquipmentCycleCompleted', 'ProductionCompleted',
          'ProvincialSupplyDelivered', 'ImportPurchased', 'DemolitionMaterialRecovered'}
SALES = {'ShopRevenue', 'CapitalSaleSettled', 'ResidentPurchase', 'MunicipalFood', 'ProvincialOutputPurchased'}
USES = {'ProductionBatchStarted', 'MaintenanceUsed', 'BoxesUsed', 'ConstructionMaterialConsumed'}
OUTFLOW = SALES | USES | {'OverflowLost'}


def check(condition, *details):
    if not condition:
        raise ValueError(details)


def index(key):
    return key['value'] if isinstance(key, dict) else key


def jsonl(path):
    with path.open(encoding='utf-8-sig') as source:
        for line in source:
            yield json.loads(line)


def prices(settings, world):
    """Два условных сравнения затрат времени. Цены экспортных заявок берём из текущего мира."""
    profile = settings['economy']['world']
    rules = profile['rules']
    tax = rules['industry']['salesTax']
    basis = {i['id']: i['basePriceMinor'] for i in profile['items']}
    volume = {i['id']: i['unitVolume'] for i in profile['items']}
    imports = {i['itemId']: i for i in rules['productionContent']['imports']}
    swing = rules['productionContent']['trade']['priceSwingPercent']
    check(rules['productionContent']['trade']['spreadPercent'] == 100, 'spread')
    rcp = {r['outputItem']: r for r in profile['recipes'] if r['id'] in
           ['saw_planks', 'mill_flour', 'make_cheese', 'crush_stone', 'bake_bread']}
    raw = ['wood', 'grain', 'milk', 'stone']
    wage = settings['controllers'][1]['state']['settings']['baseWageMinor']
    cycle = rules['workshops']['cyclePercent']
    rate = (wage * 10000 + cycle // 2) // cycle
    movement = rules['movement']
    speed = movement['nominalSpeeds']['runningOffroad'] * movement['speedMultiplier']
    def ceil(n, d):
        return (n+d-1)//d

    def trip(edges):
        return 2 * ceil(edges * movement['speedDivisor'], speed)

    mining = {r['itemId']: (l, r['quantity']) for m in profile['equipmentTypes']
              for l in m['levels'][:1] for r in l['outputByResource']}
    for name in raw + list(rcp):
        ask = imports[name]['unitPriceMinor']
        lowest = max(basis[name] + 1, ceil(ask * (100-swing), 100))
        highest = ceil(ask * (100+swing), 100)
        bids = [g for p in world['capitalDemand']['periods'] for g in p['goods']
                if g['itemId'] == name and g['demandQuantity'] > 0]
        bid = sorted(b['unitPriceMinor'] for b in bids)[len(bids)//2]
        check(all(b['unitPriceMinor'] < lowest for b in bids), name, 'import arbitrage')
        # Вся партия должна поместиться на полке и в одной личной секции выдачи уровня I.
        q = min(12, 25 // volume[name])
        handling = ceil(q*volume[name], rules['handling']['personalVolumePerTick'])
        local = trip(12) + 2 * handling
        terminal = trip(18) + 2 * handling
        export = trip(18) + handling + profile['tradeWindowTicks']
        own = trip(30) + q*profile['harvestTicksPerUnit'] + handling if name in raw else None

        def net(price):
            return price*q - price*q*tax//100

        for v in [wage, 5*wage]:
            if name in rcp:
                recipe = rcp[name]
                time = recipe['requiredStaff'] * recipe['fullStaffTicks']
                batch = sum(x['quantity'] * basis[x['itemId']] for x in recipe['inputs'])
                batch += ceil(rate*time, 100) + recipe['energyPerBatchMinor']
                acquired = ceil(q * batch, recipe['outputQuantity'])
            else:
                acquired = v * own
            required = v*local + max(acquired, net(bid)-v*export)
            # Учитываем целые цены за единицу и округление налога с одного лота.
            minimum = max(1, ceil((required-1)*100+1, q*(100-tax)))
            check(net(minimum) >= required and net(minimum-1) < required, 'minimum')
            limit = (q*ask + v*(terminal-local))//q
            if own is not None:
                limit = min(limit, v*(own-local)//q)
            mechanized = machine_min = None
            if name in raw:
                level, per_cycle = mining[name]
                mechanized = ceil(q, per_cycle)*level['cycleTicks']*level['minimumCrew']*level['wageMinor']
                required = v*local + max(mechanized, net(bid)-v*export)
                machine_min = max(1, ceil((required-1)*100+1, q*(100-tax)))
            yield dict(item=name, machinePayroll=mechanized, machineMin=machine_min, valuePerTick=v, q=q, base=basis[name], minImport=lowest,
                       maxImport=highest, refImport=ask, exportUpperMedian=bid, exportMin=min(b['unitPriceMinor'] for b in bids),
                       exportMax=max(b['unitPriceMinor'] for b in bids),
                       totalBidQty=sum(b['demandQuantity'] for b in bids),
                       ownTicks=own, localTicks=local, importTicks=terminal, exportTicks=export,
                       sourceLot=acquired, sellerMin=minimum, buyerMax=limit, overlap=int(minimum <= limit))


def reconcile(directory, world, settings, diag, sc, tables):
    accounts = {index(r['id']): r for r in world['accounts']}
    numbers = {row['kind']: i for i, row in accounts.items()}
    wages, treasury = numbers['WagesSink'], numbers['Treasury']
    actor = {index(p['id']): index(p['accountId']) for p in world['participants']}
    balances = Counter({actor[p['id']]: p['cashMinor'] for p in sc['participants']})
    balances[treasury] = sc.get('startingTreasuryMinor', 0)
    check(sum(balances.values()) == world['initialMoneyMinor'], 'initial')
    flows, entries, reasons = Counter(), Counter(), Counter()
    inn = out = income = taxed = 0
    due = None
    carry = Counter()
    policy = settings['economy']['world']['rules']['industry']

    def label(number):
        return accounts[number]['kind'] if number else 'External'

    for row in jsonl(directory/'ledger.jsonl'):
        a, b = index(row['debitAccount']), index(row['creditAccount'])
        amount, reason = row['amountMinor'], row['reason']
        check(amount > 0 and a != b, row)
        if due is not None or reason == 'SalesTax':
            check(reason == 'SalesTax' and due == (a, b, amount, row['tick']), row, due)
            due = None
        if reason in TAXABLE:
            expected, carry[b] = divmod(amount*policy['salesTax'] + carry[b], 100)
            if expected:
                due = b, treasury, expected, row['tick']
            taxed += amount
        if a:
            balances[a] -= amount
            check(balances[a] >= 0, 'negative', row)
        else:
            inn += amount
        if b:
            balances[b] += amount
            if b == wages:
                income += amount
        else:
            out += amount
        k = label(a), label(b), reason.split(':')[0]
        flows[k] += amount
        entries[k] += 1
        reasons[k[-1]] += amount
    check(due is None, due)
    for i, row in accounts.items():
        check(balances[i] == row['balanceMinor'] == row['availableMinor'] + row['reservedMinor']
              and min(row['availableMinor'], row['reservedMinor']) >= 0, row, balances[i])
    check(inn == world['externalMoneyInMinor'] and out == world['externalMoneyOutMinor'], 'external')
    check(inn + world['initialMoneyMinor'] - out == sum(balances.values()), 'total')
    for (a, b, reason), amount in sorted(flows.items()):
        tables['ledger'].append(dict(debit=a, credit=b, reason=reason, amount=amount, entries=entries[a, b, reason]))
    city = diag['community'][-1]['city']
    data = city['data']
    check(city['income'] == income == balances[wages] + reasons['ResidentPurchase'], 'income')
    check(reasons['ResidentPurchase'] == city['paid'] == sum(data['spend']), 'resident')
    check(reasons['MunicipalFood'] == sum(data['procurement']), 'municipal')
    check(data['expired'] + sum(data['wallet']) + city['paid'] == city['funded'], 'funded')
    check(city['funded'] == income * sc['economy']['cityDemand']['wagePercent']//100, 'budget at period end')
    check(accounts[wages]['reservedMinor'] == sum(data['wallet']), 'holds')
    check(city['residents'] == city['privateJobs'] + sum(data['jobs']) + city['unemployed'], 'jobs')
    check(city['privateJobs'] == sum(g['headcount'] for g in world['employmentGroups']), 'private')
    check(city['tax'] == reasons['SalesTax'] and city['error'] == 0, 'tax')
    return dict(initial=world['initialMoneyMinor'], externalIn=inn, externalOut=out, total=sum(balances.values()),
                participants=sum(balances[i] for i in actor.values()), treasury=balances[treasury],
                capitalBudget=balances[numbers['CapitalBudget']], wagesAccount=balances[wages], grossTaxable=taxed,
                tax=city['tax'], income=income, paid=city['paid'], funded=city['funded'], expired=data['expired'],
                wallet=sum(data['wallet']), municipal=sum(data['procurement']), aid=data['subsidy'],
                shortfall=data['shortfall'], residents=city['residents'], private=city['privateJobs'],
                unemployed=city['unemployed'], remote=data['jobs'][0], public=sum(data['jobs'][1:]),
                cashChecks=len(accounts), postings=sum(entries.values()))


def labor(directory, world, settings, diag, tables, public):
    """Занятость в дискретных группах с проверкой на границах периодов."""
    role = {index(g['id']): g['role'] for g in world['employmentGroups']}
    stats = defaultdict(Counter)
    last, payroll, rates = Counter(), Counter(), defaultdict(set)
    with (directory/'labor.csv').open(encoding='utf-8-sig') as source:
        for r in csv.DictReader(source):
            i, t, n = int(r['group_id']), int(r['tick']), int(r['headcount'])
            group = role[i]
            x = stats[group]
            rates[group].add(int(r['wage_per_100_minor']))
            x['groupsTicks'] += 1
            x['peopleTicks'] += n
            x['noInputs'] += n if r['reason'] == 'NoInputs' else 0
            x['notReady'] += n if r['ready'] == 'False' else 0
            x['targetGap'] += max(0, int(r['target'])-n)
            x['readyEmpty'] += int(r['ready'] == 'True' and not n)
            x['joins'] += max(0, n-last[i])
            x['leaves'] += max(0, last[i]-n)
            last[i] = n
            payroll[t] += n
    for snap in diag['community']:
        city = snap['city']
        check(payroll[snap['tick']] == city['privateJobs'], snap['tick'])
        check(city['residents'] == city['privateJobs'] + sum(city['data']['jobs']) + city['unemployed'], city)
    for r, x in sorted(stats.items()):
        tables['jobs'].append(dict(role=r, rateMin=min(rates[r]), rateMax=max(rates[r]),
                                   final=sum(n for i, n in last.items() if role[i] == r), **x))
    cap = [p['capitalMinor'] for p in public['participants']]
    check(public['capitalMinor'] == public['municipalMinor'] + sum(cap), 'capital')
    base = {i['id']: i['basePriceMinor'] for i in settings['economy']['world']['items']}
    stocks = sum(row['quantity']*base[row['itemId']] for s in world['inventories']
                 for row in s['stock']+s.get('overflow', []))
    for k, category in enumerate(['bread', 'dairy', 'pastry', 'furniture', 'electronics']):
        data = diag['community'][-1]['city']['data']
        tables['households'].append(dict(category=category, paid=data['spend'][k], wallet=data['wallet'][k],
                                         unmetHistory=data['unmet'][k], demand=data['demand'][k]))
    return dict(ownerCapital=sum(cap), topOwnerCapital=max(cap), topOwnerPct=round(max(cap)*100/sum(cap), 3),
                municipalCapital=public['municipalMinor'], inventoryBase=stocks, civicJobs=sum(data['jobs']))


class Machines:
    """Снимки предложения на добывающей технике. Проверка применимости к режиму и конечному остатку."""
    def __init__(self, directory, world, settings, diag, tables):
        self.snap = {s['tick']: s for s in diag['community']}
        self.rows = tables['opportunities']
        self.machine = {index(e['id']): index(e['storageId']) for e in world['equipment']}
        self.owners = {index(e['storageId']): index(e['ownerId']) for e in world['equipment']}
        self.shops = {index(b['ownerId']): index(b['id']) for b in world['buildings'] if b['kind'] == 'Shop'}
        self.shelves = defaultdict(set)
        self.level = {b: 1 for b in self.shops.values()}
        self.free = Counter()
        self.pending = {}
        self.source = {row['command']['commandId']: index(row['command']['action']['source'])
                       for row in jsonl(directory/'commands.jsonl') if row['command']['action']['kind'] == 'Transfer'}
        profile = settings['economy']['world']
        self.base = {i['id']: i['basePriceMinor'] for i in profile['items']}
        self.inputs = {i['itemId']: i['quantity'] for r in profile['recipes'] for i in r['inputs']
                       if r['id'] in ['saw_planks', 'mill_flour', 'make_cheese', 'crush_stone']}
        self.previous = 0

    def before(self, tick):
        for t in range(self.previous, tick):
            if t not in self.snap:
                continue
            for n in self.snap[t]['market']:
                item = n['item']
                if not n['funded'] or item not in self.inputs:
                    continue
                candidates = sorted((q, self.owners[i], i) for (i, name), q in self.free.items()
                                    if item == name and n['actor'] != self.owners[i] and q > 0)
                q, owner, storage = candidates[-1] if candidates else (0, None, None)
                shop = self.shops.get(owner)
                slots = [0, 1, 2, 3, 5][self.level[shop]] if shop else 0
                keep = 2*self.inputs[item]
                self.rows.append(dict(tick=t, buyer=n['actor'], item=item, funded=n['funded'], limit=n['limit'],
                                      base=self.base[item], constraint=n['constraint'], otherOwner=owner,
                                      otherStorage=storage, free=q, afterTwoBatches=max(0, q-keep),
                                      slots=slots, occupiedSlots=len(self.shelves[shop])))
        self.previous = tick

    def record(self, e):
        self.before(e['tick'])
        typ, name, entity, q, code = e['type'], e['itemId'], e['entityId'], e['quantity'], e['reasonCode']
        check(typ not in {'PersonalEquipmentHarvestCompleted', 'LogisticsCargoLoaded'}, typ)
        if typ == 'ShelfChanged':
            if e['amountMinor']:
                self.shelves[entity].add(name)
            else:
                self.shelves[entity].discard(name)
        if typ == 'BuildingUpgraded' and entity in self.level:
            self.level[entity] = int(code)
        if typ == 'TransferStarted' and code == 'Stock':
            src = self.source[e['commandId']]
            if src in self.owners:
                self.pending[entity] = (src, q)
                self.free[src, name] -= q
                check(self.free[src, name] >= 0, e)
        if typ == 'TransferCancelled' and entity in self.pending:
            src, planned = self.pending.pop(entity)
            self.free[src, name] += planned-q
        if typ == 'StockTransferred' and entity in self.owners:
            self.free[entity, name] += q
        if typ == 'EquipmentCycleCompleted':
            self.free[self.machine[entity], name] += q
        if typ in {'RouteLoaded', 'RouteUnloaded'} and int(code) in self.owners:
            self.free[int(code), name] += q if typ == 'RouteUnloaded' else -q
            check(self.free[int(code), name] >= 0, e)

    def verify(self, world):
        self.before(world['tick']+1)
        final = Counter({(index(s['id']), r['itemId']): r['quantity'] - r['reserved']
                         for s in world['inventories'] if index(s['id']) in self.owners for r in s['stock']})
        check(self.free == final, self.free, final)
        for b in world['buildings']:
            if b['kind'] == 'Shop':
                check(b['level'] == self.level[index(b['id'])], b)


def trade(directory, world, settings, diag, opening, tables):
    check(settings['economy']['world']['rules']['enterpriseSupply']['continuous']['reviewTicks'] == 20,
          'review interval')
    check(not world['deliveryContracts'] and not world['marketAllocations'], 'legacy sale')
    check(not any(f['initial'] for f in world['flows']), 'nonempty initial stock')
    products = {r['outputItem'] for r in settings['economy']['world']['recipes']}
    current = Counter()
    for inv in world['inventories']:
        for stock in inv['stock'] + inv.get('overflow', []):
            current[index(inv['ownerId']), stock['itemId']] += stock['quantity']
    by_item = defaultdict(Counter)
    for window in diag['community']:
        for need in window['market']:
            x = by_item[need['item']]
            x['samples'] += 1
            x[need['constraint']] += 1
            if need['funded']:
                x['fundedSamples'] += 1
                check(need['constraint'] not in {'Covered', 'Reserve'}, need)
    shops = {index(b['id']): index(b['ownerId']) for b in world['buildings'] if b['kind'] == 'Shop'}
    balance = Counter()
    receipts = {}
    collected, payments = Counter(), Counter()
    # Считаем только полученный товар. В расчёте границ объединяем склады владельца.
    # Порядок расходования взаимозаменяемых единиц неизвестен. Верхняя (нижняя)
    # граница отдаёт приоритет местному товару при целевом (прочем) расходе.
    streams = defaultdict(list)
    commands = {r['command']['commandId']: index(r['command']['action']['destination'])
                for r in jsonl(directory/'commands.jsonl') if r['command']['action']['kind'] == 'Transfer'}
    receiver = {index(p['inputId']): index(p['id']) for p in world['enterprises']}
    plans, incoming = set(), {}
    machines = Machines(directory, world, settings, diag, tables)
    revenue = b2b = 0
    for e in jsonl(directory/'events.jsonl'):
        machines.record(e)
        t, typ, a, name = e['tick'], e['type'], index(e['actorId']), e['itemId']
        q, money, entity = e['quantity'], e['amountMinor'], e['entityId']
        if typ == 'SupplyPolicySet':
            if e['reasonCode'] == 'Enabled':
                plans.add((entity, name))
            else:
                plans.discard((entity, name))
        command = e['commandId']
        if typ == 'TransferStarted' and e['reasonCode'] == 'Stock' and commands[command] in receiver:
            incoming[command] = [receiver[commands[command]], a, name, q, t]
        if typ == 'StockTransferred' and command in incoming:
            incoming[command][3] -= q
        if typ in {'TransferCompleted', 'TransferCancelled'}:
            incoming.pop(command, None)
        if typ == 'LaborStepCommitted' and t % 20 == 0:
            for cmd, (plant, owner, item, remaining, start) in incoming.items():
                if remaining > 0 and (plant, item) in plans:
                    tables['inbound'].append(dict(tick=t, buyer=owner, plant=plant, item=item, command=cmd,
                                                  started=start, remaining=remaining))
        if typ == 'ShelfChanged' and e['reasonCode'] == 'Open':
            by_item[name]['newListing'] += 1
        if typ == 'DemandChanged' and q:
            by_item[name]['published'] += 1
        if typ == 'SupplyPolicySet' and e['reasonCode'] == 'Enabled':
            by_item[name]['standing'] += 1
        if typ == 'ShopPurchase':
            check(entity not in receipts and a != shops[int(e['reasonCode'])], 'double/own', e)
            receipts[entity] = dict(tick=t, receipt=entity, seller=shops[int(e['reasonCode'])], buyer=a, item=name,
                                    q=q, amount=money, automatic=int(not e['commandId']), collected=0,
                                    firstPickup=None, lastPickup=None, unitWait=0)
            payments[a, name] += q
            b2b += money
            by_item[name]['deals'] += 1
            by_item[name]['paid'] += money
            by_item[name]['purchased'] += q
        if typ == 'ShopRevenue':
            r = receipts[entity]
            check((r['seller'], r['q'], r['amount'], r['item']) == (a, q, money, name), e)
        if typ == 'GoodsCollected':
            r = receipts[entity]
            check(r['buyer'] == a and r['item'] == name and r['collected'] + q <= r['q'], e)
            r['collected'] += q
            r['unitWait'] += q*(t-r['tick'])
            r['firstPickup'] = r['firstPickup'] or t
            r['lastPickup'] = t
            collected[a, name] += q
            by_item[name]['collected'] += q
            streams[a, name].append((typ, q))
        if typ in SALES and name in products:
            revenue += money
        if typ in INFLOW | OUTFLOW:
            balance[a, name] += q if typ in INFLOW else -q
            if typ != 'ShopPurchase':
                streams[a, name].append((typ, q))
            by_item[name][typ] += q
            if typ == 'ImportPurchased':
                by_item[name]['importsMinor'] += money
    check(len(receipts) == sum(r['entries'] for r in tables['ledger'] if r['reason'] == 'ShopPurchase'), 'B2B')
    check(len({(r['seller'], r['buyer']) for r in receipts.values()}) == opening['local']['pairs'], 'pairs')
    machines.verify(world)
    for shop in diag['shops']:
        check(machines.shelves[shop['shop']] == {x['shelf']['item'] for x in shop['shelves']}, shop['shop'])
    check(balance == current, 'stock', balance - current, current - balance)
    check(opening['local']['paid'] == len(receipts) and opening['local']['minor'] == b2b, 'payments')
    check(opening['local']['completed'] == sum(r['collected'] == r['q'] for r in receipts.values()), 'pickup')
    check(sum(v['productSalesMinor'] for w in diag['industrial']['windows'] for v in w['actors'].values())
          == revenue, 'product revenue')
    check(sum(r['amount'] for r in tables['ledger'] if r['reason'] == 'ShopPurchase') == b2b, 'ledger B2B')
    tables['receipts'].extend(receipts.values())

    def usage(key, types, upper):
        local = other = used = 0
        for typ, q in streams[key]:
            if typ == 'GoodsCollected':
                local += q
            elif typ in INFLOW:
                other += q
            else:
                check(q <= local + other, key, typ)
                target = typ in types
                choice = min(q, local) if upper == target else max(0, q-other)
                other -= q-choice
                local -= choice
                if target:
                    used += choice
        check(other + local + payments[key] - collected[key] == current[key], key)
        return used

    for a, name in sorted(payments):
        k = a, name
        stats = dict(buyer=a, item=name, bought=payments[k], picked=collected[k], finalStock=current[k])
        for label, types in [('allUses', USES), ('recipe', {'ProductionBatchStarted'}), ('service', {'MaintenanceUsed'})]:
            stats[label+'Lo'] = usage(k, types, False)
            stats[label+'Hi'] = usage(k, types, True)
        tables['uses'].append(stats)
    keys = ('samples Covered Reserve fundedSamples NoListing Empty Price PickupSpace Available newListing published standing '
            'deals paid purchased collected HarvestCompleted EquipmentCycleCompleted ProvincialSupplyDelivered ImportPurchased '
            'importsMinor ProductionCompleted ProductionBatchStarted MaintenanceUsed BoxesUsed ConstructionMaterialConsumed '
            'CapitalSaleSettled ResidentPurchase MunicipalFood')
    for name, stats in sorted(by_item.items()):
        check(stats['fundedSamples'] == sum(stats[x] for x in ('NoListing', 'Empty', 'Price', 'PickupSpace', 'Available')), name)
        tables['funnel'].append(dict(item=name, **{k: stats[k] for k in keys.split()}))
    gross = sum(r['amount'] for r in tables['ledger'] if r['reason'] in
                {'ShopPurchase', 'CapitalSettlement', 'ResidentPurchase', 'MunicipalFood', 'ProvincialOutputPurchase'})
    return dict(allSales=gross, local=b2b, deals=len(receipts), pairs=opening['local']['pairs'], paidUnits=sum(payments.values()),
                collected=sum(collected.values()), salesProducts=revenue,
                salesLocalProducts=sum(r['amount'] for r in receipts.values() if r['item'] in products),
                b2bPct=round(100*b2b/revenue, 4) if revenue else None,
                grossImports=opening['imports']['minor'], grossExports=opening['exports']['minor'],
                localUnitWait=sum(r['unitWait'] for r in receipts.values()), checkedOwnerItems=len(balance))


def capital(world, settings, diag, tr, read, tables):
    """Раскладка стоимости из первичных остатков. Предпосылки явно проверяются совпадением компонент."""
    sc = settings['economy']['world']
    base = {i['id']: i['basePriceMinor'] for i in sc['items']}
    money = {index(ac['id']): ac['balanceMinor'] for ac in world['accounts']}
    physical, fleet, bills = read('physical-state'), read('fleet'), read('billing')
    models = {v['id']: v['priceMinor'] for v in sc['rules']['fleet']['models']}
    buildings = {b['id']: b['levels'] for b in sc['buildingTypes']}
    recipes = {r['id']: r for r in sc['recipes']}
    outfits = {r['id']: r['workshopOutfit'] for r in sc['buildingTypes'] if 'workshopOutfit' in r}
    building_type = {index(r['id']): r['typeId'] for r in world['buildings']}
    public = read('public-economy')
    diagnostic = {p['actor']: p['capital'] for p in diag['participants']}
    reported = {index(p['actor']): p['capitalMinor'] for p in public['participants']}

    def valued(items):
        return sum(i['quantity'] * base[i['itemId']] for i in items)

    debt, claims, accrual = Counter(), Counter(), Counter()
    for b in bills['invoices']:
        debt[index(b['payer'])] += b['remaining']
        claims[0] += b['penaltyRemaining']
        for c in b['claims']:
            claims[index(c['recipient'])] += c['principalMinor']-c['paidMinor']
    for b in bills['accruals']:
        check(index(b['recipient']) == 0, 'non-municipal accrued claim')
        accrual[index(b['payer'])] += b['units']
    for a, units in accrual.items():
        debt[a] += units // (800*10000*10000)
        claims[0] += units // (800*10000*10000)
    check(sum(debt.values()) == sum(claims.values()), 'liabilities')
    check(tr + claims[0] == public['municipalMinor'], 'municipal capital')
    vehicles = {v['id'] for v in fleet['vehicles']}
    check(all(index(e['id']) in vehicles for e in world['equipment']), 'non-mobile equipment')
    check(len(vehicles) == len(fleet['purchases']), 'vehicles')
    check(sum(v['priceMinor'] for v in fleet['purchases']) ==
          sum(r['amount'] for r in tables['ledger'] if r['reason'] == 'VehiclePurchase'), 'vehicle ledger')
    carts = sc['rules']['enterpriseSupply']['cartPriceMinor']
    check(sum(r['amount'] for r in tables['ledger'] if r['reason'] == 'HandcartPurchase') ==
          carts*len(world['participants']), 'one cart per actor')
    for actor in world['participants']:
        a = index(actor['id'])
        cash = money[index(actor['accountId'])]
        stock = sum(valued(i['stock'])+valued(i.get('overflow', [])) for i in world['inventories']
                    if index(i['ownerId']) == a)
        equipped = carts + sum(models[v['modelId']] for v in fleet['vehicles'] if index(v['owner']) == a)
        land = sum(p['priceMinor'] for p in world['plots'] if index(p['ownerId']) == a)
        land += sum(r['purchasePriceMinor'] for r in physical['resources'] if index(r['owner']) == a)
        premises = sum(l['priceMinor'] + valued(l['materials']) for b in world['buildings'] if index(b['ownerId']) == a
                       for l in buildings[b['typeId']] if l['level'] <= b['level'])
        for plant in world['enterprises']:
            if index(plant['ownerId']) == a and len(plant['workshops']) > 1:
                outfit = outfits[building_type[index(plant['id'])]]
                premises += (len(plant['workshops'])-1)*(outfit['priceMinor']+valued(outfit['materials']))
        work = sum(valued(recipes[r['recipeId']]['inputs']) for p in world['enterprises'] if index(p['ownerId']) == a
                   for r in p['workshops'] if r['batchId'])
        breakdown = dict(moneyMinor=cash + claims[a], stockMinor=stock, workInProgressMinor=work,
                         landMinor=land, buildingsMinor=premises, equipmentMinor=equipped, liabilitiesMinor=debt[a],
                         totalMinor=cash+claims[a]+stock+work+land+premises+equipped-debt[a])
        check(diagnostic[a] == breakdown and reported[a] == breakdown['totalMinor'], a, diagnostic[a], breakdown)
        tables['capital'].append(dict(actor=a, cash=cash, receivable=claims[a], **breakdown))


def external_trade(world, tables, result):
    offers = {o['id']: o for o in world['capitalOffers']}
    accepted, details = Counter(), defaultdict(Counter)
    gross = 0
    for s in world['settlements']:
        o = offers[s['offerId']]
        check(o['itemId'] == s['itemId'] and o['unitPriceMinor']*s['accepted'] == s['paidMinor']
              and 0 <= s['accepted'] <= s['requested'], s)
        accepted[s['offerId']] += s['accepted']
        d = details[o['itemId']]
        d['requests'] += 1
        d['requested'] += s['requested']
        d['accepted'] += s['accepted']
        d['paid'] += s['paidMinor']
        gross += s['paidMinor']
    live = retired = 0
    for i, o in offers.items():
        check(o['originalQuantity'] == o['releasedQuantity'] + o['remainingQuantity'] + accepted[i], o)
        live += o['remainingQuantity']*o['unitPriceMinor']
        retired += o['releasedQuantity']*o['unitPriceMinor']
        d = details[o['itemId']]
        d['orders'] += 1
        d['offered'] += o['originalQuantity']
        d['expired'] += o['releasedQuantity']
        d['live'] += o['remainingQuantity']
    for name, d in sorted(details.items()):
        keys = 'orders offered requests requested accepted expired live paid'
        tables['capital-orders'].append(dict(item=name, **{k: d[k] for k in keys.split()}))
    check(gross == result['grossExports'], 'settlements')
    check(live == result['capitalBudget'], 'capital held')
    for reason, expected in [('CapitalEscrow', gross), ('CapitalSettlement', gross), ('CapitalDemandRetired', retired),
                             ('CapitalDemandBudget', gross + live + retired), ('ImportPurchase', result['grossImports'])]:
        check(expected == sum(r['amount'] for r in tables['ledger'] if r['reason'] == reason), reason)


def inbound_case(world, settings, diag, physical, tables):
    """Пересечение входящего переноса с запасом на источнике, фактическое состояние M1."""
    # У этого получателя одна активная линия с одним ингредиентом, без договоров и других рейсов.
    op, = (r for r in physical['transfers'] if r['commandId'] == 's1:1:496')
    profile = settings['economy']['world']
    rules = profile['rules']['enterpriseSupply']['continuous']
    plant, = (b for b in world['enterprises'] if index(b['inputId']) == op['destination'])
    shop, = plant['workshops']
    plan, = plant['supplyPlans']
    rcp, = (r for r in profile['recipes'] if r['id'] == shop['recipeId'])
    ingredient, = rcp['inputs']
    item, actor = op['itemId'], index(op['owner'])
    check(ingredient['itemId'] == item == plan['itemId'] and plan['policy']['targetBatches'] == 0
          and shop['productivityPercent'] == 100 and shop['enabled'] and op['kind'] == 'Stock', op)
    check(not any(l['trip'] and l['trip']['itemId'] == item for l in world['logistics']), item)
    ready = (rules['reviewTicks']*2-1)//rcp['fullStaffTicks'] + 1
    threshold = min(12, ready+rules['safetyBatches'])
    target = min(threshold+1, 12)*ingredient['quantity']
    free = other = reserved = 0
    for inv in world['inventories']:
        if index(inv['ownerId']) != actor:
            continue
        i = index(inv['id'])
        for stock in inv['stock']:
            if stock['itemId'] != item:
                continue
            if i == op['destination']:
                free = stock['quantity'] - stock['reserved']
                volume, = (v['unitVolume'] for v in profile['items'] if v['id'] == item)
                room = (inv['capacity']-inv['occupiedVolume']-inv['reservedCapacity'])//volume
                check(room >= target, room)
            else:
                other += stock['quantity']
                if i == op['source']:
                    reserved = stock['reserved']
    check(free + op['remaining'] < threshold * ingredient['quantity'] and reserved == op['remaining'], op)
    view, = (n for n in diag['community'][-1]['market'] if n['actor'] == actor and n['item'] == item)
    computed = target - free - op['remaining'] - other
    check(computed == view['quantity'] == view['funded'], computed, view)
    tables['overlap'].append(dict(tick=world['tick'], buyer=actor, item=item, command=op['commandId'],
                                  target=target, free=free, inbound=op['remaining'], other=other,
                                  reservedAtSource=reserved, observed=view['quantity'], deduplicated=target-free-other))


def audit(directory):
    def read(name):
        return json.loads((directory / (name+'.json')).read_text(encoding='utf-8-sig'))

    tables = defaultdict(list)
    world = read('final-state')
    diag, summary, settings = read('economy-diagnostics'), read('summary'), read('resolved-settings')
    check(summary['status'] == 'succeeded' and diag['stateHash'] == summary['stateHash']
          and world['tick'] == summary['tick'] == diag['observedTicks'], directory)
    result = reconcile(directory, world, settings, diag, read('scenario'), tables)
    result.update(trade(directory, world, settings, diag, read('opening'), tables))
    result.update(labor(directory, world, settings, diag, tables, read('public-economy')))
    for key in ['comparablePurchases', 'localSavingMinor']:
        result[key] = sum(w['living'][key] for w in diag['industrial']['windows'])
    capital(world, settings, diag, result['treasury'], read, tables)
    external_trade(world, tables, result)
    if directory.parent.name == 'M1':
        inbound_case(world, settings, diag, read('physical-state'), tables)
    tables['summary'].append(result)
    tables['prices'].extend(prices(settings, world))
    return tables


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('root', type=Path, help='Каталог с M1/run, M2/run и т. д.')
    parser.add_argument('--ids', nargs='+', default=['M'+str(i) for i in range(1, 7)])
    parser.add_argument('--out', type=Path, default=Path('artifacts/e6-a/tables'))
    args = parser.parse_args()
    tables = defaultdict(list)
    for name in args.ids:
        for key, rows in audit(args.root/name/'run').items():
            tables[key].extend(dict(run=name, **r) for r in rows)
    args.out.mkdir(exist_ok=True, parents=True)
    for key, rows in tables.items():
        if rows:
            with (args.out / ('market-'+key+'.csv')).open('w', encoding='utf-8', newline='') as dest:
                writer = csv.DictWriter(dest, rows[0], lineterminator='\n')
                writer.writeheader()
                writer.writerows(rows)


if __name__ == '__main__':
    main()

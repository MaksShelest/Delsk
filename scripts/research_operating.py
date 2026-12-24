"""Оценка переработки по базовым ценам. Денежные потоки и вложения показываются отдельно."""
from collections import Counter, defaultdict

SALES = {'ShopRevenue', 'CapitalSaleSettled', 'ResidentPurchase','DurablePurchase', 'MunicipalFood', 'InstitutionPurchase', 'KitSale',
         'ProvincialOutputPurchased', 'DeliveryReceived', 'PurchaseCollected'}


def operating_rows(windows, payments, events, settings):
    world = (settings.get('economy') or {}).get('world') or {}
    if not payments or not (world.get('rules') or {}).get('industry'):
        return
    prices = {i['id']: i['basePriceMinor'] for i in world['items']}
    products = {r['outputItem'] for r in world['recipes']}
    sectors = {r['actorId']: r['industryId'] for r in settings.get('startingSpecializationRoster') or []}
    by_tick = defaultdict(Counter)
    for (tick, actor, kind, item), units in events.items():
        if item not in prices:
            continue
        if kind in SALES and item in products:
            key = 'soldBase'
        elif kind == 'ProductionCompleted':
            key = 'producedBase'
        elif kind in ('MaintenanceUsed', 'BoxesUsed'):
            key = 'suppliesBase'
        else:
            continue
        by_tick[tick, actor][key] += prices[item]*units
        if key == 'soldBase':
            by_tick[tick, actor]['soldCount'] += units
        if key == 'producedBase':
            by_tick[tick, actor]['producedCount'] += units
    for p in payments:
        if not p['from'].startswith('actor-'):
            continue
        actor = int(p['from'][6:])
        reason = p['reason'].split(':')[0]
        if reason in ('RoadPrincipal', 'RoadPenalty', 'HandlingService'):
            by_tick[p['start'], actor]['freightExWages'] += p['minor']
        if reason in ('SalesTax','EnterpriseIncomeTax'):
            by_tick[p['start'], actor]['tax'] += p['minor']
    for w in windows:
        start, end = w['startTick'], w['endTick']
        for key, a in w['actors'].items():
            actor = int(key)
            c = Counter()
            for tick in range(start, end, 100):
                c.update(by_tick[tick, actor])
            raw = sum(prices[item]*values['consumed'] for b in w['production'].values() if b['actor'] == actor
                      for item, values in b['inputs'].items())
            costs = raw + c['suppliesBase'] + a['payrollMinor'] + a['energyMinor'] + c['freightExWages'] + c['tax']
            change = c['producedBase'] - c['soldBase']
            # Пропуски журнала и неполное покрытие продаж нельзя подменять нулевым выпуском.
            complete = c['soldCount'] == a['productSalesUnits'] and c['producedCount'] == a['outputUnits']
            result = a['productSalesMinor'] + change - costs if complete else None
            yield dict(start=start, end=end, actor=actor, initialSector=sectors.get(actor), sales=a['productSalesMinor'],
                       productionBase=c['producedBase'], soldBase=c['soldBase'], outputLessSoldBase=change,
                       inputsBase=raw, suppliesBase=c['suppliesBase'], payroll=a['payrollMinor'], energy=a['energyMinor'],
                       freightExWages=c['freightExWages'], tax=c['tax'], processingEstimate=result,
                       investmentSeparate=a['investmentMinor'], importsSeparate=a['importsMinor'], cashClosing=a['cashMinor'])

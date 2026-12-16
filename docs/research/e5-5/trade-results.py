"""Сводка ограничений столицы и проверка товарных и денежных подтверждений из Runner."""
from collections import Counter, defaultdict
import argparse
import csv
import gzip
import json
from pathlib import Path


def save(path, rows):
    if not rows:
        return
    with path.open('w', encoding='utf-8', newline='') as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def review(key, study, trades, items, exports, purchases):
    windows = study['industrial']['windows']
    ending = Counter()
    for location in study['stock']:
        for item in location['stock']:
            ending[item['itemId']] += item['quantity']
    for flow in study['flows']:
        entered = sum(flow.get(k, 0) for k in ('initial', 'imported', 'provincialSupplied', 'harvested',
                                                'produced', 'constructionRecovered'))
        removed = sum(flow.get(k, 0) for k in ('recipeInput', 'finalUse', 'constructionInput', 'exported', 'lost'))
        assert ending[flow['itemId']] == entered - removed, (key, flow['itemId'])
    balances = {a['id']['value']: a['balanceMinor'] for a in study['accounts']}
    for order in study['deliveryContracts']:
        outstanding = balances[order['escrowAccount']['value']]
        bond = balances[order['bondAccount']['value']]
        assert order['paidMinor'] == order['unitPriceMinor'] * order['deliveredQuantity']
        assert order['unitPriceMinor'] * order['quantity'] == order['paidMinor'] + order['refundedMinor'] + outstanding
        assert order['bondMinor'] == order['bondReturnedMinor'] + order['fineMinor'] + bond
        assert order['closedTick'] is None or outstanding == bond == 0
    a = Counter()
    imports = Counter()
    costs = Counter()
    stockouts = Counter()
    shipped = Counter()
    earnings = Counter()
    quoted = {}
    gross = 0
    actual = 0
    for window in windows:
        for actor in window['actors'].values():
            a.update({field: value for field, value in actor.items() if isinstance(value, int)})
        if 'living' in window:
            row = window['living']
            assert row['errorMinor'] == 0
            unavailable = 0
            for item, stock in row['imports'].items():
                stockouts[item] += stock['stockoutTicks']
                unavailable += stock['stockoutTicks']
                if stock['remaining']:
                    quoted.setdefault(item, []).append(stock['priceMinor'])
            assert unavailable == row['importStockoutTicks']
            for name, sale in row['sales'].items():
                if name.startswith('imports.'):
                    imports[name.split('.')[1]] += sale['quantity']
                    costs[name.split('.')[1]] += sale['amountMinor']
                elif name.startswith('local.'):
                    gross += sale['amountMinor']
                elif name.startswith('external.'):
                    shipped[name.split('.')[1]] += sale['quantity']
                    earnings[name.split('.')[1]] += sale['amountMinor']

    flows = {i['itemId']: i['imported'] for i in study['flows'] if i.get('imported')}
    quantities = Counter()
    for buyer, actor in study['actors'].items():
        for event in actor['evolution']:
            if event.get('type') == 'ImportPurchased':
                actual += event['amountMinor']
                quantities[event['itemId']] += event['quantity']
                price, remainder = divmod(event['amountMinor'], event['quantity'])
                assert price > 0 and not remainder
                purchases.append(dict(key=key, buyer=buyer, tick=event['tick'], item=event['itemId'],
                                      quantity=event['quantity'], priceMinor=price, paidMinor=event['amountMinor']))
                if 'living' not in windows[0]:
                    costs[event['itemId']] += event['amountMinor']
    assert actual == sum(costs.values()) == a['importsMinor']
    assert quantities == flows
    if 'living' in windows[0]:
        assert imports == flows
        assert gross == a['internalSalesMinor']
        assert shipped == {f['itemId']: f['exported'] for f in study['flows'] if f['exported']}
        assert sum(earnings.values()) == a['externalSalesMinor']
        for flow in study['flows']:
            item = flow['itemId']
            if not (flow['produced'] or flow['exported']):
                continue
            orders = [d for d in study['deliveryContracts'] if d['buyer'] is None and d['itemId'] == item]
            suppliers = defaultdict(set)
            for d in orders:
                suppliers[d['capitalOfferId']].add(d['supplier']['value'])
            prices = [d['unitPriceMinor'] for d in orders if d['deliveredQuantity']]
            delivered = sum(d['deliveredQuantity'] for d in orders)
            paid = sum(d['paidMinor'] for d in orders)
            assert delivered <= shipped[item] and paid <= earnings[item]
            exports.append(dict(key=key, item=item, produced=flow['produced'], imported=flows.get(item, 0),
                                processing=flow['recipeInput'], construction=flow['constructionInput'],
                                finalUse=flow.get('finalUse', 0), exported=shipped[item], remaining=ending[item],
                                earnedMinor=earnings[item],
                                capitalContracts=len(orders), distinctBids=len(suppliers),
                                sharedBids=sum(len(parties) > 1 for parties in suppliers.values()),
                                contractedUnits=delivered, contractedPaidMinor=paid,
                                minContractMinor=min(prices, default=''), maxContractMinor=max(prices, default='')))
    for item in sorted(set(flows) | set(stockouts)):
        quotes = quoted.get(item, [])
        items.append(dict(key=key, item=item, units=flows.get(item, 0), paidMinor=costs[item],
                          stockoutTicks=stockouts[item] if item in stockouts else '',
                          quotedWindows=len(quotes), minQuoteMinor=min(quotes, default=''),
                          maxQuoteMinor=max(quotes, default='')))
    contracts = [d for d in study['deliveryContracts'] if d['buyer'] is not None]
    paid = sum(d['paidMinor'] for d in contracts) + sum(p['paidMinor'] for p in study['marketAllocations'])
    assert paid == a['internalSalesMinor']
    evidence = study.get('trade')
    if evidence is not None:
        assert sum(r['amountMinor'] for r in evidence['receipts']) == paid
        for contract in contracts:
            parts = [r for r in evidence['receipts'] if r['type'] == 'DeliveryReceived'
                     and r['contract'] == contract['id']]
            assert sum(r['amountMinor'] for r in parts) == contract['paidMinor']
            assert sum(r['quantity'] for r in parts) == contract['deliveredQuantity']
        for receipt in evidence['receipts']:
            trips = [trip for trip in evidence['trips'] if trip['contract'] == receipt['contract']]
            use = next((u for u in evidence['uses'] if u['actor'] == receipt['buyer'] and
                        u['tick'] >= receipt['tick'] and u['itemId'] == receipt['itemId']), None)
            unit, remainder = divmod(receipt['amountMinor'], receipt['quantity'])
            assert unit > 0 and not remainder
            available = (receipt['importAvailable'] or 0) >= receipt['quantity']
            has_bid = receipt['bidQuantity'] == receipt['quantity']
            trades.append(dict(key=key, **receipt, unitPriceMinor=unit,
                               importSavingMinor=receipt['quantity'] * receipt['importPriceMinor'] - receipt['amountMinor']
                               if available else '',
                               exportPremiumMinor=receipt['amountMinor']-receipt['bidValueMinor'] if has_bid else '',
                               contractTrips=len(trips),
                               contractWagesMinor=sum(trip['wagesMinor'] for trip in trips) if trips else '',
                               pendingTrips=sum(trip['completedTick'] is None for trip in trips),
                               useTick=use['tick'] if use else '', use=use['type'] if use else '',
                               useQuantity=use['quantity'] if use else '', useObject=use['entityId'] if use else ''))
    fields = ['map','seed','count','mode','ticks','profile','profileSha','configHash','hash','commands']
    metrics = ['lineTicks','advancedTicks','batches','outputUnits','productSalesMinor',
               'externalSalesMinor','internalSalesMinor','importsMinor','payrollMinor','workingTicks']
    return dict(key=key, **{k: study[k] for k in fields}, active=1 if study['mode'] == 'solo' else study['count'],
                **{k: a[k] for k in metrics},
                imported=sum(flows.values()), localContracts=len(contracts), localPickup=len(study['marketAllocations']),
                localDelivered=sum(c['deliveredQuantity'] for c in contracts),
                localExpired=sum(c['unfulfilledQuantity'] for c in contracts),
                localFinesMinor=sum(c['fineMinor'] for c in contracts),
                trackedItems=len(stockouts) if stockouts else '', stockoutTicks=sum(stockouts.values()) if stockouts else '',
                stockoutPercent=round(100*sum(stockouts.values())/len(stockouts)/study['ticks'], 3) if stockouts else '',
                cpuMs=study['cpuMs'], peakMiB=study['peakMiB'])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--out', type=Path, default=Path(__file__).parent)
    parser.add_argument('--observations', type=Path, help='Наблюдения из архива JSONL.GZ')
    parser.add_argument('inputs', nargs='+', help='Код из архива или код=путь к JSON из --study-e53 ... detail')
    args = parser.parse_args()
    args.out.mkdir(exist_ok=True, parents=True)
    summary, trades, items, archive, pauses, exports, purchases = [], [], [], {}, [], [], []
    if args.observations:
        with gzip.open(args.observations, 'rt', encoding='utf-8') as stream:
            for line in stream:
                row = json.loads(line)
                if row['run'] in args.inputs:
                    assert row['run'] not in archive
                    archive[row['run']] = row
    for arg in args.inputs:
        name, _, raw = arg.partition('=')
        result = json.loads(Path(raw).read_text()) if raw else archive[name]
        for gap in (result.get('trade') or {}).get('shortages', []):
            pauses.append(dict(key=name, **gap, measuredTicks=min(gap['nextRefreshTick'], result['ticks'] + 1)-gap['tick']))
        row = review(name, result, trades, items, exports, purchases)
        summary.append(row)
        print(name, row['batches'], row['importsMinor'], row['internalSalesMinor'], row['stockoutPercent'])
    assert len(set(row['key'] for row in summary)) == len(summary)
    save(args.out/'trade-summary.csv', summary)
    save(args.out/'trade-purchases.csv', items)
    save(args.out/'trade-receipts.csv', trades)
    save(args.out/'trade-shortages.csv', pauses)
    save(args.out/'trade-exports.csv', exports)
    save(args.out/'trade-buyers.csv', purchases)


if __name__ == '__main__':
    main()

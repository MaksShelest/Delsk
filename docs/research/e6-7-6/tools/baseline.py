"""Независимая сверка базовых таблиц. Деньги в сотых."""
import csv
from collections import Counter
from pathlib import Path

DATA = Path(__file__).resolve().parents[2] / 'e6-7-5/data'


def load(name, version):
    cases = {f'market-{version}-fast-{seed}' for seed in [42, 100, 101]}
    with (DATA / f'{name}.csv').open() as f:
        return [r for r in csv.DictReader(f) if r['run'] in cases]


for version in [12, 13]:
    rows = load('economy', version)
    sales = load('sales', version)
    assert len(rows) == 3 and all(r['tick'] == '6000' and r['error'] == '0' for r in rows)
    def total(field):
        return sum(int(r[field]) for r in rows)
    money, units, time, missing = (Counter() for _ in range(4))
    for sale in sales:
        money[sale['channel']] += int(sale['minor'])
        units[sale['item'], sale['channel']] += int(sale['units'])
    assert money['DeliveryReceived'] + money['ShopRevenue'] == total('npcTurnover')
    assert money['ResidentPurchase'] == total('local') == total('spent') - total('imports')
    print(version, money, total('imports'), total('spent') / total('net'), total('advancedTicks') / total('lineTicks'))
    if version == 13:
        assert total('demand') == total('localUnits') + total('importUnits') + total('unmet') == 10368
        print('bread', units['bread','CapitalSaleSettled'], units['bread','ResidentPurchase'])
        for r in load('sectors', version):
            time[r['sector']] += int(r['lineTicks'])
            missing[r['sector']] += int(r['starvedTicks'])
        print({k:round(missing[k]/time[k], 5) for k in time})

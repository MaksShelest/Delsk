"""Проверка агрегатов Runner и восстановление таблиц E5.5, только стандартная библиотека."""
import argparse
import csv
import gzip
import hashlib
import json
import statistics
from collections import Counter, defaultdict
from pathlib import Path

HERE = Path(__file__).resolve().parent
DATA = HERE / 'observations.jsonl.gz'
TABLES = defaultdict(list)
FIELDS = ('lineTicks advancedTicks workPoints fullStaffTicks staffTicks workingTicks retainedTicks payrollMinor '
          'energyMinor outputUnits batches starvedTicks ownerTravelTicks ownerLoadedTicks ownerDrivingTicks '
          'ownerHarvestTicks ownerHandlingTicks equipmentTicks equipmentWorkTicks machineUnits manualUnits trips '
          'logisticsMinor externalSalesMinor internalSalesMinor productSalesMinor productSalesUnits importsMinor '
          'investmentMinor incomeMinor spendingMinor').split()
INTERVAL = ('contractsClosed fulfilled expired deliveryTicks waitingForPickupTicks incomingTicks reordered '
            'buyOrders filledBuyOrders roadFeesMinor roadWagesMinor roadRewardMinor paverCostMinor roadStages '
            'roadImprovements pavers vehicleTicks activeVehicleTicks emptyLegs manualLegs delegatedLegs '
            'volumeTicks capacityTicks delays importStockoutTicks comparablePurchases localSavingMinor remoteUnits').split()
BALANCE = ('wageBalanceMinor budgetMinor aidBudgetMinor reserve unmet residentPaidMinor aidPaidMinor earnedMinor '
           'residentConsumed aidConsumed need fundedMinor aidPurchased furniturePurchased missed targeted '
           'incomeOutsideBudgetMinor').split()


def collect(root):
    packed = []
    builds = {}
    for version in ('control','v1','v3','v4','trade-runs','v5','v6','final','audit','arrival'):
        path = root / version
        origin = root / ('v1' if version == 'trade-runs' else version)
        if not path.is_dir():
            continue
        head = origin / 'head'
        revision = head.read_text().strip() if head.exists() else '56145a98bd251c90920424c8f365ad3f3bfa07c3'
        files = sorted((origin/'bin').glob('*.dll')) + sorted((origin/'p').glob('real-v*.json'))
        builds[version] = dict(head=revision, sha256={f.name:hashlib.sha256(f.read_bytes()).hexdigest() for f in files})
        diff = origin/'diffsha'
        if diff.exists():
            builds[version]['trackedDiff'] = diff.read_text().split()[0]
        for file in sorted(path.glob('*.json')):
            if file.is_symlink():
                continue
            d = json.loads(file.read_text())
            if not isinstance(d, dict) or 'industrial' not in d:
                continue
            key = file.stem.split('.')[0]
            if key in ('solo','queue','clear','former','time12','time13','previous','ranking','again13') or key in ['D42','D43'] and d['ticks'] > 10000:
                key += '-' + str(d['ticks']//1000)
            row = dict(run=key, build=version, revision=revision, prefix='.json.' in file.name, **d)
            packed.append(json.dumps(row, ensure_ascii=False, separators=(',',':')))
    (HERE/'builds.json').write_text(json.dumps(builds,indent=2)+'\n')
    DATA.write_bytes(gzip.compress(('\n'.join(packed)+'\n').encode(), compresslevel=6, mtime=0))


def pct(n, d):
    return round(100*n/d, 3) if d else None


def activity(d, blocks, owner=None):
    rows = [r for b in blocks for k,r in b['actors'].items() if owner is None or k == owner]
    ticks = blocks[-1]['endTick'] - blocks[0]['startTick']
    a = {k:sum(r[k] for r in rows) for k in FIELDS}
    a.update(busy=pct(a['advancedTicks'], a['lineTicks']), technical=pct(a['workPoints'], 100*a['lineTicks']),
             starved=pct(a['starvedTicks'],a['lineTicks']), machineUse=pct(a['equipmentWorkTicks'],a['equipmentTicks']),
             travel=pct(a['ownerTravelTicks'],ticks*(d['count'] if owner is None and d['mode']!='solo' else 1)),
             workers=round(a['workingTicks']/ticks,3))
    if owner is not None:
        return a
    pop = sum(b['populationTicks'] for b in blocks)
    a.update(employment=pct(a['workingTicks'],pop), roster=pct(a['staffTicks'],pop), populationTicks=pop)
    live = [b.get('living',{}) for b in blocks]
    if live[-1]:
        a.update({k:sum(x[k] for x in live) for k in INTERVAL if k in live[0]})
        a.update({k:live[-1][k] for k in BALANCE})
        a['load'] = pct(a['volumeTicks'],a['capacityTicks'])
        a['firstVehicleTick'] = min((x['firstVehicleTick'] for x in live if x['firstVehicleTick']),default=None)
    return a


def analyze(d):
    key, t = d['run'], d['ticks']
    blocks = d['industrial']['windows']
    assert blocks[-1]['endTick'] == t and blocks[0]['startTick'] == 0
    totals = activity(d,blocks)
    ledger = d.get('ledgerReview',{})
    funds = Counter()
    for entry in d['accounts']:
        funds[entry['kind']] += entry['balanceMinor']
    money = sum(funds.values())
    assert money == d['initialMoneyMinor']+d['externalMoneyInMinor']-d['externalMoneyOutMinor']
    local = totals['internalSalesMinor']
    sales = totals['externalSalesMinor']+local+totals.get('residentPaidMinor',0)+totals.get('aidPaidMinor',0)
    if ledger:
        assert ledger['residents'] == totals['residentPaidMinor'] and ledger['city'] == totals['aidPaidMinor']
        assert ledger['earned'] - ledger['residents'] == funds['WagesSink']
    if d.get('trade'):
        assert sum(r['amountMinor'] for r in d['trade']['receipts']) == local, key
    actors = []
    for k,data in sorted(d['actors'].items(),key=lambda x:int(x[0])):
        owner = int(k)
        stats = activity(d,blocks,k)
        first = data['first']
        industry = next((p['industryId'] for p in d['startingSpecializationRoster'] if p['actorId']==owner),'')
        start = next((p['position'] for p in d['start'] if p['id']==owner),{})
        plants = [p for p in d['enterprises'] if p['ownerId']['value']==owner]
        cars = [e['tick'] for e in data['evolution'] if e.get('type')=='VehiclePurchased'
                and not e['itemId'].startswith('extractor_') and e['itemId']!='trakt_d1']
        row = dict(run=key,actor=owner,industry=industry,**start,cars=len(cars),car=min(cars,default=None),
                   machines=sum(x['ownerId']['value']==owner for x in d['equipment']),
                   machine=first.get('EquipmentPurchased'),level=max((p['level'] for p in plants),default=0),
                   II=first.get('level.2'),III=first.get('level.3'),IV=first.get('level.4'),V=first.get('level.5'),
                   cashMinor=blocks[-1]['actors'][k]['cashMinor'],freeMinor=blocks[-1]['actors'][k]['availableMinor'],
                   capitalMinor=d['capital'][owner-2]['totalMinor'],**stats)
        actors.append(row)
        for field in ('idleCauses','missingItems'):
            counter = Counter()
            for b in blocks:
                counter.update(b['actors'][k][field])
            for name,count in sorted(counter.items()):
                TABLES['stops'].append(dict(run=key,actor=owner,field=field,cause=name,ticks=count))
    TABLES['participants'].extend(actors)
    assert len(actors)==d['count']
    assert sum(r['cashMinor'] for r in actors) <= funds['Participant']
    world = {k:d[k] for k in ('run','build','prefix','seed','count','ticks','mode','map','profile','recording','profileSha',
                                'configHash','hash','commands','population','unemployed','initialMoneyMinor',
                                'externalMoneyInMinor','externalMoneyOutMinor','cpuMs','ms','peakMiB')}
    world.update(entrepreneurs=1 if d['mode']=='solo' else d['count'],
                 **totals,moneyMinor=money,treasuryMinor=funds['Treasury'],ledger=ledger.get('length'),
                 salesMinor=sales,b2b=pct(local,sales),cars=sum(a['cars'] for a in actors),
                 machines=sum(a['machines'] for a in actors),levels='/'.join(str(a['level']) for a in actors),
                 minFreeMinor=min(a['freeMinor'] for a in actors),maxWait=d['windows'][-1]['health']['worst'],
                 endWait=d['windows'][-1]['health']['current'])
    TABLES['worlds'].append(world)
    prior = 0
    for b,check in zip(blocks,d['windows'],strict=True):
        end = b['endTick']
        assert check['tick']==end
        state=b.get('living',{})
        assert state.get('errorMinor',0)==0
        TABLES['periods'].append(dict(run=key,end=end,elapsedMs=check['ms']-prior,population=check['population'],
                                      treasuryMinor=state.get('treasuryMinor'),moneyMinor=state.get('moneyMinor'),
                                      **activity(d,[b])))
        prior=check['ms']
        for channel in ('sales','imports'):
            for item,values in sorted(state.get(channel,{}).items()):
                TABLES['exchange'].append(dict(run=key,end=end,channel=channel,item=item,**values))


def summarize():
    for name,prefix in [('main','D'),('initialHoldout','H'),('holdout','V')]:
        group = [r for r in TABLES['worlds'] if r['run'].startswith(prefix) and r['run'][1:].isdigit()]
        if not group:
            continue
        members = [r for r in TABLES['participants'] if r['run'] in {g['run'] for g in group}]
        for industry in sorted({m['industry'] for m in members}):
            a=[r for r in members if r['industry']==industry]
            totals={k:sum(r[k] for r in a) for k in FIELDS}
            TABLES['industries'].append(dict(group=name,industry=industry,n=len(a),II=sum(x['level']>=2 for x in a),
                   busy=pct(totals['advancedTicks'],totals['lineTicks']),starved=pct(totals['starvedTicks'],totals['lineTicks']),
                   meanCapitalMinor=round(statistics.mean(x['capitalMinor'] for x in a)),**totals))
        for field in ('busy technical starved employment roster batches outputUnits productSalesMinor externalSalesMinor '
                      'internalSalesMinor b2b residentPaidMinor aidPaidMinor payrollMinor travel cars machines population '
                      'moneyMinor treasuryMinor minFreeMinor cpuMs peakMiB').split():
            values=[r[field] for r in group if r[field] is not None]
            TABLES['distribution'].append(dict(group=name,field=field,n=len(values),mean=round(statistics.mean(values),3),
                        median=statistics.median(values),minimum=min(values),maximum=max(values),
                        sd=round(statistics.pstdev(values),3),positive=sum(v>0 for v in values)))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--collect',type=Path)
    opt = parser.parse_args()
    if opt.collect:
        collect(opt.collect)
    known=set()
    with gzip.open(DATA,'rt',encoding='utf-8') as stream:
        for line in stream:
            doc=json.loads(line)
            assert doc['run'] not in known
            known.add(doc['run'])
            analyze(doc)
    lookup={r['run']:r for r in TABLES['worlds']}
    if 'base' in lookup:
        with (HERE.parent/'e5-4/worlds.csv').open(encoding='utf-8') as old:
            control=next(r for r in csv.DictReader(old) if r['run']=='D42-3-10000')
        for key in ('base','c2-v2'):
            if key in lookup:
                for k in ('hash','commands','configHash','profileSha','batches','cars','machines','lineTicks',
                          'advancedTicks','workingTicks','outputUnits','starvedTicks'):
                    assert str(lookup[key][k])==control[k],(key,k)
    # Сравнение сборок отделено от воспроизводимости одного бинарного файла.
    # Хеши v5 и arrival на позднем D42 различаются. Сохраняем обе ленты по SHA
    # и сравниваем отдельно каждую хозяйственную величину и обе серии повторов.
    comparisons=[('repeat','D42'),('repeat43','D43'),('solo-10','N1'),('check42','D42'),
                 ('dense','N10final'),('six','N6')]
    for t in (10,20,30):
        comparisons.extend([(f'time12-{t}',f'former-{t}'),(f'time13-{t}','D42' if t==10 else f'D42-{t}'),
                            (f'again13-{t}',f'time13-{t}')])
        if t<=20:
            comparisons.extend([(f'previous-{t}','D42' if t==10 else 'D42-20'),
                                (f'ranking-{t}',f'time13-{t}')])
    for run,base in comparisons:
        if run not in lookup or base not in lookup:
            continue
        a,b=lookup[run],lookup[base]
        same={k:a[k]==b[k] for k in ('hash','commands','profileSha','configHash')}
        assert same['profileSha'] and same['configHash'],(run,base)
        exclude={'hash','commands','run','prefix','build','cpuMs','ms','peakMiB'}
        changes=[k for k in a if k not in exclude and a[k]!=b[k]]
        TABLES['repeats'].append(dict(run=run,comparison=base,build=a['build'],comparedBuild=b['build'],
                                      **same,changedWorldColumns=','.join(changes)))
        if run in ('time13-20','time13-30') and a['build']!=b['build']:
            assert not changes,(run,base,changes)
        else:
            assert all(same.values()),(run,base,same)
    summarize()
    for name,rows in TABLES.items():
        with (HERE/(name+'.csv')).open('w',encoding='utf-8',newline='') as stream:
            writer=csv.DictWriter(stream,fieldnames=dict.fromkeys(k for r in rows for k in r),lineterminator='\n')
            writer.writeheader()
            writer.writerows(rows)
    runs=[r for r in TABLES['worlds'] if not r['prefix']]
    print(len(runs),'запусков',sum(r['ticks'] for r in runs),'тиков без двойного учёта срезов')

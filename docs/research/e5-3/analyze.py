"""Recalculate the E5.3 tables from compact observations. Money stays in minor units."""
import argparse
import csv
import gzip
import json
from pathlib import Path
from run import PLAN

HERE = Path(__file__).resolve().parent
SOURCES = HERE / 'observations.jsonl.gz'
META = ('seed count ticks mode recording map profile profileSha configHash hash commands ms cpuMs peakMiB '
        'phaseMs startingSpecializationRoster start movement delays windows vehicleTicks idleTicks xp '
        'harvest areas remaining capital plans population unemployed initialMoneyMinor externalMoneyInMinor '
        'externalMoneyOutMinor').split()


def extract(key, doc):
    data = {'run': key, **{k: doc.get(k) for k in META}}
    # No command, observation or event logs. Keep per-actor counts, cash flows and dates.
    actors = {}
    for actor, row in doc['actors'].items():
        actors[actor] = {
            'metrics': {k: v for k, v in row['metrics'].items() if '.' not in k or k.startswith((
                'in.', 'out.', 'n.', 'last.', 'line.', 'machine.', 'paid.', 'action.', 'goal.', 'transport.', 'reject.',
                'NotGenerated.', 'actual.', 'target.', 'Review.', 'Investment.', 'Appraise.', 'Stock.', 'hire.',
                'extracted.', 'valley.', 'east.', 'middle.', 'west.', 'handling.'))},
            'first': row['first'], 'position': row['position'],
            'evolution': [ev for ev in row['evolution'] if ev.get('type') in
                          ('EquipmentPlaced', 'VehiclePurchased', 'HandcartPurchased', 'WorkshopModernizationCompleted',
                           'StorageConstructionCompleted', 'TransportRouteSet') or ev.get('goal')],
        }
        m = actors[actor]['metrics']
        assert m['initial'] + m.get('in', 0) - m.get('out', 0) == m['cash']
    data['actors'] = actors
    for group, fields in [
            ('enterprises', 'id ownerId enabled reasonCode completedBatches recipeId level inputId outputId'),
            ('equipment', 'id ownerId typeId mode reasonCode completedCycles position storageId deployed'),
            ('logistics', 'id ownerId vehicleId reasonCode completedTrips dispatchCount enabled inboundEnabled')]:
        data[group] = [{k: row.get(k) for k in fields.split()} for row in doc[group]]
    data['stock'] = doc['stock']
    data['money'] = sum(a['balanceMinor'] for a in doc['accounts'])
    assert data['money'] == doc['initialMoneyMinor'] + doc['externalMoneyInMinor'] - doc['externalMoneyOutMinor']
    return data


def write_sources(directory):
    packed = []
    for key in ['before', 'index', 'A42-stage', 'B42-stage', 'B137-stage', 'B42-recheck', 'D42-repeat',
                'D42-3-30000-stage', 'D43-6-1000-stage', 'D44-10-1000-stage', 'D46-6-1000s-stage'] + PLAN:
        path = directory / (key + '.json')
        if not path.exists():
            print('missing', key)
            continue
        row = extract(key, json.loads(path.read_text(encoding='utf-8')))
        packed.append(json.dumps(row, ensure_ascii=False, separators=(',', ':')))
    SOURCES.write_bytes(gzip.compress(('\n'.join(packed)+'\n').encode(), mtime=0))


def unit(d, owner, row, cap):
    m, first = row['metrics'], row['first']
    def count(k):
        return m.get(k, 0)
    def sums(prefix):
        return sum(v for k, v in m.items() if k.startswith(prefix))
    plants = [e for e in d['enterprises'] if e['ownerId']['value'] == owner]
    moves = [e for e in d['movement']['objects'] if e['owner'] == owner]
    xp = [x for x in d['xp'] if x['owner']['value'] == owner]
    start = next((p['position'] for p in (d['start'] or []) if p['id'] == owner), {})
    industry = next((p['industryId'] for p in d['startingSpecializationRoster'] if p['actorId'] == owner), '')
    machines = {x['id']['value'] for x in d['equipment'] if x['ownerId']['value']==owner}
    vehicles = [str(x['id']) for x in moves if x['kind'] == 'Vehicle' and x['id'] not in machines]
    cars = [e['tick'] for e in row['evolution'] if e.get('type')=='VehiclePurchased'
            and not e['itemId'].startswith('extractor_')]
    assert len(cars) + len(machines) == count('n.VehiclePurchased')
    def telemetry(name):
        return None if d[name] is None else sum(d[name].get(k,0) for k in vehicles)
    earning = count('product')+count('raw')+count('in.ServicePayment')
    cost = sum(count('out.' + x) for x in ('Wages','Energy','LogisticsWages','EquipmentTravelWages',
                                             'RoadPrincipal','Hiring','EquipmentWages','ImportPurchase',
                                             'ResourcePurchase','DeliveryFunding','ServiceFunding'))
    return dict(run=d['run'], npc=owner, field=industry, start=f"{start.get('x','')},{start.get('z','')}",
                firstPaid=min((first[k] for k in ('product', 'raw') if k in first), default=None),
                firstProduct=first.get('product'), lastBatch=count('last.ProductionCompleted'),
                lastMovement=count('last.MovementArrived'), lastMachine=count('last.EquipmentCycleCompleted'),
                batches=count('n.ProductionCompleted'), output=count('output'), sold=count('productUnits'),
                sales=count('product'), raw=count('raw'), income=count('in'), spending=count('out'),
                cash=m['cash'], available=m['free'], change=m['cash']-m['initial'],
                operatingProxy=earning-cost+count('in.DeliveryRefund')+count('in.ServiceRefund'), capital=cap['totalMinor'], goods=cap['stockMinor'],
                property=sum(cap[k] for k in ('landMinor','buildingsMinor','equipmentMinor')),
                debt=cap['liabilitiesMinor'], level=max((p['level'] for p in plants), default=0),
                xp=max((x['total'] for x in xp),default=0), tech=max((x['technologyLevel'] for x in xp),default=0),
                experienceGate=m.get('target.NotGenerated.ExpandEnterprise.IndustryExperience'),
                II=first.get('level.2'), III=first.get('level.3'), IV=first.get('level.4'), V=first.get('level.5'),
                lineTicks=sums('line.'), working=count('line.Working'), noInputs=count('line.NoInputs'),
                noMoney=count('line.NoMoney'), starved=count('starvedWithoutStaff'), paused=count('line.UserPaused'), noStaff=count('line.NoStaff'), noSpace=count('line.NoOutputSpace'),
                busy=count('busy'), travel=count('travel'), distance=count('distance'), loaded=count('loadedDistance'),
                cart=first.get('HandcartPurchased'), cartTrips=count('cartTrips'), car=min(cars,default=None),
                cars=len(cars), machine=first.get('EquipmentPurchased'),
                machines=count('n.EquipmentPurchased'), cycles=sum(x['completedCycles'] for x in d['equipment']
                                                                  if x['ownerId']['value']==owner),
                machineWork=count('machine.Working'), machineFull=count('machine.NoOutputSpace'),
                services=count('n.ServicePartDelivered'), serviceRevenue=count('in.ServicePayment'),
                trips=count('n.LogisticsTripCompleted'), entries=count('n.TrafficCellEntered'),
                vehicleTicks=telemetry('vehicleTicks'),
                noLeg=telemetry('idleTicks'),
                conflicts=sum(s['conflicts'] for s in moves), waits=sum(s['totalWait'] for s in moves),
                maxWait=max((s['maxWait'] for s in moves),default=0), endWait=max((s['waitTicks'] for s in moves),default=0),
                cyclesSeen=sum(s['cycles'] for s in moves), stops=count('n.MovementBlocked'),
                warnings=sum(s['longWait'] for s in moves), manual=count('n.HarvestCompleted'),
                allHarvest=sums('extracted.'), east=sums('east.'), middle=sums('middle.'), west=sums('west.'))


def world(d, rows):
    def total(k):
        return None if any(x[k] is None for x in rows) else sum(x[k] for x in rows)
    def maximum(k):
        return max(x[k] for x in rows)
    def zone(area, name):
        return sum(v for k,v in d[area].items() if k.startswith(name+'.'))
    def occupancy():
        return round(100*total('working')/total('lineTicks'),2) if total('lineTicks') else None
    h = d['movement']['objects']
    key = d['run']
    if key not in ('before','index'):
        assert d['ticks']==d['movement']['tick'] and len(rows)==d['count']
        assert d['windows'][-1]['tick']==d['ticks']
        assert sum(p['completedBatches'] for p in d['enterprises'])==total('batches')
        for move in h:
            if (move['warning'] or move['maxWait']>=500 or
                    move['totalWait']>=500 and move['longWait']>=2 and move['lastProgress']<move['lastConflict']):
                print('REVIEW', key, move['id'], move['worstTick'], move['worstReason'], move['maxWait'], move['waitTicks'], move['totalWait'], move['lastProgress'])
        for a in rows:
            summary = [next(x for x in w['health']['actors'] if x['key']==a['npc']) for w in d['windows']]
            assert all(x['batches']<=y['batches'] for x,y in zip(summary,summary[1:]))
            if d['ticks']>=10000 and d['ticks']-summary[-1]['lastProgress']>1000:
                print('CHECK MOVEMENT',key,a['npc'],summary[-1]['lastProgress'],summary[-1]['goal'])
            if d['ticks']>=10000 and d['ticks']-a['lastBatch']>3000:
                print('LATE GAP',key,a['npc'],d['ticks']-a['lastBatch'])
    return dict(run=key,ticks=d['ticks'],seed=d['seed'],npcs=len(rows),policy=d['mode'],map=d['map'],economy=d['profile'],
                firstPaid=min((x['firstPaid'] for x in rows if x['firstPaid']),default=None),
                batches=total('batches'),output=total('output'),sold=total('sold'),sales=total('sales'),raw=total('raw'),
                utilization=occupancy(),active=d['population']-d['unemployed'],population=d['population'],
                carts=sum(bool(x['cart']) for x in rows),cartTrips=total('cartTrips'),cars=total('cars'),
                machines=total('machines'),cycles=total('cycles'),trips=total('trips'),services=total('services'),
                serviceRevenue=total('serviceRevenue'),distance=total('distance'),travel=total('travel'),loaded=total('loaded'),
                vehicleTicks=total('vehicleTicks'),noLeg=total('noLeg'),entries=total('entries'),
                conflicts=total('conflicts'),waits=total('waits'),maxWait=maximum('maxWait'),endWait=maximum('endWait'),
                warnings=total('warnings'),stops=total('stops'),level=maximum('level'),
                II=sum(x['level']>=2 for x in rows),III=sum(x['level']>=3 for x in rows),
                IV=sum(x['level']>=4 for x in rows),V=sum(x['level']>=5 for x in rows),
                cash=total('cash'),capital=total('capital'),east=zone('harvest','east'),middle=zone('harvest','middle'),
                west=zone('harvest','west'),stockStart=sum(d['areas'].values()),stockEnd=sum(d['remaining'].values()),
                ms=d['ms'],cpuMs=d['cpuMs'],tps=round(d['ticks']*1000/d['ms'],2),peakMiB=d['peakMiB'],
                hash=d['hash'],commands=d['commands'])


def tables(strict=False):
    people, worlds = [], []
    rosters = {}
    for line in gzip.decompress(SOURCES.read_bytes()).splitlines():
        d = json.loads(line)
        rosters[d['run']] = d['startingSpecializationRoster']
        if not d.get('movement'):
            continue
        rows = [unit(d, int(k), a, cap) for (k,a),cap in zip(d['actors'].items(),d['capital'],strict=True)]
        people.extend(rows)
        worlds.append(world(d,rows))
    keyed = {x['run']: x for x in worlds}
    for control, other in [('before','index'),('D42-repeat','D42-3-10000m'),('B42-stage','B42-recheck')]:
        if control in keyed and other in keyed:
            assert all(keyed[control][k] == keyed[other][k] for k in ('hash','commands')), (control,other)
    if strict:
        assert len(keyed) == len(worlds) and set(PLAN) <= set(keyed)
        for k in PLAN:
            row = keyed[k]
            assert row['ticks'] == int(k.split('-')[-1].rstrip('ms'))
            assert row['npcs'] == int(k.split('-')[1])
            assert row['maxWait'] < 500 and row['endWait'] < 500, k
        for key in ('42-3-10000', '137-3-20000'):
            assert rosters['C'+key] == rosters['D'+key+'m']
        full = HERE/'city10.json'
        if full.exists():
            lab = json.loads(full.read_text(encoding='utf-8'))
            assert lab['manifest']['stateHash'] == keyed['D42-3-10000']['hash']
        print('plan', len(PLAN), 'worlds,',sum(keyed[k]['ticks'] for k in PLAN),'ticks')
    for name, result in [('participants',people),('worlds',worlds)]:
        with (HERE/(name+'.csv')).open('w',newline='',encoding='utf-8') as f:
            writer = csv.DictWriter(f, fieldnames=result[0].keys(), lineterminator='\n')
            writer.writeheader()
            writer.writerows(result)
    print(len(worlds), 'worlds,',sum(x['ticks'] for x in worlds), 'ticks')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--pack', type=Path)
    parser.add_argument('--require-plan', action='store_true')
    args = parser.parse_args()
    if args.pack:
        write_sources(args.pack)
    tables(args.require_plan)

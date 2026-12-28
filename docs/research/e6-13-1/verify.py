"""Проверка лент, грузов и переносимых точек при восстановлении исследования."""
from collections import Counter
import hashlib
import json
from pathlib import Path
import sys
import zipfile


def prefix(historical,restored):
    last=json.loads((restored/'run/summary.json').read_bytes())['tick']
    for group in ('commands','events','ledger'):
        k='submittedAtTick' if group=='commands' else 'tick'
        end=last-1 if group=='commands' else last
        count=0
        with (historical/'run'/(group+'.jsonl')).open('rb') as expected, (restored/'run'/(group+'.jsonl')).open('rb') as actual:
            for row in expected:
                if json.loads(row)[k]>end:
                    break
                assert row==actual.readline(),(group,count)
                count+=1
            assert not actual.readline()
        print(group,count,'OK')


def checkpoint(path):
    with zipfile.ZipFile(path) as a:
        tick=int(path.stem.split('-')[-1])
        header=json.loads(a.read('recovery.json'))
        state=json.loads(a.read('recovery.json.economy-t%d.json'%tick))
        assert tick==state['tick'] and not any(w['living']['errorMinor'] for w in state['industrial']['windows'])
        assert a.testzip() is None
        for part in json.loads(header['payloadJson']):
            key=part['sha256']
            raw=a.read('recovery.json.parts/'+key+'.gz')
            assert len(raw)==part['bytes'] and hashlib.sha256(raw).hexdigest()==key
        with path.open('rb') as f:
            print(path.name,state['stateHash'],hashlib.file_digest(f,'sha256').hexdigest())


def contracts(folder):
    # Считаем только события. Увиденное состояние очереди ещё не договор.
    created=0
    reviews=[]
    with (folder/'run/events.jsonl').open('rb') as f:
        for line in f:
            if b'"DeliveryContractCreated"' in line:
                created+=1
            if b'"type":"RouteReview"' in line:
                e=json.loads(line)
                reviews.append((e['tick'],e['entityId'],e['reasonCode']))
    print(folder.name,'Договоры поставки',created,'Разбор маршрутов',reviews)


def resumed(folder):
    """Замкнувшиеся маршруты и фактическая разгрузка после контрольной точки."""
    run=folder/'run'
    state=json.loads((run/'final-state.json').read_bytes())
    money=sum(a['balanceMinor'] for a in state['accounts'])
    assert all(a['balanceMinor']>=0 for a in state['accounts'])
    assert money==state['initialMoneyMinor']+state['externalMoneyInMinor']-state['externalMoneyOutMinor']
    stats=json.loads((run/'economy-diagnostics.json').read_bytes())
    assert not any(w['living']['errorMinor'] for w in stats['industrial']['windows'])
    print(folder.name,state['tick'],stats['stateHash'],'Баланс',money)
    closed=set()
    with (run/'events.jsonl').open('rb') as f:
        for line in f:
            if b'"type":"Route' not in line and b'"type":"HaulClosed"' not in line:
                continue
            e=json.loads(line)
            route=e['entityId']
            if e['type']=='RouteReview':
                closed.add(route)
            if (route in closed or e['type']=='RouteFinishing') and e['type'] in {
                    'RouteReview','RouteUnloaded','RouteFinishing','RouteCompleted','RouteCancelled','HaulClosed'}:
                print(e['tick'],route,e['type'],e['itemId'],e['quantity'],e['reasonCode'])
    with (run/'decision-journal.jsonl').open('rb') as f:
        for line in f:
            if b'FinishDelivery' not in line:
                continue
            e=json.loads(line)
            decision=e['data']
            if decision['status']=='selected':
                print(e['firstTick'],e['actor'],decision['action'],decision['reason'],decision.get('item'))


def fleet(folder):
    run=folder/'run'
    data=json.loads((run/'economy-diagnostics.json').read_bytes())
    closed=[r for r in data['routeCycles'] if r['status']=='completed']
    state=json.loads((run/'final-state.json').read_bytes())
    lines=state['logistics']
    used={v['vehicle']:v['actor'] for v in data['transport']}
    print(folder.name,'Завершено маршрутов',len(closed),'без погрузки',
          sum(not (r['loaded'] or r['delivered'] or r['sold']) for r in closed))
    print('Машина, владелец, поездки, пауза, максимальный простой, текущий, главная причина')
    for key,car in data['vehicles'].items():
        idle=car['idle']
        why=Counter(idle['byReason'])
        print(key,used.get(int(key)),car['automaticTrips'],why['UserPaused'],idle['longest'],idle['current'],why.most_common(1))
    # У остановленной линии могут быть открыты оба направления. Причина
    # UserPaused сама по себе не устанавливает ни запрет, ни его длительность.
    by_pause=sorted(data['vehicles'],key=lambda k:data['vehicles'][k]['idle']['byReason'].get('UserPaused',0))
    for key in by_pause[-2:]:
        routes=[r['end'] for r in closed if r['vehicle']==int(key)]
        work=Counter()
        for w in data['transport']:
            if w['vehicle']==int(key):
                work[w['start']//10000]+=w['cycles']
        print(key,'Завершено за периоды',sorted(work.items()),'Последнее завершение маршрута',max(routes,default=None))
        sites={x['enterpriseId']['value'] for x in lines if x.get('vehicleId')==int(key)}
        for x in lines:
            if x['enterpriseId']['value'] in sites:
                print('Линия',x['id']['value'],x['enterpriseId']['value'],x.get('vehicleId',0),
                      x['enabled'],x['inboundEnabled'],len(x['queue']),x['reasonCode'],x['completedTrips'])
    acts=Counter()
    for line in (run/'decision-journal.jsonl').open('rb'):
        if not any(k in line for k in (b'SupplySeries',b'ResumeFreight',b'DispatchPaid',b'EntryReview',b'DispatchDistribution')):
            continue
        row=json.loads(line)
        x=row['data']
        if x['action']=='EntryReview' and x.get('item') in ['chip','spare','motor']:
            acts[x.get('item'),x['reason']]+=row['repeats']
        if x['action'] in ('SupplySeries','ResumeFreight','DispatchPaid','DispatchDistribution') and x['status']=='selected':
            acts[x['action'],x['reason']]+=row['repeats']
    print(acts.most_common())


if __name__=='__main__':
    if sys.argv[1]=='prefix':
        prefix(*map(Path,sys.argv[2:]))
    elif sys.argv[1]=='contracts':
        for path in sys.argv[2:]:
            contracts(Path(path))
    elif sys.argv[1]=='resumed':
        for path in sys.argv[2:]:
            resumed(Path(path))
    elif sys.argv[1]=='fleet':
        for path in sys.argv[2:]:
            fleet(Path(path))
    else:
        for path in sorted(Path(sys.argv[1]).glob('K*.zip')):
            checkpoint(path)

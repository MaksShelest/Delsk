"""Доставки из первичных событий без воспроизведения команд.

Поток 1 — все прямые поручения (включая носильщиков) и маршрутные задания.
Поток 2 — пробег машин, в том числе личное вождение. Не суммировать эти два среза.
"""
from collections import Counter, defaultdict
from pathlib import Path
import csv
import json
import re
import sys
import zipfile


HERE=Path(__file__).resolve().parent
OLD={x['item']:int(x['old']) for x in csv.DictReader((HERE/'data/volumes.csv').open())}
NAMES=['FreightUnitsReceived','LogisticsTripCompleted','RouteUnloaded','RouteSold','RouteCompleted',
       'RouteCancelled','RouteConfigured','ImportPurchased','WholesaleSale','ProductionCompleted','VehiclePurchased']
MATCH=re.compile(b'"type":"('+b'|'.join(t.encode() for t in NAMES)+b')"')


def measured(path,name):
    z=zipfile.ZipFile(path) if path.is_file() else None
    def source(file):
        return z.open(name+'/run/'+file) if z else (path/'run'/file).open('rb')
    def data(file):
        with source(file+'.json') as f:
            return json.load(f)
    d=data('economy-diagnostics')
    settings=data('scenario')
    end=d['tick']
    summary=data('summary')
    assert summary['stateHash']==d['stateHash'] and summary['status']=='succeeded' and end==summary['tick']
    if name in ('H42','G42','K42'):
        controls=csv.DictReader((HERE.parent/'e6-13-1/data/diagnostics.csv').open())
        assert end==70000 and next(x['state'] for x in controls if x['world']==name)==summary['stateHash']
    scale={i['id']:i['unitVolume'] for i in settings['items']}
    assert scale.keys()==OLD.keys()
    if name[0] in 'HGK':
        assert scale==OLD
    # Правый конец входит в период. Сумма всех тиков и позднее окно.
    blocks=[(0,Counter()),(end-10000,Counter())] if end>10000 else [(0,Counter())]
    firms={b['id']['value']:b['typeId'] for b in data('final-state')['buildings'] if b['kind']=='Production'}
    active=defaultdict(set)
    for w in d['industrial']['windows']:
        for p in w['production'].values():
            for start,r in blocks:
                if p['start']>=start:
                    active[start].add(p['enterprise'])
                    r['plantTicks']+=p['ticks']
                    r['energy']+=p['energyMinor']
                    r['productionWages']+=p['laborMinor']
    for start,r in blocks:
        r['sites']=len(active[start])
        r['sectors']=len({firms[i] for i in active[start]})
        for v in d['transport']:
            if v['start']<start: continue
            for key in ('delivered','distance','empty','work','potential','emptyCapacityDistance',
                        'cycles','payroll','legs','urgentTrips','below20','departureVolume','departureCapacity'):
                r[key]+=v[key]
            r['emptyLegs']+=sum(v['reasons'].get(k,0) for k in ('Empty','FetchingEmpty','ReturningEmpty'))
            if scale!=OLD:
                cargo=v.get('cargo',{})
                assert cargo.get('unknown',0)==0
                for key in ('units','delivered118','work118'):
                    r['truck'+key]+=cargo.get(key,0)
        if scale==OLD:
            r.update(truckdelivered118=r['delivered'],truckwork118=r['work'])
        assert r['empty']<=r['distance'] and r['work']<=r['potential']-r['emptyCapacityDistance']
    routes=defaultdict(set)
    bins=defaultdict(Counter)
    with source('events.jsonl') as f:
        for line in f:
            if not MATCH.search(line): continue
            e=json.loads(line)
            t,k,item,q,m,job=e['tick'],e['type'],e['itemId'],e['quantity'],e['amountMinor'],e['entityId']
            if k in ('RouteConfigured','RouteCancelled'):
                routes.pop(job,None)
                continue
            if k in ('RouteUnloaded','RouteSold') and q>0:
                routes[job].add((item,e['reasonCode'],k))
            for start,r in blocks:
                if t<=start: continue
                if k=='VehiclePurchased':
                    r['purchases']+=1
                elif k=='ProductionCompleted':
                    r['output']+=q
                    r['batches']+=1
                elif k in ('LogisticsTripCompleted','RouteCompleted'):
                    r['trips']+=1
                    if k=='RouteCompleted':
                        r['itineraries']+=1
                        r['combined']+=int(len(routes[job])>1)
                        r['extraDrops']+=max(0,len(routes[job])-1)
                        continue
                    r['direct']+=1
                    r['small']+=int(q<=2)
                    r['directUnits']+=q
                    r['directMinor']+=m
                elif k in ('FreightUnitsReceived','RouteUnloaded','RouteSold'):
                    r['deliveredUnits']+=q
                    r['physical']+=scale[item]*q
                    r['oldScale']+=OLD[item]*q
                    if k!='FreightUnitsReceived': r['multiUnits']+=q
                elif k in ('ImportPurchased','WholesaleSale'):
                    stem='import' if k=='ImportPurchased' else 'wholesale'
                    r[stem+'Quantity']+=q
                    r[stem+'Payments']+=1
                    r[stem+'Money']+=m
                    r[stem+'Small']+=int(q<=2)
                    r[stem+'Over12']+=int(q>12)
                    bins[start,stem][q]+=1
            if k=='RouteCompleted':
                routes.pop(job,None)
    with source('ledger.jsonl') as f:
        for line in f:
            if not (b'LogisticsWages' in line or b'RoadPrincipal' in line or b'VehiclePurchase' in line): continue
            a=json.loads(line)
            for start,r in blocks:
                if a['tick']>start:
                    r[a['reason'].split(':')[0]]+=a['amountMinor']
    for start,r in blocks:
        for stem in ('import','wholesale'):
            distribution=bins[start,stem]
            count=sum(distribution.values())
            assert count==r[stem+'Payments']
            for percentile in (50,90,100):
                limit=count*percentile
                for q,n in sorted(distribution.items()):
                    limit-=100*n
                    if limit<=0:
                        r[stem+str(percentile)]=q
                        break
        yield dict(world=name,start=start,end=end,state=summary['stateHash'],**dict(sorted(r.items())))
    if z: z.close()


if __name__=='__main__':
    for record in measured(Path(sys.argv[1]),sys.argv[2]):
        print('E614', json.dumps(record,separators=(',',':')))

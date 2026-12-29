"""Сверка нескольких способов исполнения и первых интервалов длинных прогонов."""
from pathlib import Path
import json,sys
from collect import read, sha, write, DATA

def verify(home,dest=DATA):
    proof=home/'proof2'
    matrix=home/'final'
    rows=[]
    def pair(name,previous,new,mode=False):
        a,b=previous/'run',new/'run'
        old,current=read(a/'summary.json'),read(b/'summary.json')
        assert old['status']==current['status']=='succeeded'
        for k in ('stateHash','controllerStateHash','flows','accounts','tick'):
            assert old[k]==current[k],(name,k)
        if mode:assert old['researchMode']=='fast' and current['researchMode']=='scientific'
        files={}
        for filename in ['commands.jsonl','events.jsonl','ledger.jsonl']:
            files[filename]=sha(a/filename)
            assert files[filename]==sha(b/filename),(name,filename)
        start=read(b/'run-progress.json')['startTick']
        rows.append(dict(name=name,source=previous.name,target=new.name,start=start,end=current['tick'],
            state=current['stateHash'],controller=current['controllerStateHash'],files=files))
    trial=proof/'E-42-1200-fast'
    pair('modes',trial,proof/'E-42-1200-scientific',True)
    pair('load',trial,proof/'resume')
    pair('legacy',home/'control/E-42-6000-fast',proof/'legacy')
    pair('long',matrix/'C-100-24000-fast',home/'resumed24')
    for seed,total in [(42,50000),(100,24000),(101,24000)]:
        short=matrix/f'C-{seed}-6000-fast/run'
        long=matrix/f'C-{seed}-{total}-fast/run'
        checks={}
        for name in ['events.jsonl','commands.jsonl','ledger.jsonl']:
            source=short/name
            with open(long/name,'rb') as f:assert f.read(source.stat().st_size)==source.read_bytes(),(seed,name)
            checks[name]=sha(source)
        rows.append(dict(name='prefix',seed=seed,ticks=total,matched=6000,files=checks))
    tests=home/'scenarios'
    for model in ('sputnik20','muravey70','eger70','vector200','trakt_d1'):
        series=[read(tests/f'drive-{model}-{p}.json') for p in (100,110,120)]
        assert all(x['distance']==96000 and x['eta']==x['actual'] for x in series)
        assert len({(x['speed'],x['fees']) for x in series})==1
        assert series[0]['actual']>series[1]['actual']>series[2]['actual']
        rows.append(dict(name='drive',model=model,series=series))
    for t in (100,150,170):
        x=read(tests/f'joint-{t}.json')
        assert sum(p['amountMinor'] for p in x['pay'])==x['order']['budget']
        assert len({p['creditAccount']['value'] for p in x['pay']})==2
        assert x['tick']<x['order']['expires']
        rows.append(dict(name='joint',duration=t,start=x['start'],end=x['tick'],deadline=x['order']['expires'],
            payments=x['pay'],accounts=x['accounts'],hash=sha(tests/f'joint-{t}.json')))
    # Сопоставляем вместимость при открытии и полный заказ без входного запаса.
    ready=read(matrix/'H-42-6000-fast/run/scenario.json')
    opening=read(tests/'joint-100.json')['order']
    capacities={a['inventoryCapacity'] for a in ready['participants']}
    assert len(capacities)==1
    capacity=next(iter(capacities))
    volume={i['id']:i['unitVolume'] for i in ready['items']}
    shipment=[]
    for part in opening['parts']:
        recipe=next(r for r in ready['recipes'] if r['outputItem']==part['item'] and
                    r['id'] in ('assemble_drive','make_prochip'))
        batches=-(-part['quantity']//recipe['outputQuantity'])
        for item in recipe['inputs']:
            n=item['quantity']*batches
            size=volume[item['itemId']]
            per_trip=capacity//size
            shipment.append(dict(recipe=recipe['id'],product=part['item'],units=part['quantity'],batches=batches,
                material=item['itemId'],need=n,unitVolume=size,totalVolume=n*size,capacity=capacity,
                trips=-(-n//per_trip),fits=n*size<=capacity))
    write(dest/'kit_inputs.csv',shipment)
    trial=tests/'partial-100.json'
    x=read(trial)
    evidence=[e for e in x['events'] if e['entityId']==x['order']['id']]
    assert any(e['type']=='KitAccepted' for e in evidence)
    if not x['pay']:
        assert x['tick']==x['order']['expires']
        assert any(e['type']=='KitExpired' for e in evidence)
        assert not any(e['type']=='KitCompleted' for e in evidence)
    else:
        assert sum(p['amountMinor'] for p in x['pay'])==x['order']['budget']
        assert any(e['type']=='KitCompleted' for e in evidence)
    rows.append(dict(name='partial',start=x['start'],end=x['tick'],deadline=x['order']['expires'],
        payments=x['pay'],accounts=x['accounts'],decisions=x['decisions'],events=evidence,hash=sha(trial)))
    x=read(tests/'distribution.json')
    events=x['route']
    delivered=[e for e in events if e['type']=='RouteUnloaded']
    assert {e['itemId'] for e in delivered}=={'bread','flour'} and len({e['entityId'] for e in delivered})==1
    assert any(e['type']=='RouteCompleted' for e in events)
    rows.append(dict(name='distribution',loads=delivered,hash=sha(tests/'distribution.json')))
    rows.extend(dict(name='replay',test=r['test'],tick=r['tick'],state=r['hash'],commands=len(r['commands']),
                     file=f.name,digest=sha(f)) for f in sorted(tests.glob('replay-*.json')) if (r:=read(f)))
    assert sum(x['name']=='replay' for x in rows)>=30
    (dest/'validation.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2)+'\n')

if __name__=='__main__':verify(*map(Path,sys.argv[1:]))

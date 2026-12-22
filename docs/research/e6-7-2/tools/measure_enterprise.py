"""E6.7.2. Пересчитать опубликованные агрегаты из журналов и проверить пары."""
from collections import Counter, defaultdict
from pathlib import Path
import json
import sys

from enterprise import DOC, run
sys.path.insert(0,str(DOC.parent/'e6-7/tools'))
from measure import inspect, table, read

TYPES={p['id']:p['technical'] for p in read(run.CFG/'npc-policies.json')}


def receipts(path, metrics, out):
    with (path/'commands.jsonl').open() as stream:
        targets={c['commandId']:tuple(c['action']['target'][k] for k in ('x','z'))
                 for line in stream if (c:=json.loads(line)['command'])['action']['kind']=='MoveTo'}
    purchases, attempts = {}, {}
    longest=0
    with (path/'events.jsonl').open() as stream:
        for e in map(json.loads,stream):
            kind=e['type']
            if kind not in ('CommandRejected','ShopPurchase','GoodsCollected'):
                continue
            tick,who,ref,q=e['tick'],e['actorId']['value'],e['entityId'],e['quantity']
            if kind=='ShopPurchase':
                assert ref not in purchases
                purchases[ref]=dict(actor=who,item=e['itemId'],start=tick,units=q,pending=q,wait=0,age=0)
            elif kind=='GoodsCollected':
                r=purchases[ref]
                age=tick-r['start']
                assert (who,e['itemId'],int(e['reasonCode']))==(r['actor'],r['item'],age)
                assert 0<q<=r['pending']
                r['pending']-=q
                r['wait']+=q*age
                r['age']=age
                longest=max(longest,age)
            elif e['reasonCode']=='NoPath':
                metrics['paths']+=1
                if e['commandId'] in targets:
                    k=who,targets[e['commandId']]
                    metrics['again120']+=int(tick-attempts.get(k,-121)<=120)
                    attempts[k]=tick
    for ref,r in purchases.items():
        out['receipts'].append(dict(run=path.parent.name,receipt=ref,**r))
        metrics.update(purchased=r['units'],waiting=r['pending'],waitTicks=r['wait'],
                       missing=int(r['pending']>0),immediate=int(r['pending']==r['age']==0))
    assert metrics['purchased']-metrics['waiting']==out['worlds'][-1]['shelfUnits']
    assert len(purchases)==out['worlds'][-1]['shelfOrders']
    metrics['longestWait']=longest
    metrics['oldest']=max((6000-r['start'] for r in purchases.values() if r['pending']),default=0)


def diagnose(folder, out):
    key=folder.name
    diag=read(folder/'run/economy-diagnostics.json')
    m=Counter()
    receipts(folder/'run',m,out)
    idle,causes,detail=Counter(),Counter(),Counter()
    actors=defaultdict(Counter)
    for window in diag['industrial']['windows']:
        for actor,row in window['actors'].items():
            idle.update(row['idleReasons'])
            causes.update(row['idleCauses'])
            d=row.get('elsewhere',{})
            assert sum(d.values())==row['idleCauses'].get('InputsElsewhere',0)
            detail.update(d)
            actors[int(actor)].update(output=row['outputUnits'],ownerIdle=row['ownerIdleTicks'],
                elapsed=row['lineTicks'],advanced=row['advancedTicks'],elsewhere=sum(d.values()),
                candidates=sum(d.get(k,0) for k in ('ReviewHaul','InHand','AtInput')),
                noInput=row['idleReasons'].get('NoInputs',0))
    for p in out['participants'][-10:]:
        p.update(actors[p['actor']])
    out['constraints'].append(dict(run=key,idle=dict(idle),causes=dict(causes),detail=dict(detail)))
    m.update(elsewhere=detail.total(),candidates=detail['ReviewHaul']+detail['InHand']+detail['AtInput'],
             boxes=idle['NoBoxes'],full=idle['NoOutputSpace'])
    haul=diag['ownerHaul']
    m.update({k:haul[k] for k in ('trips','combined','stops','tasks','distance','empty','work','potential',
                                  'mixed','replans','repeatedStops','parcels','emptyShelfSamples','shelfSamples')})
    goods=set()
    for x in diag['market']['traders']:
        last={}
        m.update(x['stats'])
        m.update({('planned' if k=='combined' else k):v for k,v in (x.get('adaptive') or {}).items()})
        for lot in x['history']:
            item=lot['item']
            if lot['trial']:
                goods.add(item)
                if (prior:=last.get(item)) and prior['sold']==0 and prior['price']==lot['price']:
                    m['sameAsk']+=1
                    m['sameMiss']+=int(lot['sold']==0)
            last[item]=lot
        ops=x.get('operations')
        if ops:
            m.update({'op_'+k:v for k,v in ops['stats'].items()})
            assert len(ops['stalls'])<=8 and len(ops['examples'])<=24 and len(ops['evidence'])<=32
            out['operations'].append(dict(run=key,actor=x['actor'],reason=ops['reason'],delay=ops['pickupDelay'],
                                      since=ops['since'],**ops['stats']))
    m.update(unique=len(goods),shops=len(diag['shops']),openAtEnd=sum(
        any(p['shelf']['open'] for p in shop['shelves']) for shop in diag['shops']))
    out['logistics'].append(dict(run=key,**m,goods=sorted(goods)))


def analyze(root, keys, publish):
    out,runs,builds=defaultdict(list),{},{}
    for key in keys:
        folder=root/key
        dlls=read(folder/'cost.json')['dlls']
        version=run.PLAN['arms'][key[0]][2]
        meta=inspect(folder,out,kind=TYPES[version],participants=out['participants'])
        assert meta['roster']==run.PLAN['roster'] and meta['seed']==int(key[1:])
        assert builds.setdefault(meta['revision'],dlls)==dlls
        runs[key]=meta
        diagnose(folder,out)
        stats=out['logistics'][-1]
        print('  ',*[f'{k}={stats.get(k,0)}' for k in ('elsewhere','candidates','waiting','longestWait','paths',
              'again120','started','success','sameMiss','unique','regular','placed','soldAfter')],flush=True)
    if not publish:
        return
    for key,m in runs.items():
        control=runs[('C' if key[0] in 'CI' else 'F')+key[1:]]
        for k in ('scenarioWithoutVersion','profile','roster'):
            assert m[k]==control[k],(key,k)
        if key[0]!='D':
            assert m['inputs']['game']==control['inputs']['game']
            assert m['hashes']['economy-profile.json']==control['hashes']['economy-profile.json']
    for name,rows in out.items():
        if name!='talks':
            table(DOC/'data'/(name+'.csv'),rows)
    run.save(DOC/'data/runs.json',dict(builds=builds,worlds=runs))


if __name__=='__main__':
    root=Path(sys.argv[1])
    keys=sys.argv[2:] or sorted(f.name for f in root.iterdir() if f.name[1:].isdigit() and (f/'cost.json').exists())
    analyze(root,keys,len(sys.argv)==2)

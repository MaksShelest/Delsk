"""Дополнительная детализация для архива исходных данных из archive.py."""
from collections import Counter, defaultdict
from pathlib import Path
import sys
import json
import zipfile
from report import save, emit, window
from research_business import BusinessAudit, PAYMENTS


def audit(source, world, out):
    with zipfile.ZipFile(source) as z:
        prefix=source.stem+'/run/'
        def lines(name):
            with z.open(prefix+name+'.jsonl') as f:
                for line in f: yield json.loads(line)

        def get(name): return json.loads(z.read(prefix+name+'.json'))
        state=get('final-state')
        diag=get('economy-diagnostics')
        config=get('scenario')
        assert state['tick']==diag['tick']==70000
        assert get('summary')['stateHash']==diag['stateHash']
        ids={x['accountId']['value']:x['id']['value'] for x in state['participants']}
        routes={}
        vehicles=defaultdict(Counter)
        info=defaultdict(dict)
        scope=defaultdict(Counter)
        bills=BusinessAudit()
        tech={'machinery','electronics','motor','chip','board','controller','spare','machine'}
        candidates=[]
        def catalog(v,path):
            if isinstance(v,list):
                for a in v: catalog(a,path)
            if isinstance(v,dict):
                if any(v.get(k) in tech for k in ('industryId','typeId','outputItem','itemId','item') if isinstance(v.get(k),str)) or (
                    isinstance(v.get('id'),str) and v.get('id') in tech and 'levels' in v):
                    candidates.append(dict(path=path,definition=v))
                for k,a in v.items(): catalog(a,path+'.'+k)
        catalog(config,'scenario')
        save(out,'catalog',candidates)
        for e in lines('events'):
            a=(e.get('actorId') or {}).get('value')
            bills.event(e,a)
            k,t,v,q,m=e['type'],e['tick'],e.get('entityId'),e.get('quantity',0),e.get('amountMinor',0)
            if k=='VehicleAssigned':
                info[v].update(actor=a,assignment=t,system=q)
            if k=='RouteConfigured':
                routes[v]=q
                info[q].setdefault('firstPlan',t)
                info[q].update(lastPlan=t,lastPurpose=e.get('reasonCode'))
            if k=='VehicleBoarded' and v in info:
                vehicles[v]['boarded']+=1
            if v in routes and k in ('RouteConfigured','RouteDeparture','RouteReview','RouteCompleted',
                                       'RouteLoaded','RouteUnloaded','RouteSold','HaulClosed','RouteCancelled',
                                       'RouteWages','RouteReturned','RouteTurnedBack'):
                car=routes[v]
                counter=vehicles[car]
                counter[k]+=1
                if k=='RouteWages': counter['wageMinor']+=m
                if k in ('RouteLoaded','RouteUnloaded','RouteSold'): counter[k+'Units']+=q
                if k=='RouteDeparture':
                    counter['empty']+=int(q==0)
                    counter['loadedVolume']+=q
                    counter['capacity']+=m
                if k=='RouteReview': info[car].update(review=t,reviewReason=e.get('reasonCode'))
                if k in ('HaulClosed','RouteCancelled'): info[car].update(lastClose=t)
        by_car=diag.get('vehicles') or {}
        for v,r in info.items():
            activity=by_car.get(str(v)) or {}
            idle=activity.get('idle') or {}
            idle_ticks=idle.get('current',0) or 0
            r.update(idleNow=idle_ticks,idleAfter=70000-idle_ticks if idle_ticks else None,
                     userPaused=(idle.get('byReason') or {}).get('UserPaused',0),trips=activity.get('automaticTrips',0))
        save(out,'car-audit',(dict(world=world,vehicle=v,**r,**vehicles[v]) for v,r in sorted(info.items())))
        print('KEYS',list(state),list(diag),list(config),list(next(iter(by_car.values()),{})))
        last={}
        for e in lines('ledger'):
            code=e['reason'].split(':')[0]
            m=e['amountMinor']
            if code not in PAYMENTS or m<=0: continue
            t=e['tick']
            b=ids.get(e['debitAccount']['value'])
            s=ids.get(e['creditAccount']['value'])
            if not s or not b or s==b: continue
            actor=b if code in ('ShopPurchase','PickupPayment') else s
            hit=next(x for x in bills.events[t,code,actor,m] if code!='WholesalePayment' or str(b)==x[3])
            bills.payment(e,ids)
            item,q=hit[:2]
            prev=last.get((s,b,item))
            repeated=prev is not None and t-prev<=250
            last[s,b,item]=t
            for key in ('all',PAYMENTS[code]):
                scope[window(t),key].update(receipts=1,units=q,paidMinor=m,single=int(q==1),tiny=int(q<=2),
                    repeated=int(repeated),tinyRepeat=int(repeated and q<=2),tinyMinor=m if q<=2 else 0)
        assert not bills.unknown and not any(bills.events.values())
        save(out,'lots',(dict(world=world,start=t,channel=channel,**v) for (t,channel),v in sorted(scope.items())))
        quotes=defaultdict(Counter)
        reasons=defaultdict(Counter)
        projects={}
        comparison=defaultdict(Counter)
        for row in lines('decision-journal'):
            d=row['data']
            if d['action'] not in ('Sourcing','PickupCost','Distribution','PaidPickup','PersonalTravel',
                                    'ShopReview','EntryReview','ShopReturn','ResumeFreight','DispatchPaid',
                                    'DispatchPurchase','DispatchDistribution','HaulOutput','CollectPaid'): continue
            a,n=row['actor'],row['repeats']
            info=d.get('details') or {}
            k=d['action']
            t=window(row['firstTick'])
            action=d['reason']
            reasons[k,action,d['status']][a]+=n
            box=quotes[t,k]
            box['obs']+=n
            if k=='EntryReview' and d.get('item') in ('motor','spare','chip','board','controller','electronics'):
                key=(a,d['item'])
                score=(info.get('periodNet',0)-info.get('ownerMinor',0)-info.get('capital',0),
                       info.get('funds',0), row['firstTick'])
                if key not in projects or projects[key][0]<score:
                    projects[key]=score,dict(world=world,actor=a,item=d['item'],tick=row['firstTick'],
                                              reason=action,id=row['id'],**info)
            if k in ('ShopReview','ShopReturn','PaidPickup','Distribution','ResumeFreight','EntryReview'):
                item=d.get('item','') if k=='EntryReview' else ''
                bucket=comparison[t,k,item]
                bucket['observed']+=n
                bucket[action]+=n
                if k=='ShopReturn':
                    bucket['future']+=n*int(info.get('futureBatch',0)>0)
                    bucket['positive']+=n*int(info.get('net',0)>0)
            if k=='Sourcing':
                box[action]+=n
                x,y=info.get('local'),info.get('import')
                if x and y:
                    box['both']+=n
                    def unit(z): return z['price']+(z['ticks']+z['fees']+z['penalty'])/z['units']
                    box['localMinor']+=round(unit(x)*n)
                    box['portMinor']+=round(unit(y)*n)
                    box['shelfCheaper']+=n*int(x['price']<=y['price'])
                    box['lostOnDelivery']+=n*int(x['price']<=y['price'] and unit(x)>unit(y))
            elif k=='PersonalTravel':
                box[action]+=n
                box['busyMachines']+=n*info.get('delegated',0)
                box['comparedCar']+=n*int(info.get('car') is not None)
                box['loaded']+=n*int(info.get('volume',0)>0)
            elif k=='PaidPickup':
                box[action]+=n
                box['units']+=n*info.get('units',0)
            elif k=='PickupCost':
                box[action]+=n
                if info.get('outsideMinor') is not None:
                    box['both']+=n
                    box['localMinor']+=n*info['landedMinor']
                    box['portOrMineMinor']+=n*info['outsideMinor']
        save(out,'entry-sample',(v for _,v in sorted(projects.values(),key=lambda p:(p[1]['actor'],p[1]['item']))))
        save(out,'comparisons',(dict(world=world,start=t,kind=k,item=i,counts=dict(v))
                                for (t,k,i),v in sorted(comparison.items())))
        save(out,'quotes',(dict(world=world,start=t,kind=k,**v) for (t,k),v in sorted(quotes.items())))
        save(out,'audit-reasons',(dict(world=world,kind=k,reason=reason,status=status,actors=dict(v))
                                  for (k,reason,status),v in sorted(reasons.items())))
        emit(out)


if __name__=='__main__':
    audit(Path(sys.argv[1]),sys.argv[2],Path(sys.argv[3]))

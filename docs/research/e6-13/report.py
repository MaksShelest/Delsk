"""После запуска Runner, из корня репозитория. Сверяем книгу, журнал и диагностику."""
import base64
import csv
import json
from pathlib import Path
import sys
import zlib
from collections import Counter, defaultdict

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/'e6-12'))
from compact import extra, collect, read, rows, save, load, window
from portfolio import compare


def emit(folder):
    # Компактная копия таблиц в журнале задания. Источники лежат в артефакте.
    payload=json.dumps({p.stem:p.read_text() for p in sorted(folder.glob('*.csv'))},
                       separators=(',',':'),ensure_ascii=False).encode()
    z=zlib.compressobj(9,zlib.DEFLATED,-15,8,zlib.Z_FIXED)
    data=base64.b64encode(z.compress(payload)+z.flush()).decode()
    for pos in range(0,len(data),3000):
        print('E613CSV|'+data[pos:pos+3000])
    print('LENGTH',len(payload),len(data),flush=True)


def reviews(data,out):
    root=data/'run'
    stats=defaultdict(Counter)
    examples={}
    rates=defaultdict(Counter)
    for row in rows(root/'decision-journal.jsonl'):
        d=row['data']
        action=d['action']
        if action not in ('OwnerValue','PaidPickup','Distribution','PersonalTravel','ResumeFreight','ShopReturn',
                          'EntryReview','ShopReview','Vertical','Diversify','DispatchPaid','DispatchDistribution',
                          'DispatchPurchase','UpgradeShop','NewIndustry','DecisionReview'):
            continue
        actor=row['actor']
        reason=d.get('reason','')
        item=d.get('item','')
        details=d.get('details') or {}
        t=row['firstTick']
        if action=='OwnerValue':
            box=rates[actor,window(t)]
            box.update(n=1,minor=details['perMinute'],busy=details['busy'],urgent=details['urgent'],
                       zero=int(details['perMinute']==0),net=details['net'])
        key=(action,d['status'],reason,item if action=='EntryReview' else '')
        stats[key][actor]+=row['repeats']
        if key not in examples:
            examples[key]=dict(world=data.name,tick=t,actor=actor,action=action,status=d['status'],
                               reason=reason,item=item,details=details,id=row['id'])
    save(out,'rates',(dict(world=data.name,actor=a,start=t,**v) for (a,t),v in sorted(rates.items())))
    save(out,'reviews',(dict(world=data.name,action=k[0],status=k[1],reason=k[2],item=k[3],n=sum(v.values()),
                             byOwner=dict(v)) for k,v in sorted(stats.items())))
    save(out,'examples',examples.values())


def derive(data,out,policy='entrepreneur-v15-efficiency'):
    cfg=read(data/'run/scenario.json')
    city=cfg['economy']['industry']['city']['policy']
    assert cfg['economy']['nonBlockingTraffic'] and cfg['economyProfileId']=='real-economy-v1-18'
    assert city['migration'] and all(city['development'][k] for k in ('extraShelf','flexibleRotation','startingCart'))
    assert cfg['economy']['workshops']['industrialPace']==4
    derived=out.parent/'derived'
    target=derived/data.name
    compare(data,target,inspect=True,policy=policy,full_history=True,
            migration=True,economy='real-economy-v1-18')
    extra(data,derived)
    collect(out,[target])
    for key in ('periods','cumulative','products','facilities','portfolio','speed','b2b-by-pair','runs','builds'):
        save(out,key,(r for r in load(out,key) if r['world']==data.name))
    for key in ('supply','import-options','tail'):
        save(out,key,load(target,key))
    reviews(data,out)


if __name__=='__main__':
    source,dest=map(Path,sys.argv[1:])
    derive(source,dest)
    emit(dest)

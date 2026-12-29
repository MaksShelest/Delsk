"""Диагностические продолжения. Контроли I и K взяты из общей ленты N42."""
from collections import Counter
import csv
import json
from pathlib import Path
from statistics import median
import sys
from coverage16 import intervals, DATA
from screen import screen, lines, GRANTS, CAPEX


def save(name,rows):
    rows=list(rows)
    with (DATA/(name+'.csv')).open('w',newline='') as f:
        writer=csv.DictWriter(f,list(rows[0]),lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def interval(path,start):
    end=start+10000
    before,after=screen(path,[start,end])
    stats=json.loads((path/'run/economy-diagnostics.json').read_bytes())
    city=[r for r in intervals(path) if r['start']==start and r['end']==end]
    assert len(city)==2
    milk=sum(int(x.split('=')[1]) for x in city[0]['served'].split() if x.startswith('milk='))
    x=[r for w in stats['industrial']['windows'][start//1000:end//1000] for r in w['actors'].values()]
    def total(k):
        return sum(row[k] for row in x)
    return dict(world=path.name,start=start,end=end,
                **{k:round(after[k]-before[k],2) for k in ('paid','b2b','income','net','imports','output','trips','kits')},
                travel=round(total('ownerTravelTicks')/1100,3),
                load=round(total('advancedTicks')*100/total('lineTicks'),3),
                local=city[0]['pct'],withoutBread=city[1]['pct'],milk=milk)


def preparation(path):
    run=path/'run'
    phases={}
    for data in lines(run/'decision-journal.jsonl'):
        if b'"action":"Technology"' not in data:
            continue
        x=json.loads(data)['data']
        if (x.get('action'),x.get('status'),x.get('reason'))!=('Technology','selected','Expand'):
            continue
        p=x['details']['project']
        start=p['stageAt']
        phases[p['plant'],start]=dict(world=path.name,plant=p['plant'],item=x['item'],start=start,
                                      threshold=start+p['ready']//2+1,prepare='')
    for data in lines(run/'events.jsonl'):
        if b'"type":"IndustryPreparationStarted"' not in data:
            continue
        x=json.loads(data)
        plant=x['entityId']
        tick=x['tick']
        key=max((k for k in phases if k[0]==plant and k[1]<=tick),default=None)
        if key and not phases[key]['prepare']:
            phases[key]['prepare']=tick
    yield from sorted(phases.values(),key=lambda x:x['start'])


def expansion(path,start=50000):
    # Точка и владелец выбраны при разборе уже наблюдаемого отказа в N42.
    # Граница окна одинакова, даже если итоговый срок проекта изменился.
    first,last=52623,55401
    run=path/'run'
    owner=3
    state=json.loads((run/'final-state.json').read_bytes())
    line=next(x for x in state['enterprises'] if x['id']['value']==70698)
    assert line['ownerId']['value']==owner
    accounts={p['accountId']['value']:p['id']['value'] for p in state['participants']}
    income=Counter(dict.fromkeys(accounts.values(),0))
    net=0
    for data in lines(run/'ledger.jsonl'):
        x=json.loads(data)
        if x['tick']>start+10000:
            break
        k=x['reason'].split(':')[0]
        if x['tick']>start and k not in GRANTS:
            a,b=accounts.get(x['debitAccount']['value']),accounts.get(x['creditAccount']['value'])
            if a and k not in CAPEX:
                income[a]-=x['amountMinor']
            if b:
                income[b]+=x['amountMinor']
            net+=x['amountMinor']*((b==owner)-(a==owner))
    received=used=0
    made=Counter()
    gross=0
    for data in lines(run/'events.jsonl'):
        if b'"actorId":{"value":3}' not in data:
            continue
        x=json.loads(data)
        if x['tick']>start+10000:
            break
        if x['tick']<=start or x['actorId']['value']!=owner:
            continue
        kind=x['type']
        if kind=='ProductionCompleted':
            made[x['itemId']]+=x['quantity']
        if kind in ('CapitalSaleSettled','KitSale') and x['itemId']=='prochip':
            gross+=x['amountMinor']
        if first<=x['tick']<=last and x['itemId']=='plank':
            if kind=='StockTransferred' and x['entityId']==line['inputId']['value']:
                received+=x['quantity']
            if kind=='MaintenanceUsed' and x['entityId']==1255:
                used+=x['quantity']
    return dict(world=path.name,median=median(income.values())/100,actor=owner,ownerNet=net/100,
                **{k:made[k] for k in ('chip','board','prochip')},prochipGross=gross/100,
                **(dict(fromTick=first,through=last,plankIn=received,dairyUsed=used) if start<last else {}))


def follow(root):
    save('expansion-late',(interval(root/w,60000) | expansion(root/w,60000) for w in ('N42','K70')))
    save('expansion-total',(screen(root/w,[70000])[0] for w in ('N42','K70')))


if __name__=='__main__':
    root=Path(sys.argv[1])
    save('retail-start',screen(root/'I0',[8000,16000,20000]))
    save('extended101',screen(root/'extended',[20000,30000]))
    save('retail',(interval(root/w,30000) for w in ('N42','I')))
    save('preparation',(r for w in ('N42','N100','N101') for r in preparation(root/w)))
    if (root/'K/run/summary.json').exists():
        save('expansion',(interval(root/w,50000) | expansion(root/w)
                          for w in ('N42','K')))
    if (root/'K70/run/summary.json').exists():
        follow(root)

"""Сводим решения с принятыми командами, фактом выпуска и платежами."""
from bisect import bisect_right
from collections import Counter, defaultdict
import csv
import json
import re

TECH=set('motor conveyor drive spare chip board controller electronics prochip'.split())
EVENTS=re.compile(b'"type":"(EnterprisePolicySet|WorkshopBatchStarted|ProductionCompleted|CapitalSaleSettled|Kit[^"]*|ProductionBatchStarted|MaintenanceUsed|ImportPurchased|InstitutionPurchase|MunicipalFood|ResidentPurchase|DurablePurchase|ProvincialOutputPurchased)"')


def facts(folder):
    run=folder/'run'
    world=folder.name
    state=json.loads((run/'final-state.json').read_bytes())
    actors={p['accountId']['value']:p['id']['value'] for p in state['participants']}
    end=state['tick']
    commands={}
    chosen={}
    for line in (run/'decision-journal.jsonl').open('rb'):
        if b'"reason":"RestoreInputs"' not in line:
            continue
        row=json.loads(line)
        y=row['data']
        if y['status']=='selected' and y['reason']=='RestoreInputs':
            key=row['firstTick'],row['actor'],y['plant']
            chosen[key]=dict(item=y['item'],workshop=y['workshop'],stalled=y['details']['business']['stalled'])
    for line in (run/'commands.jsonl').open('rb'):
        if b'"kind":"SetSupplyPolicy"' not in line:
            continue
        row=json.loads(line)
        c=row['command']
        a=c['action']
        if a.get('mandate'):
            commands[c['commandId']]=(row['submittedAtTick'],c['actorId']['value'],a['enterprise']['value']),a['mandate']
    checks=Counter()
    for line in (run/'ledger.jsonl').open('rb'):
        if b'KitPayment' in line or b'CapitalSettlement' in line:
            r=json.loads(line)
            checks[r['tick'],actors[r['creditAccount']['value']],r['reason'].split(':')[0]]+=r['amountMinor']
    output=defaultdict(list)
    workshop={}
    prior={}
    accepted={}
    deliveries=defaultdict(Counter)
    earned=defaultdict(Counter)
    kits={}
    totals=defaultdict(Counter)
    goods=defaultdict(Counter)
    uses={'ProductionCompleted':'made','ProductionBatchStarted':'input','MaintenanceUsed':'service',
          'ImportPurchased':'imports','CapitalSaleSettled':'capital','KitSale':'kit',
          'InstitutionPurchase':'city','MunicipalFood':'city','ResidentPurchase':'resident',
          'DurablePurchase':'resident','ProvincialOutputPurchased':'province'}
    # У ShelfSale бывают разные покупатели. Сделки между фирмами берём из сверенных пар.
    with (folder.parent/'tables'/world/'b2b-by-pair.csv').open() as f:
        for x in csv.DictReader(f):
            goods[int(x['seller']),x['item']]['sold']+=int(x['units'])
            goods[int(x['buyer']),x['item']]['bought']+=int(x['units'])
    for store in state['inventories']:
        owner=(store.get('ownerId') or {}).get('value')
        if owner in actors.values():
            for stock in store['stock']:
                g=goods[owner,stock['itemId']]
                g['held']+=stock['quantity']
                g['reserved']+=stock['reserved']
    for line in (run/'events.jsonl').open('rb'):
        if not EVENTS.search(line):
            continue
        e=json.loads(line)
        t,k,idx=e['tick'],e['type'],e['entityId']
        a=(e.get('actorId') or {}).get('value')
        item,q,m=e.get('itemId'),e['quantity'],e['amountMinor']
        if k=='EnterprisePolicySet' and e['commandId'] in commands:
            key,p=commands[e['commandId']]
            if key in chosen:
                assert key[1:]==(a,idx)
                old=prior[idx]
                assert old['supply'] and not old['paused'] and p['reserveMinor']==old['reserveMinor']
                accepted[key]=dict(applied=t,before=old['budgetMinor']/100,after=p['budgetMinor']/100,
                                   openedImport=int(p['capital'] and not old['capital']),
                                   raisedLimit=int(p['ceilingMinor']>old['ceilingMinor']))
            prior[idx]=p
        if k=='WorkshopBatchStarted':
            workshop[idx]=int(e['reasonCode'])
        if k=='ProductionCompleted':
            output[workshop.pop(idx),item].append(t)
        if k=='KitDeposited':
            deliveries[idx][a,item]+=q
        if k=='KitSale':
            earned[idx][a,item]+=q
            kits.setdefault(idx,Counter())[a]+=m
        if k=='KitCompleted':
            assert earned[idx]==deliveries[idx] and earned[idx].total()==q
            assert len(kits[idx])>=2 and kits[idx].total()==m
            yield 'kits',dict(world=world,order=idx,tick=t,units=q,gross=m/100,
                              receipts=' '.join(f'{actor}={n/100:g}' for actor,n in sorted(kits[idx].items())))
        if k in ('CapitalSaleSettled','KitSale'):
            checks[t,a,'KitPayment' if k=='KitSale' else 'CapitalSettlement']-=m
        if k in uses and a:
            goods[a,item][uses[k]]+=q
            if k in ('ResidentPurchase','DurablePurchase'):
                goods[a,item]['residentMinor']+=m
                if end-10000<t<=end:
                    goods[a,item]['lateResidentMinor']+=m
        if item not in TECH or not a:
            continue
        if k=='ProductionCompleted':
            channel='output'
        elif k in ('KitSale','CapitalSaleSettled'):
            channel='joint' if k=='KitSale' else 'single'
        elif k in ('InstitutionPurchase','ResidentPurchase','DurablePurchase','MunicipalFood'):
            channel='city'
        else:
            continue
        x=totals[(t-1)//10000*10000,a,item,channel]
        x['first']=x['first'] or t
        x['last']=t
        x['units']+=q
        x['minor']+=m
    assert not any(checks.values()),checks.most_common(3)
    for (a,item),x in sorted(goods.items()):
        fields='made input service imports bought sold city resident province capital kit held reserved residentMinor lateResidentMinor'.split()
        yield 'flows',dict(world=world,actor=a,item=item,**{f:x[f] for f in fields})
    for (period,a,item,channel),x in sorted(totals.items()):
        yield 'technology',dict(world=world,start=period,actor=a,item=item,channel=channel,units=x['units'],
                                first=x['first'],last=x['last'],gross=x['minor']/100)
    for key,reason in sorted(chosen.items()):
        tick,actor,plant=key
        record=accepted.get(key,{})
        times=output[reason['workshop'],reason['item']]
        start=bisect_right(times,tick)
        limit=min(tick+1000,end)
        quantity=bisect_right(times,limit)-start
        yield 'recovery',dict(world=world,tick=tick,actor=actor,plant=plant,**reason,**record,
                              span=limit-tick,cycles=quantity,delay=times[start]-tick if quantity else '')

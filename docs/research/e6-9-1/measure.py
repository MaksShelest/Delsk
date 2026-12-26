"""Сверка экономики, сохранённых намерений, фактического ввода и кассы владельца."""
from collections import Counter, defaultdict
from pathlib import Path
import csv, json, sys, zipfile

DOC=Path(__file__).resolve().parent
sys.path.insert(0,str(DOC.parent/'e6-9'))
from analyze import report, records, read, write, sha
from audit import GRANTS, CAPEX

SALE={'ShelfSale','WholesaleSale','CapitalSaleSettled','KitSale'}
PHASES=('Expand','Modernize','Diversify','Vertical','Product')


def rows(f):
    if not f.exists():return []
    with f.open() as stream:return list(csv.DictReader(stream))


def choices(path):
    # В DAG решения записаны отдельно от наблюдений. Не разворачиваем повторяющиеся карты.
    with zipfile.ZipFile(path/'decisions.dag.zip') as archive:
        for name in archive.namelist():
            if not name.startswith('turns/'):continue
            for turn in json.loads(archive.read(name)):
                raw=turn['metadata']
                if not any(k in raw for k in ('V12 ','Investment ','BuyTruck','BuyMachine','Delegate','NewIndustry','ExpandEnterprise','ModernizeWorkshop','Equip','BuyHandcart')):continue
                decision=json.loads(raw)
                a=decision['actor']['value']
                v=decision['decision']
                z=v.get('business') or {}
                s=z.get('review','')
                if s.startswith('V12 '):
                    fields=json.loads(s[4:])
                elif s.startswith('Investment '):
                    fields=json.loads(s[11:])
                    if not fields['key'].startswith(v['goal']+':'):continue
                    fields=dict(kind=v['goal'],at=fields['tick'],cost=fields['outlay'],item=z.get('item'),
                                plant=z.get('plant'),payback=fields['payback'],horizon=fields['horizon'],
                                ready=fields['ready'],owner=fields['owner'],value=fields['now'])
                elif v['goal'] in ('BuyTruck','BuyMachine','Delegate','NewIndustry','ExpandEnterprise','ModernizeWorkshop',
                                   'EquipWorkshop','BuyHandcart'):
                    fields=dict(at=decision['tick'],kind=v['goal'],plant=z.get('plant'),item=z.get('item'),
                                cost=z.get('cost'),utility=z.get('benefit'))
                else: continue
                yield dict(actor=a,action=v['goal'],selected=decision['tick'],**fields)


def extra(folder):
    run=folder/'run'
    config=read(run/'scenario.json')
    diag=read(run/'economy-diagnostics.json')
    end=read(run/'final-state.json')
    table=defaultdict(list)
    def add(key,**fields):
        table[key].append(dict(world=folder.name,**fields))
    length=end['tick']
    actors={r['accountId']['value']:r['id']['value'] for r in end['participants']}
    items={r['id']:r['basePriceMinor'] for r in config['items']}
    recipes={r['id']:r for r in config['recipes']}
    sectors={b['id']:b for b in config['buildingTypes'] if b['kind']=='Production'}
    roster={r['actorId']:r['industryId'] for r in config['startingSpecializationRoster']}
    assets={b['id']['value']:b['typeId'] for b in end['buildings']}
    inv={i['id']['value']:i for i in end['inventories']}
    assert all(a['availableMinor']>=0 and a['reservedMinor']>=0 for a in end['accounts'])
    assert all(0<=s['reserved']<=s['quantity'] for i in inv.values() for s in i['stock'])
    assert all(i['occupiedVolume']+i['reservedCapacity']<=i['capacity'] for i in inv.values())
    cash={a:[0]*(length+1) for a in actors.values()}
    operating={a:[0]*(length+1) for a in actors.values()}
    expenses=[]
    for e in records(run/'ledger.jsonl'):
        t=e['tick']
        amount=e['amountMinor']
        if e['reason'] in GRANTS:continue
        for sign,key in [(-1,'debitAccount'),(1,'creditAccount')]:
            a=actors.get(e[key]['value'])
            if a is None:continue
            cash[a][t]+=sign*amount
            if sign<0 and e['reason'] in CAPEX:
                expenses.append((t,a,e['reason'],amount))
            else:operating[a][t]+=sign*amount
    for r in diag['experiment']['owners']:
        a=r['actor']
        for values in (cash[a],operating[a]):
            for t in range(1,length+1):values[t]+=values[t-1]
        assert cash[a][-1]==r['afterInvestment'] and operating[a][-1]==r['beforeInvestment']
    plans={}
    for choice in choices(run):
        k=choice['actor'],choice['kind'],choice['at']
        if k not in plans:plans[k]=choice
        plans[k]['last']=choice['selected']
        plans[k]['step']=choice['action']
    output=defaultdict(Counter)
    goods=defaultdict(Counter)
    plants=defaultdict(dict)
    acquired=defaultdict(set)
    owners=defaultdict(Counter)
    deadlines={}
    imports=Counter()
    made=defaultdict(list)
    sold=defaultdict(list)
    # Оценка собственной переработки с нижней и верхней границами без предположения FIFO.
    consumed=Counter()
    by_line=Counter()
    finished=Counter()
    batches={}
    plant_by_workshop={w['id']:p['id']['value'] for p in end['enterprises'] for w in p['workshops']}
    opening=defaultdict(list)
    for b in config['buildings']:
        if b['typeId'] not in sectors:continue
        a=b['ownerId']
        plants[a][b['id']]=b['level']
        acquired[a].add(b['typeId'])
        roster[a]=b['typeId']
        opening[a].append((0,b['id'],b['typeId'],b['level'],'Placed'))
    commissioned=[]
    funded={}
    grades={}
    modes={}
    for r in records(run/'commands.jsonl'):
        c=r['command']
        action=c['action']
        modes[c['commandId']]=action['kind']
        if action['kind']=='PublishNeed':
            deadlines[c['notBeforeTick'],c['actorId']['value'],action['itemId']]=(action.get('needUntilTick',0),action['maximumPriceMinor'])
    for e in records(run/'events.jsonl'):
        k=e['type']
        if k=='TickCommitted':
            if e['tick']%6000 and e['tick']!=length:continue
            for a in actors.values():
                t=e['tick']
                peak=max(plants[a].values(),default=0)
                add('trajectory',actor=a,tick=t,opening=roster[a],plants=len(plants[a]),highest=peak,
                    sectors=sorted(acquired[a]),levels=Counter(plants[a].values()),xp=owners[a]['xp'],
                    practice=owners[a]['Production'],commercial=owners[a]['Paid'],quest=owners[a]['Quest'],
                    technologies=max((v for (u,s),v in grades.items() if u==a),default=1),
                    made=len(output[a]),paid=len(owners[a]['products']) if 'products' in owners[a] else 0,
                    sales=owners[a]['sales']/100,operating=operating[a][t]/100,net=cash[a][t]/100)
            continue
        i=e['entityId']
        a=(e.get('actorId') or {}).get('value',0)
        x=e['itemId']
        q=e['quantity']
        m=e['amountMinor']
        t=e['tick']
        reason=e['reasonCode']
        if k=='BuildingConstructed' and reason in sectors:
            assets[i]=reason
            plants[a][i]=1
            acquired[a].add(reason)
            commissioned.append((a,t,i,reason,1,'Build'))
        elif k=='BuildingUpgraded' and i in plants[a]:
            plants[a][i]=int(reason)
            commissioned.append((a,t,i,assets[i],int(reason),'Expand'))
        elif k=='BuildingDemolished':plants[a].pop(i,None)
        elif k=='WorkshopModernizationCompleted':
            grades[a,i]=q
            commissioned.append((a,t,i,assets[i],q,'Modernize'))
        elif k=='IndustryExperienceEarned':
            owners[a]['xp']+=q
            owners[a][reason]+=q
        elif k=='ProductionCompleted':
            output[a][x]+=q
            if i in batches:
                finished[a,batches.pop(i),x]+=q
            made[a,x].append((t,q))
            goods[x]['made']+=q
        elif k=='WorkshopBatchStarted':
            r=recipes[x]
            plant=plant_by_workshop.get(int(reason),int(reason))
            batches[i]=plant
            for part in r.get('inputs') or [dict(itemId=r['inputItem'],quantity=r['inputQuantity'])]:
                consumed[a,part['itemId']]+=part['quantity']
                by_line[a,plant,part['itemId']]+=part['quantity']
        elif k in SALE:
            sold[a,x].append((t,q,m))
            owners[a]['sales']+=m
            owners[a].setdefault('products',set()).add(x)
            goods[x]['sold']+=q
            goods[x]['revenueMinor']+=m
            if k in ('CapitalSaleSettled','KitSale'):
                # Объявленный предел цены не означает наличие денег и свободного транспорта на дату расчёта.
                for (u,product),(expires,price,qty) in funded.items():
                    if u!=a and product==x and expires>t and price*q>m:
                        goods[x]['exportHigherAskSignal']+=min(q,qty)
                        break
        elif k=='DemandFunded':
            goods[x]['fundedNotices']+=1
            # e.amountMinor — размер покрытия. Для сигнала берём только явный срок команды.
            if (t,a,x) in deadlines:
                expires,price=deadlines[t,a,x]
                assert price*q==m
                funded[a,x]=(expires,price,q)
                goods[x]['matchedNotices']+=1
        elif k in ('DemandExpired','DemandCancelled'):funded.pop((a,x),None)
        elif k=='MaintenanceUsed':goods[x]['maintenance']+=q
        elif k=='ImportPurchased':
            imports[a,x]+=q
            auto=modes.get(e.get('commandId'))=='SetSupplyPolicy'
            goods[x]['delegatedImport' if auto else 'otherImport']+=q
            goods[x]['delegatedMinor' if auto else 'otherMinor']+=m
            if any(u!=a and product==x for u,product in made):goods[x]['importAfterOtherProduction']+=q
        elif k=='KitPublished':add('kit_calendar',at=t,deadline=q,value=m)
    for a,t,i,sector,n,kind in commissioned:
        add('commissioning',actor=a,tick=t,plant=i,sector=sector,level=n,kind=kind)
        opening[a].append((t,i,sector,n,kind))
    # Денежный результат по фактическому периоду владения. Не распределяем
    # одну кассу произвольно между действующими предприятиями.
    for a,events in sorted(opening.items()):
        levels={}
        for pos,(start,i,sector,n,kind) in enumerate(events):
            if kind!='Modernize':levels[i]=n
            stop=events[pos+1][0] if pos+1<len(events) else length
            if stop<=start:continue
            def change(values):return values[a][stop]-values[a][start]
            qty=sum(q for (u,item),history in made.items() if u==a for t,q in history if start<t<=stop)
            receipts=[(q,m) for (u,item),history in sold.items() if u==a for t,q,m in history if start<t<=stop]
            add('stages',actor=a,start=start,stop=stop,duration=stop-start,plants=len(levels),
                action=kind,plant=i,sector=sector,level=levels[i],units=qty,paid=sum(q for q,_ in receipts),
                sales=sum(m for _,m in receipts)/100,operating=change(operating)/100,net=change(cash)/100,
                perMinute=round(change(operating)*.6/(stop-start),4))
    # Запасы одной площадки могли покрыть часть её же входа. Ограничиваем
    # доказуемую переработку на другой площадке без допущения о порядке списания.
    for (a,i,x),units in sorted(by_line.items()):
        other=output[a][x]-finished[a,i,x]
        if other>0:
            add('links',actor=a,plant=i,item=x,used=units,imported=imports[a,x],
                madeHere=finished[a,i,x],madeElsewhere=other)
    for p in plans.values():
        a=p['actor']
        t=p['at']
        x=p.get('item','')
        kind=p['kind']
        h=min(length,t+p.get('horizon',1000))
        c=next((v for v in commissioned if v[0]==a and t<=v[1]<=min(h,p['last']+1000) and
            ((kind in ('Vertical','Diversify') and v[3]==p.get('sector') and v[5]=='Build') or
             (kind==v[5] and v[2]==p.get('plant') and v[4]==p.get('version' if kind=='Modernize' else 'level')))),None)
        start=c[1] if c else t
        units=sum(q for tick,q in made[a,x] if start<=tick<=h)
        trades=[r for r in sold[a,x] if start<=r[0]<=h]
        if p.get('recipe') in recipes:
            r=recipes[p['recipe']]
            for part in r.get('inputs') or [dict(itemId=r['inputItem'],quantity=r['inputQuantity'])]:
                goods[part['itemId']]['trialInputs']+=part['quantity']
                goods[part['itemId']]['intendedRateSum']+=part['quantity']*p['batches']
        span=min(1000,t,length-start)
        add('plans',**p,completion=c[1] if c else None,observed=h-t,ownerNet=(cash[a][h]-cash[a][t])/100,
            ownerOperating=(operating[a][h]-operating[a][t])/100,pairedSpan=span,
            before=(operating[a][t]-operating[a][t-span])/100,after=(operating[a][start+span]-operating[a][start])/100,
            units=units,sold=sum(q for _,q,m in trades),revenue=sum(m for _,q,m in trades)/100)
    for t,a,reason,amount in expenses:
        kinds={'BuildingUpgrade':['Expand','ExpandEnterprise'],'WorkshopModernization':['Modernize','ModernizeWorkshop'],
               'ParcelPurchase':['Diversify','Vertical','NewIndustry'],'Construction':['Diversify','Vertical','NewIndustry'],
               'EquipmentPurchase':['BuyMachine'],'VehiclePurchase':['BuyMachine','BuyTruck'],
               'LogisticsPurchase':['Delegate'],'HandcartPurchase':['BuyHandcart'],'WorkshopOutfit':['EquipWorkshop']}.get(reason,[])
        picked=max((p for p in plans.values() if p['actor']==a and p['kind'] in kinds and p['selected']<=t and t<=p['last']+300),
                   default={},key=lambda p:p['selected'])
        to=min(length,t+1000)
        add('investments',actor=a,tick=t,reason=reason,paid=amount/100,at=picked.get('at'),kind=picked.get('kind'),
            forecastMinor=picked.get('value'),horizon=picked.get('horizon'),observed=to-t,
            operating=(operating[a][to]-operating[a][t])/100,netInclusive=(cash[a][to]-cash[a][max(0,t-1)])/100)
    for a in actors.values():
        for item,qty in output[a].items():
            add('assortment',actor=a,item=item,opening=roster[a],units=qty,paidUnits=sum(q for _,q,m in sold[a,item]),
                revenue=sum(m for _,q,m in sold[a,item])/100,firstBatch=made[a,item][0][0],
                firstSale=sold[a,item][0][0] if sold[a,item] else None)
    for a,x in sorted(set(consumed)|{k for k,v in made.items() if v}|set(imports)):
        add('sourcing',actor=a,item=x,used=consumed[a,x],made=output[a][x],imported=imports[a,x])
    for (a,x),q in consumed.items():
        goods[x]['startedInputs']+=q
        goods[x]['ownUpper']+=min(q,output[a][x])
    for p in end['enterprises']:
        for s in inv[p['outputId']['value']]['stock']:
            x=s['itemId']
            q=s['quantity']-s['reserved']
            goods[x]['freeAtFactory']+=q
            if not any(l['actor']==p['ownerId']['value'] and any(s['shelf']['item']==x and s['shelf']['open']
                for s in l['shelves']) for l in diag['shops']):goods[x]['withoutOpenShelf']+=q
    for r in diag['availability']:
        t=goods[r['item']]
        context=r.get('context') or {}
        if 0<=r['input']<context.get('required',0):
            t['shortSamples']+=1
            if r['ownFree']>r['input']:t['ownElsewhereSamples']+=1
            if r['orderable']>0:t['localSamples']+=1
            if r['inTransit']>0 or r['waiting']>0:t['paidOrMovingSamples']+=1
    for r in diag['market']['opportunities']:
        if r['expectedProfit']<=0 and r['deliveryCost']>0 and r['expectedProfit']+r['deliveryCost']>0:
            goods[r['item']]['haulChangesSign']+=1
    for x in sorted(items):add('signals',item=x,**goods[x])
    return table


def measure_group(root,name):
    path=root/name
    out=root/'evidence'/name
    out.mkdir(exist_ok=True,parents=True)
    spec=read(next(path.glob('?-*-*-*/game.json')))
    n=spec['npcCount']+1
    if not (out/'complete.json').exists():
        report(path,out,participants=n,population=spec.get('researchPopulation',200))
        assert not any('failed' in c for c in read(out/'protocol.json'))
        (out/'complete.json').write_text('{}')
    totals=defaultdict(list)
    for folder in sorted(path.glob('?-*-*-*')):
        print(name,folder.name,flush=True)
        for k,r in extra(folder).items():totals[k].extend(r)
    for key,table in totals.items():write(out/(key+'.csv'),table)

if __name__=='__main__':
    for name in sys.argv[2:]:measure_group(Path(sys.argv[1]),name)

"""Классификация делегированных покупок и рейсов деталей на раннем горизонте E6.18.1."""
from collections import defaultdict, Counter
import re

PARTS=('plank','steel','lubricant','spare')
FILT=re.compile(rb'"itemId":"(plank|steel|lubricant|spare)"|"type":"(EnterprisePolicySet|RecipeChanged|'
                rb'WorkshopBatchStarted|BuildingConstructed|BuildingUpgraded)"|'
                rb'"reasonCode":"transport:[0-9]+:[0-9]+:(plank|steel|lubricant|spare)"')


def outlook(history,tick,minimum):
    # В A2 обрываем ряд на физически невозможном интервале. В A1 minimum=0.
    valid=[]
    for t,q in reversed(history):
        if t<=tick-1000 or q!=1 or valid and valid[-1]-t<minimum:
            break
        valid.append(t)
    count=len(valid)
    if count<2 or valid[0]==valid[1]:
        return 1,0
    interval=max((valid[0]-valid[-1]+count-2)//(count-1),valid[0]-valid[1],tick-valid[0])
    return max(1,min(12,count,1000//interval)),interval


def purchasing(run,scenario,state,stats,records):
    inputs={x['id']:{v['itemId'] for v in x['inputs']} for x in scenario['recipes']}
    default={b['id']:b['levels'][0]['recipeId'] for b in scenario['buildingTypes']}
    plants={e['id']['value']:e for e in state['enterprises']}
    assert all(len(e['workshops'])==1 for e in plants.values())
    destinations={e['inputId']['value']:i for i,e in plants.items()}
    policy={}
    wholesale={}
    for r in records(run/'commands.jsonl',re.compile(rb'"kind":"(SetSupplyPolicy|OfferWholesale)"')):
        c=r['command']
        if c['action']['kind']=='SetSupplyPolicy':
            policy[c['commandId']]=c['action']
        else:
            wholesale[c['commandId']]=c['action']['wholesale']['minimum']
    offers={}
    data=scenario['economy']['enterpriseSupply']['continuous']
    adaptive=data.get('adaptiveMaintenance',False)
    revised=data.get('adaptiveMaintenanceV2',False)
    service=scenario['economy']['industry']['supply']['serviceTicks']
    uses=defaultdict(list)
    recipe={}
    level={}
    active={}
    mandates=defaultdict(list)
    categories=defaultdict(Counter)
    routes={}
    receipts={}
    assigned={}
    matching={}
    loaded={}
    examples=[]
    received=Counter()
    def register(role,op):
        x=categories[role+'_'+op]
        x['operations']+=1
        x['units']+=q
        x['minor']+=e['amountMinor']
        x['bulk']+=q>1
        return x

    for e in records(run/'events.jsonl',FILT):
        actor=(e.get('actorId') or {}).get('value')
        t,uid,q,item,ev,cmd,reason=(e[k] for k in ('tick','entityId','quantity','itemId','type','commandId','reasonCode'))
        if ev=='BuildingConstructed' and uid in plants:
            recipe[uid]=default[reason]
            level[uid]=1
        elif ev=='BuildingUpgraded' and uid in plants:
            level[uid]=int(reason)
        elif ev=='RecipeChanged' and uid in plants:
            recipe[uid]=reason
        elif ev=='WorkshopBatchStarted' and int(reason) in plants:
            assert recipe[int(reason)]==item
        elif ev=='EnterprisePolicySet':
            active[uid]=cmd
            mandates[uid].append((t,policy[cmd]['mandate']))
        elif ev=='WholesaleOffered':
            offers[uid]=dict(minimum=wholesale[cmd],remaining=q)
        elif ev=='WholesaleSale' and e['phase']!=5:
            offers[uid]['remaining']-=q
        elif ev=='MaintenanceUsed' and uid in plants:
            uses[uid,item].append((t,q))
        elif ev=='LogisticsJobDispatched':
            _,_,dst,it=reason.split(':')
            p=destinations.get(int(dst))
            if p is not None:
                routes[uid]='input' if it in inputs[recipe[p]] else 'maintenance'
                assigned[uid]=(t,p)
        elif ev=='LogisticsCargoLoaded' and uid in routes and e['sequence'] in matching:
            row=matching.pop(e['sequence'])
            if (t==row['collected'][-1][0] and q==row['units'] and actor==row['actor'] and
                    item==row['item'] and assigned[uid][1]==row['plant']):
                loaded[uid]=row
        elif ev=='FreightUnitsReceived' and uid in routes:
            received[uid]+=q
        elif ev=='LogisticsTripCompleted' and uid in routes:
            # Стоимость всего рейса, включая возвращение на базу.
            assert received[uid]==q
            register(routes.pop(uid),'trip')
            if uid in loaded and q==loaded[uid]['units']:
                loaded[uid]['trip']=dict(id=uid,dispatch=assigned[uid][0],end=t,wagesMinor=e['amountMinor'])
        elif e['phase']==5 and ev in ('ImportPurchased','ShopPurchase','WholesaleSale'):
            if ev=='WholesaleSale':
                actor=int(reason)
                offer=offers[uid]
                minimum=min(offer['minimum'],offer['remaining'])
                assert 0<minimum<=q<=offer['remaining']
                offer['remaining']-=q
            if ev!='ShopPurchase':
                ids=[policy[cmd]['enterprise']['value']]
            else:
                # На чеке лавки нет номера поручения. Проверяем также
                # разрешение, цену, поставщика и верхнюю границу бюджета.
                ids=[]
                for p,order in active.items():
                    m=policy[order]['mandate']
                    if (plants[p]['ownerId']['value']!=actor or m['paused'] or not m['local'] or
                            m['supplier'] not in (0,int(reason)) or e['amountMinor']>m['budgetMinor'] or
                            e['amountMinor']>q*m['ceilingMinor']):
                        continue
                    if (m['supply'] and item in inputs[recipe[p]] or
                            m['maintenance'] and level[p]>PARTS.index(item)):
                        ids.append(p)
            roles={'input' if item in inputs[recipe[p]] else 'maintenance' for p in ids}
            role=next(iter(roles)) if len(roles)==1 else 'unknown'
            x=register(role,ev)
            if len(ids)!=1:
                x['ambiguous']+=1
                continue
            p=ids[0]
            assert plants[p]['ownerId']['value']==actor and (cmd is None or active[p]==cmd)
            if role!='maintenance' or not adaptive:
                continue
            mandate=policy[active[p]]['mandate']
            assert mandate['planned'] and mandate['maintenance']
            rate=level[p]-PARTS.index(item)
            assert rate>0
            n,d=outlook(uses[p,item],t,service//rate if revised else 0)
            if mandate['stock']=='Minimal':
                n=1
            x['canExpand']+=n>1
            if q>1:
                assert n>1
                row=dict(tick=t,actor=actor,plant=p,recipe=recipe[p],command=active[p],
                         item=item,operation=ev,id=uid,units=q,minor=e['amountMinor'],
                         interval=d,target=n,intervalFloor=service//rate)
                examples.append(row)
                if ev=='ShopPurchase':
                    receipts[uid]=row
                elif ev=='WholesaleSale':
                    row['minimum']=minimum
        elif ev=='WholesaleReserved' and examples:
            row=examples[-1]
            if (row['operation']=='WholesaleSale' and t==row['tick'] and row['id']==int(reason)
                    and row['command']==cmd and 'receipt' not in row):
                row['receipt']=uid
                receipts[uid]=row
        elif ev=='GoodsCollected' and uid in receipts:
            receipts[uid].setdefault('collected',[]).append([t,q])
            # Сопоставляем лишь полную выдачу, непосредственно перед
            # погрузкой того же товара для этого же цеха.
            if q==receipts[uid]['units']:
                matching[e['sequence']+1]=receipts[uid]
    for row in examples:
        row['nextUses']=[[t,q] for t,q in uses[row['plant'],row['item']] if t>row['tick']][:row['units']]
    availability=defaultdict(Counter)
    last=stats['tick']
    # Даже нижняя граница цены терминала может оказаться выше лимита.
    # Не используем будущие цены и не предполагаем наличие товара.
    content=scenario['economy']['productionContent']
    trade=content['trade']
    assert trade['enabled'] and trade['spreadPercent']==100
    ask=next(x['unitPriceMinor'] for x in content['imports'] if x['itemId']=='steel')
    basis=next(x['basePriceMinor'] for x in scenario['items'] if x['id']=='steel')
    floor=max(basis+1,(ask*(100-trade['priceSwingPercent'])+99)//100)
    steel=Counter(floorMinor=floor)
    debts=[]
    for sample in stats['community']:
        for a in sample['assets']:
            if a['asset']['kind']!='plant':
                continue
            for part in a['asset']['parts']:
                x=availability[part['item']]
                x['observations']+=1
                x['covered']+=part['stock']>part['due']
                x['overdue']+=part['due']>0
                if part['item']=='steel' and part['due']>0:
                    p=a['asset']['id']
                    m=next((m for t,m in reversed(mandates[p]) if t<=sample['tick']),None)
                    if m and m['maintenance'] and not m['paused']:
                        steel['active']+=1
                        steel['capital']+=m['capital']
                        steel['belowFloor']+=m['capital'] and m['ceilingMinor']<floor
                    if sample['tick']==last:
                        debts.append(dict(plant=p,actor=a['actor'],due=part['due'],
                                          ceiling=m and m['ceilingMinor'],capital=m and m['capital']))
                if sample['tick']==last:
                    for key in ('stock','used','due'):
                        x[key]+=part[key]
    return dict(categories=categories,availability=availability,steel=steel,debts=debts,expanded=examples)

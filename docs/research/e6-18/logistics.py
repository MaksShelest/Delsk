"""E6.18. Сверка занятости, движения и небольших доставок по полному миру Runner."""
import argparse
import csv
from collections import Counter, defaultdict
import gzip
import json
from pathlib import Path
import re


def records(path, pattern=None):
    with (path.open('rb') if path.exists() else gzip.open(str(path)+'.gz','rb')) as f:
        for line in f:
            if pattern is None or pattern.search(line):
                yield json.loads(line)


def readings(windows):
    totals=Counter()
    cuts={key:Counter() for key in ('travelModes','travelGoals','idleReasons','idleCauses',
                                    'missingItems','elsewhere')}
    time='ownerTravelTicks ownerIdleTicks ownerHandlingTicks ownerHarvestTicks ownerSaleTicks'.split()
    keys=time+(' ownerLoadedTicks ownerDrivingTicks lineTicks advancedTicks starvedTicks trips outputUnits'
               ' starvedWithStock starvedNoTruck equipmentTicks equipmentWorkTicks machineUnits manualUnits'
               ' logisticsMinor batches workPoints').split()
    for key in ('staffTicks','travel','distance'):
        cuts[key]=Counter()
    for w in windows:
        for key in ('staffTicks','travel','distance'):
            cuts[key].update(w['living'][key])
        totals['roadFeesMinor']+=w['living']['roadFeesMinor']
        for actor in w['actors'].values():
            assert sum(actor[k] for k in time)==w['endTick']-w['startTick']
            totals.update({k:actor[k] for k in keys})
            for key,cut in cuts.items():
                if key not in ('staffTicks','travel','distance'):
                    cut.update(actor[key])
            for line in actor['lines'].values():
                totals.update({k:line[k] for k in ('enabledTicks','openOrderTicks','openOrderAdvancedTicks',
                                                  'contractTicks','contractAdvancedTicks')})
    assert totals['lineTicks']==totals['advancedTicks']+cuts['idleCauses'].total()
    assert cuts['idleCauses'].total()==cuts['idleReasons'].total()
    assert totals['starvedTicks']==cuts['missingItems'].total()
    assert cuts['elsewhere'].total()==cuts['idleCauses']['InputsElsewhere']
    assert totals['ownerTravelTicks']==cuts['travelGoals'].total()==cuts['travelModes'].total()
    return dict(start=windows[0]['startTick'],end=windows[-1]['endTick'],**totals,
                **{k:dict(c.most_common()) for k,c in cuts.items()})


def cell(p):
    return (p['x'],p['z'])


TYPES=re.compile(rb'"type":"(MovementStarted|MovementArrived|MovementInterrupted|MovementCancelled|MovementBlocked|'
                 rb'MovementRecovered|TransferCompleted|HarvestCompleted|CapitalSaleSettled|CapitalSaleRequested|'
                 rb'MaintenanceUsed|MaintenanceDue|MaintenanceSettled|ImportPurchased|'
                 rb'TransferCancelled|HarvestCancelled|'
                 rb'CommandAccepted|CommandRejected|LogisticsTripCompleted|LogisticsJobDispatched|'
                 rb'FreightUnitsReceived|LogisticsCargoLoaded|LogisticsCargoReturned|'
                 rb'RouteCompleted|RouteCancelled|RouteConfigured|RouteTurnedBack|RouteReturned|HaulClosed)"')


def events(run,end,window,commands,state,recorded,periods):
    paired={f"{x['outputId']['value']}:{x['inputId']['value']}" for x in state['enterprises']}
    parts=('plank','steel','lubricant','spare')
    plants={x['id']['value'] for x in state['enterprises']}
    bags={x['id']['value']:x['inventoryId']['value'] for x in state['participants']}
    maintenance=Counter()
    used=Counter()
    imported=defaultdict(Counter)
    due={}
    previous={}
    hand=defaultdict(Counter)
    starts={}
    within=[]
    routes={}
    receipt=Counter()
    places={s['id']['value']:cell(s['position']) for s in state['inventories']}
    transit=defaultdict(Counter)
    dispatched=defaultdict(list)
    active={}
    visit={}
    recent={}
    last={}
    totals=Counter()
    counts=Counter()
    diagnostics=Counter()
    closed={}
    direct=defaultdict(Counter)
    samples={}
    seen={}
    unresolved={}
    def classify(leg,result):
        leg['observation']=result
        totals[result]+=leg['ticks']
        counts[result]+=1
        # После старта владелец в пути уже на этом тике, в момент прибытия — нет.
        for period in periods.values():
            ticks=min(period['end']+1,leg['tick']+leg['ticks'])-max(period['start']+1,leg['tick'])
            if ticks>0:
                period['motion'][result]+=ticks
        for flag in ['return100','repeat100','failed']:
            if leg.get(flag):
                totals[flag]+=leg['ticks']
                counts[flag]+=1
        key='failed' if leg.get('failed') else result
        if key not in ('goods','other','sale') and (key not in samples or samples[key]['ticks']<leg['ticks']):
            samples[key]=leg
    def close(actor,final=False):
        leg=visit.pop(actor,None)
        if not leg:
            return
        if leg.get('sale'):
            result='sale'
        elif leg.get('goods'):
            result='goods'
        elif leg.get('order') and (not final or leg['orderTick']+window<=end):
            result='noSale'
        elif leg.get('local'):
            result='other'
        elif final:
            result='atEnd'
        else:
            result='noLocalAction'
            unresolved[leg['command']]=leg
        classify(leg,result)
    for e in records(run/'events.jsonl',TYPES):
        actor=(e.get('actorId') or {}).get('value')
        if not actor:
            continue
        ev,t,uid=e['type'],e['tick'],e.get('entityId')
        cmd=e.get('commandId')
        if ev=='MaintenanceUsed' and uid in plants:
            used[e['itemId']]+=e['quantity']
        elif ev=='MaintenanceDue' and uid in plants:
            assert uid not in due
            maintenance['episodes']+=1
            due[uid]=t
        elif ev=='MaintenanceSettled' and uid in plants:
            maintenance['overdueTicks']+=t-due.pop(uid)
        elif ev=='ImportPurchased' and e['itemId'] in parts and commands.get(cmd,{}).get('action',{}).get('kind')=='SetSupplyPolicy':
            x=imported[e['itemId']]
            x['orders']+=1
            x['units']+=e['quantity']
            x['minor']+=e['amountMinor']
            x['bulk']+=e['quantity']>1
        elif ev=='LogisticsJobDispatched':
            routes[uid]=e['reasonCode']
            starts[uid]=t
            if routes[uid].startswith('transport:'):
                _,source,_,item=routes[uid].split(':')
                dispatched[actor,places.get(int(source)),item].append((t,uid))
        elif ev in ('FreightUnitsReceived','LogisticsCargoLoaded','LogisticsCargoReturned'):
            if ev=='FreightUnitsReceived':
                receipt[uid]+=e['quantity']
            if routes.get(uid,'').startswith('transport:'):
                _,_,dest,item=routes[uid].split(':')
                assert item==e['itemId']
                transit[actor,int(dest),item][t]+=e['quantity']*(1 if ev=='LogisticsCargoLoaded' else -1)
        elif ev=='LogisticsTripCompleted':
            route=routes.pop(uid,None)
            start=starts.pop(uid)
            item=e['itemId']
            q=receipt.pop(uid,0)
            x=direct[item]
            assert 0<=q<=e['quantity']
            if q<e['quantity']:
                x['undelivered']+=e['quantity']-q
            if route and route.startswith('transport:') and ':'.join(route.split(':')[1:3]) in paired:
                _,source,dest,_=route.split(':')
                assert places[int(source)]==places[int(dest)]
                x['selfTrips']+=1
                x['selfUnits']+=q
                x['selfTicks']+=t-start
                x['selfWagesMinor']+=e['amountMinor']
                if item not in parts and len(within)<3:
                    within.append(dict(actor=actor,trip=uid,start=start,end=t,route=route,received=q,
                                       fee=e['amountMinor']))
            x['trips']+=1
            x['units']+=q
            x['wagesMinor']+=e['amountMinor']
            key=(actor,item)
            if 0<q<=2:
                x['small']+=1
                if key in seen and t-seen[key][0]<=100 and 0<seen[key][1]<=2:
                    x['again100']+=1
                    if route and route==seen[key][2]:
                        x['sameRoute100']+=1
                        samples.setdefault('direct',dict(actor=actor,tick=t,trip=uid,previous=seen[key],
                                                        job=route,item=item,quantity=q))
            seen[key]=(t,q,route,uid)
        elif ev=='HaulClosed':
            closed[uid]=t
        elif ev.startswith('Route'):
            counts[ev]+=1
        elif ev in ('MovementRecovered','TransferCancelled','HarvestCancelled'):
            diagnostics[ev+':'+str(e.get('reasonCode'))]+=1
        elif ev=='MovementStarted':
            previous.pop(actor,None)
            close(actor)
            assert actor not in active
            target=cell(commands[cmd]['action']['target'])
            active[actor]=dict(actor=actor,tick=t,command=cmd,source=last.get(actor),target=target)
            if (e.get('reasonCode') or '').isdigit():
                active[actor]['eta']=int(e['reasonCode'])
        elif ev in ('MovementArrived','MovementInterrupted','MovementCancelled','MovementBlocked'):
            leg=active.pop(actor)
            leg.update(ticks=t-leg['tick'],stop=t)
            if ev!='MovementArrived':
                leg['reason']=e.get('reasonCode')
                classify(leg,ev)
                last.pop(actor,None)
                continue
            target=leg['target']
            if 'eta' in leg:
                diagnostics['timedArrivals']+=1
                diagnostics['arrivedLater']+=t>leg['eta']
                diagnostics['arrivedEarlier']+=t<leg['eta']
                diagnostics['lateTicks']+=max(0,t-leg['eta'])
                diagnostics['earlyTicks']+=max(0,leg['eta']-t)
            visit[actor]=leg
            key=(actor,target)
            if key in recent and t-recent[key]<=100:
                leg['return100']=True
            recent[key]=t
            key=(actor,leg['source'],target)
            if key in recent and t-recent[key]<=100:
                leg['repeat100']=True
            recent[key]=t
            last[actor]=target
        elif actor in visit:
            leg=visit[actor]
            if ev in ('CommandRejected','CommandAccepted') and cmd in commands:
                op=commands[cmd]['action']['kind']
                if ev=='CommandRejected':
                    leg.setdefault('failed',dict(tick=t,command=cmd,action=op,reason=e.get('reasonCode')))
                elif op in ('Build','PlaceEquipment','PackEquipment','CollectProvincialSupply',
                            'SellCityGoods','SellProvincialOutput','AttachHandcart','ParkHandcart','BuyEquipment',
                            'BoardVehicle','DeliverContract','DeliverKit','BuyExpansionLand','ModernizeWorkshop',
                            'OutfitWorkshop','UpgradeEquipment','StartMunicipalShift') or (
                            op=='CollectWholesale' and not commands[cmd]['action'].get('enabled')):
                    leg['local']=op
            if ev in ('TransferCompleted','HarvestCompleted') and e['quantity']>0:
                leg['goods']=e['itemId']
            if ev=='CapitalSaleRequested' and cmd in commands:
                leg['order']=e['itemId']
                leg['orderTick']=t
            if ev=='CapitalSaleSettled' and leg.get('order')==e['itemId'] and e['quantity']>0:
                leg['sale']=e['amountMinor']
        # Два последовательных переноса через багаж владельца без
        # промежуточного движения. Суммируем лишь пересечение объёмов.
        if ev=='TransferCompleted' and cmd in commands:
            action=commands[cmd]['action']
            prior=previous.pop(actor,None)
            if prior and prior['itemId']==e['itemId'] and action['source']['value']==bags[actor]:
                source=commands[prior['commandId']]['action']['source']['value']
                if f"{source}:{action['destination']['value']}" in paired:
                    x=hand[e['itemId']]
                    x['pairs']+=1
                    x['units']+=min(prior['quantity'],e['quantity'])
            if action['destination']['value']==bags[actor]:
                previous[actor]=e
    for actor in list(visit):
        close(actor,True)
    for leg in active.values():
        leg['ticks']=end+1-leg['tick']
        classify(leg,'movingAtEnd')
    stale=[dict(**c,closed=closed[c['route']]) for c in recorded if c['route'] in closed]
    maintenance['open']=len(due)
    maintenance['overdueTicks']+=sum(end+1-since for since in due.values())
    return dict(ticks=totals,counts=counts,diagnostics=diagnostics,staleCycles=stale,direct=direct,
                service=dict(**maintenance,used=used,imports=imported),hand=hand,within=within,
                examples=samples),unresolved,dispatched,transit


def decisions(run,window,commands,data,unresolved,dispatched):
    journal=run/'decision-journal.jsonl'
    if not journal.exists():
        return None
    samples=Counter()
    locations={}
    selected=[]
    unserved=defaultdict(Counter)
    sample=None
    remaining=unresolved.copy()
    for row in records(journal,re.compile(rb'"status":"selected"|"action":"Location"|"reason":"DelegatedPickup"')):
        d=row['data']
        action=d['action']
        if d['status']=='selected' and action!='PersonalTravel':
            for cmd in (d.get('details') or {}).get('commands') or []:
                if cmd in remaining:
                    leg=remaining.pop(cmd)
                    x=unserved[action]
                    x['count']+=1
                    x['ticks']+=leg['ticks']
                    # Ищем самостоятельное поручение по тому же товару у
                    # этого адреса, выданное, пока владелец был в дороге.
                    if action=='CollectPaid':
                        pickups=dispatched.get((leg['actor'],leg['target'],d.get('item')),[])
                        for t,uid in pickups:
                            if leg['tick']<=t<=leg['stop']:
                                x['alsoSent']+=1
                                x['alsoSentTicks']+=leg['ticks']
                                if not sample or leg['ticks']>sample['ticks']:
                                    sample=dict(**leg,dispatch=t,trip=uid,item=d['item'])
                                break
        if action=='PaidPickup' and d['reason']=='DelegatedPickup':
            samples['deferredQueued' if d['details']['queued'] else 'deferredExpected']+=1
        elif action=='Location':
            samples['site:'+d['reason']]+=1
            if d['reason']=='InitialPlan':
                review=d['details']
                p=review['choices'][0]
                locations[row['firstTick'],row['actor']]=dict(actor=row['actor'],tick=row['firstTick'],available=review['available'],
                    evaluated=review['detailed'],choice=p['plot'],land=p['landMinor'],
                    manual=p['manualTicks'],mixed=p['mixedTicks'],freight=p['freightTicks'])
        elif action=='PersonalTravel' and d['status']=='selected':
            samples['mode:'+d['reason']]+=1
            if d['details'].get('car') is not None:
                samples['carPriced']+=1
        elif action=='HaulOutput' and d['status']=='selected':
            samples['haul']+=1
            if d['reason']=='FundedDemand':
                selected.append(row)
    # Скрининг исчезнувшего спроса по сроку публикации до начала поездки.
    # Не требуют знания чужого будущего решения, продаж или конкретного пути.
    # Считаем фактическое исполнение по следующей остановке отдельно.
    # Каждая оплата должна иметь личный запрос к этой заявке в той же поездке.
    history=defaultdict(list)
    positions={}
    for c in commands.values():
        log=history[c['actorId']['value']]
        positions[c['commandId']]=len(log)
        log.append(c)
    receipts=defaultdict(list)
    for x in data['settlements']:
        if x['accepted']>0:
            receipts[x['seller']['value'],x['offerId']].append(x)
    offers=defaultdict(list)
    for x in data['capitalOffers']:
        if x['originalQuantity']>0:
            offers[x['itemId']].append(x)
    examples=[]
    for row in selected:
        a,t,d=row['actor'],row['firstTick'],row['data']
        item=d['item']
        if item in ('bread','cheese','curd','cream','pastry','furniture'):
            samples['cityPossible']+=1
            continue
        candidates=[x for x in offers[item] if x['createdTick']<=t<(x.get('expiresAtTick') or 10**12)]
        if not candidates:
            continue
        samples['reviewed']+=1
        # План HaulOutput включает обработку, путь и старое окно торговли.
        # Нужен хотя бы ещё один тик на подачу команды. Не прибавляем лаг
        # перемещения, чтобы не завышать потери на коротких маршрутах.
        earliest=t+d['duration']-window+1
        last=max(x.get('expiresAtTick') or 10**12 for x in candidates)
        if earliest>last:
            samples['expired']+=1
            samples['affectedPlanTicks']+=d['duration']
            first=d['details']['commands'][0]
            log=history[a]
            i=positions[first]
            if log[i]['action']['kind']=='MoveTo':
                i+=1
            q=0
            sale=None
            if i+1<len(log) and log[i]['action']['kind']=='Transfer' and log[i]['action']['itemId']==item and log[i+1]['action']['kind']=='MoveTo':
                q=log[i]['action']['quantity']
                samples['matched']+=1
                samples['taken']+=q
                for j in range(i+2,len(log)):
                    action=log[j]['action']
                    if action['kind']=='MoveTo':
                        break
                    if action['kind']=='SellAvailableToCapital' and action['itemId']==item:
                        request=log[j]['issuedAtTick']+1
                        sale=next((x for x in receipts[a,action['offerId']] if request<=x['tick']<=request+window),None)
                        if sale:
                            samples['subsequentSale']+=1
                            samples['accepted']+=sale['accepted']
                            samples['paymentMinor']+=sale['paidMinor']
                            break
            if len(examples)<3:
                examples.append(dict(tick=t,actor=a,item=item,expiry=last,request=earliest,
                                     command=first,taken=q,settlement=sale))
    if remaining:
        unserved['unknown']=dict(count=len(remaining),ticks=sum(x['ticks'] for x in remaining.values()))
    return dict(counts=samples,unserved=unserved,alsoSent=sample,sites=list(locations.values()),expiry=examples)


def fleet(stats):
    motion=stats['movement']['objects']
    live=[r for r in stats['routes'] if r['started']>0 and r['state']!='Completed']
    closed=[r for r in stats['routeCycles'] if r['status']=='completed']
    sums=Counter()
    for part in stats['transport']:
        sums.update({k:part[k] for k in ('cycles','payroll','distance','empty','work','potential',
            'emptyCapacityDistance','delivered','awaitingStock','replans','driverShortage','budgetShortage',
            'manualTicks','autoTicks','loadingTicks','unloadingTicks','urgentTrips','queue','wait')})
    idle=Counter()
    for v in stats['vehicles'].values():
        idle.update(v['idle']['byReason'])
    return dict(**sums,vehicles=len(stats['vehicles']),idle=idle,maxWait=max(x['maxWait'] for x in motion),
                warnings=sum(x['warning'] for x in motion),open=len(live),recordedOpen=len(stats['openCycles']),
                interrupted=sum(r['status']=='interrupted' for r in stats['routeCycles']),
                routeCompleted=len(closed),partial=sum(r['partial'] for r in closed),
                emptyCycles=sum(not(r['loaded'] or r['delivered'] or r['sold']) for r in closed))


def sampled(stats,scenario,transit,state):
    # Срезы каждые 100 тиков по всем нужным товарам, в т.ч. на паузе
    # и между запусками партий. Нет атрибуции каждой заявке из журнала.
    by_item=defaultdict(Counter)
    volume={i['id']:i['unitVolume'] for i in scenario['items']}
    inputs={e['id']['value']:e['inputId']['value'] for e in state['enterprises']}
    balance=Counter()
    changes={k:sorted(v.items(),reverse=True) for k,v in transit.items()}
    for row in stats['availability']:
        item=row['item']
        c=row['context']
        key=(row['actor'],inputs.get(row['enterprise']),item)
        pending=changes.get(key)
        while pending and pending[-1][0]<=row['tick']:
            balance[key]+=pending.pop()[1]
        # Прямые рейсы между складами. Для старого экспорта прибавить
        # их к свободному грузу нельзя без проверки адресов маршрута.
        direct=balance[key]
        assert direct>=0
        if row.get('directInTransit') is not None:
            assert row['inTransit']>=row['directInTransit']>=direct
        lack=c['required']-row['input']
        if lack<=0:
            continue
        x=by_item[item]
        x['short']+=1
        x['own']+=row['ownFree']>=c['required']
        x['machine']+=row['machines']>=lack
        x['paid']+=row['waiting']>=lack
        x['onWay']+=row['inTransit']>=lack
        x['directPhysical']+=direct>=lack
        x['local']+=row['orderable']>=lack
        x['harvestable']+=c['harvestable']>=lack
        x['affordableImport']+=((row['importUnits'] or 0)>=lack and c['price']>0 and c['funds']>=lack*c['price'])
        if row['ownFree']-c['inVehicle']>=c['required'] and not (row['inTransit'] or direct) and c['idleVehicles'] and (
                c['inputRoom']>=lack*volume[item] and row['outputFreeVolume']>0):
            x['idleWithStock']+=1
    return by_item


def flour_audit(run,stats,state,commands):
    # Отдельная проверка исходной пары 1.21 / 1.22 в городе N42. Здесь
    # ровно один пищевой цех на корпус, у хлеба один вход. На другой
    # конфигурации эти условия и восстановленные остатки проверяются заново.
    plants={u['id']['value']:u for u in state['enterprises']
            if u['recipeId'] in ('bake_bread','mill_flour')}
    assert len(plants)==2 and all(len(e['workshops'])==1 for e in plants.values())
    actors={u['ownerId']['value'] for u in plants.values()}
    assert len(actors)==len(plants) and stats['tick']==10000
    days=defaultdict(list)
    for e in records(run/'events.jsonl',re.compile(rb'"itemId":"flour"|"type":"(ProductionSettingChanged|'
            rb'IndustryPreparationStarted|RecipeChanged|WorkshopBatchStarted|ProductionCompleted)"|'
            rb'"reasonCode":"transport:[0-9]+:[0-9]+:flour"')):
        if (e.get('actorId') or {}).get('value') in actors:
            days[e['tick']].append(e)
    end=stats['tick']
    result={}
    for pid,plant in plants.items():
        actor=plant['ownerId']['value']
        feed,output=(plant[k]['value'] for k in ('inputId','outputId'))
        balance=Counter()
        counts=Counter()
        timeline={x['tick']:x['input'] for x in stats['availability'] if x['item']=='flour' and x['enterprise']==pid}
        trips={}
        recipe='bake_bread'
        enabled=False
        batch=None
        last=0
        per_window=Counter()
        for t in range(1,end+1):
            completed=False
            for e in days.get(t,()):
                if e['actorId']['value']!=actor:
                    continue
                ev,uid,q,reason=e['type'],e['entityId'],e['quantity'],e['reasonCode']
                if ev=='RecipeChanged' and uid==pid:
                    recipe=reason
                elif ev=='ProductionSettingChanged' and uid==pid:
                    enabled=reason=='Enabled'
                elif ev=='IndustryPreparationStarted' and uid==pid:
                    enabled=False
                elif ev=='WorkshopBatchStarted' and int(reason)==pid:
                    assert batch is None and recipe==e['itemId']
                    batch=uid
                elif ev=='ProductionCompleted' and uid==batch:
                    batch=None
                    completed=True
                    if e['itemId']=='flour':
                        balance[output]+=q
                elif ev=='LogisticsJobDispatched':
                    trips[uid]=tuple(map(int,reason.split(':')[1:3]))
                elif e['itemId']=='flour':
                    if ev in ('ProductionBatchStarted','DefectMaterial') and uid==batch:
                        balance[feed]-=q
                    elif ev=='WholesaleSale':
                        balance[output]-=q
                    elif ev=='LogisticsTripPrepared':
                        balance[trips[uid][0]]-=q
                    elif ev=='FreightUnitsReceived':
                        balance[trips[uid][1]]+=q
                    elif ev=='TransferStarted':
                        balance[commands[e['commandId']]['action']['source']['value']]-=q
                    elif ev=='StockTransferred':
                        balance[uid]+=q
                    else:
                        assert ev not in ('TransferCancelled','LogisticsCargoReturned','RouteLoaded','RouteUnloaded')
            assert balance[feed]>=0 and balance[output]>=0, (actor,t,balance[feed],balance[output])
            if t in timeline:
                assert timeline[t]==balance[feed],(actor,t,timeline[t],balance[feed])
            if recipe=='bake_bread' and enabled and batch is None and not completed and balance[feed]==0:
                counts['starved']+=1
                per_window[(t-1)//1000]+=1
                if balance[output]>0:
                    counts['onOutput']+=1
                    counts['episodes']+=last+1!=t
                    last=t
        for inv in state['inventories']:
            key=inv['id']['value']
            if key in (feed,output):
                free=sum(x['quantity']-x['reserved'] for x in inv['stock'] if x['itemId']=='flour')
                assert free==balance[key],(actor,key,free,balance[key])
        counts['measured']=sum(w['actors'][str(actor)]['missingItems'].get('flour',0)
            for w in stats['industrial']['windows'])
        for w in stats['industrial']['windows']:
            assert w['endTick']-w['startTick']==1000
            assert per_window[w['startTick']//1000]==w['actors'][str(actor)]['missingItems'].get('flour',0)
        counts['inputChecks']=len(timeline)
        result[actor]=counts
    return result


def diagnostics(path):
    source=path.read_bytes()
    if len(source)<40*1024**2:
        return json.loads(source),None
    # В длинных мирах пропускаем историю кошельков и платежей между двумя
    # полями корневого объекта. Не разворачиваем её в словари Python.
    start=source.index(b'"community":[')
    stop=source.rindex(b'"routes":[')
    cap=re.compile(rb'"tick":(\d+),"city":\{"residents":440,').search(source,start,stop)
    assert 0<start<stop and source[stop-2:stop]==b'],'
    return json.loads(source[:start]+source[stop:]),int(cap[1]) if cap else None


def mature(stats,first):
    if first is None:
        return {}
    high=(first+999)//1000*1000
    low=first//1000*1000
    end=stats['tick']
    length=min(low,end-high,20000)
    spans={'before':(low-length,low),'after':(high,high+length),'last':(end-20000,end)}
    if end>=92000:
        spans['common']=(72000,92000)
    periods={}
    for label,(start,stop) in spans.items():
        if stop<=start:
            continue
        row=readings(stats['industrial']['windows'][start//1000:stop//1000])
        assert row['start']==start and row['end']==stop
        trucks=Counter()
        for trip in stats['transport']:
            if trip['end']<=start or trip['start']>=stop:
                continue
            assert start<=trip['start']<=trip['end']<=stop
            trucks.update({k:trip[k] for k in ('cycles','payroll','distance','empty','work','potential',
                'delivered','awaitingStock','replans','driverShortage','budgetShortage','loadingTicks','unloadingTicks')})
        periods[label]=dict(**row,trucks=trucks,motion=Counter())
    return periods


def collect(folder,flour=False,maintenance=False):
    run=folder/'run'
    assert json.loads((folder/'cost.json').read_bytes())['exit']==0
    assert json.loads((run/'run-progress.json').read_bytes())['phase']=='completed'
    stats,first=diagnostics(run/'economy-diagnostics.json')
    summary=json.loads((run/'summary.json').read_bytes())
    settings=json.loads((run/'resolved-settings.json').read_bytes())
    scenario=json.loads((run/'scenario.json').read_bytes())
    window=scenario['tradeWindowTicks']
    supply=scenario['economy']['enterpriseSupply']['continuous']
    assert summary['status']=='succeeded' and stats['tick']==summary['tick']
    assert stats['stateHash']==summary['stateHash']
    del summary
    timeline=stats['industrial']['windows']
    assert timeline[0]['startTick']==0 and timeline[-1]['endTick']==stats['tick']
    all_time=readings(timeline)
    state=json.loads((run/'final-state.json').read_bytes())
    if first and not (run/'decision-journal.jsonl').exists():
        state={k:state[k] for k in ('enterprises','participants','inventories')}
    # Для сравнения достаточно идентификаторов и адресов вместо всего тела команд.
    commands={}
    fields=('kind','target','itemId','quantity','offerId','enabled','source','destination')
    for row in records(run/'commands.jsonl'):
        c=row['command']
        commands[c['commandId']]=dict(actorId=c['actorId'],issuedAtTick=c['issuedAtTick'],
            commandId=c['commandId'],action={k:v for k,v in c['action'].items() if k in fields})
    periods=mature(stats,first)
    legs,unresolved,dispatched,transit=events(run,stats['tick'],window,commands,state,stats['openCycles'],periods)
    if periods:
        for name,part in periods.items():
            assert sum(part['motion'].values())==part['ownerTravelTicks'],(name,part['motion'],part['ownerTravelTicks'])
        legs.update(firstCap=first,periods=periods)
    if flour:
        legs['flour']=flour_audit(run,stats,state,commands)
    if supply.get('adaptiveMaintenanceV2',False):
        legs['adaptiveV2']=True
    if supply.get('servicePricing',False):
        legs['servicePricing']=True
    if maintenance:
        from service_check import purchasing
        legs['service']['audit']=purchasing(run,scenario,state,stats,records)
    flags={'return100','repeat100','failed'}
    assert sum(v for k,v in legs['ticks'].items() if k not in flags)==all_time['ownerTravelTicks']
    assert sum(x['trips'] for x in legs['direct'].values())+legs['counts']['RouteCompleted']==all_time['trips']
    return dict(world=folder.name,seed=settings['seed'],economy=settings['economyProfileId'],
                speed=settings['movementSpeedMultiplier'],versions=sorted({x['kind'] for x in settings['controllers']}),
                batch=supply.get('maintenanceBatch',0),reuse=supply.get('reuseOutput',False),
                adaptive=supply.get('adaptiveMaintenance',False),
                hash=stats['stateHash'],decisions=decisions(run,window,commands,state,unresolved,dispatched),
                fleet=fleet(stats),samples=sampled(stats,scenario,transit,state),metricsVersion=stats['metricsVersion'],
                windows=[all_time]+([readings(timeline[-2:])] if len(timeline)>2 else []),
                owner={k:v for k,v in stats['ownerHaul'].items() if isinstance(v,int)},**legs)


def verify():
    root=Path(__file__).parent/'data'
    with (root/'runs.csv').open(encoding='utf-8') as f:
        runs={x['world']:x for x in csv.DictReader(f)}
    with (root/'windows.csv').open(encoding='utf-8') as f:
        windows={(x['world'],int(x['start']),int(x['end'])):x for x in csv.DictReader(f)}
    with (root/'maturity.csv').open(encoding='utf-8') as f:
        maturity={(x['world'],x['phase']):x for x in csv.DictReader(f)}
    seen=set()
    control=None
    for r in records(root/'logistics.jsonl'):
        world=r['world']
        assert world not in seen and runs[world]['hash']==r['hash']
        seen.add(world)
        if world=='control':
            control=r
        if world=='service42':
            assert r['servicePricing'] and not r['adaptive'] and control
            assert all(control[k]==r[k] for k in ('windows','ticks','counts','direct','service','decisions'))
            for name in ('commands','events','ledger'):
                assert runs[world][name]==runs['control'][name]
            assert runs[world]['scenario']!=runs['control']['scenario']
        m=r['windows'][0]
        row=windows[world,0,m['end']]
        for key,source in (('trips','trips'),('advancedTicks','work'),('lineTicks','line'),
                           ('starvedTicks','starved'),('outputUnits','output')):
            assert m[key]==int(row[source]), (world,key)
        assert m['ownerTravelTicks']==sum(m['travelGoals'].values())==sum(m['travelModes'].values())
        assert m['ownerTravelTicks']==sum(v for k,v in r['ticks'].items() if k not in ('return100','repeat100','failed'))
        assert m['lineTicks']==m['advancedTicks']+sum(m['idleCauses'].values())
        assert m['starvedTicks']==sum(m['missingItems'].values())
        assert m['trips']==sum(x['trips'] for x in r['direct'].values())+r['counts'].get('RouteCompleted',0)
        assert m['logisticsMinor']==round(float(row['freight'])*100)
        for label,part in r.get('periods',{}).items():
            assert sum(part['motion'].values())==part['ownerTravelTicks']==sum(part['travelModes'].values())
            assert part['starvedTicks']==sum(part['missingItems'].values())
            assert part['advancedTicks']+sum(part['idleCauses'].values())==part['lineTicks']
            if label=='common':
                assert (part['start'],part['end'])==(72000,92000)
                continue
            ref=maturity[world,label]
            assert r['firstCap']==int(ref['firstCap'])
            for name,field in [('start','start'),('end','end'),('advancedTicks','work'),('lineTicks','line'),
                               ('starvedTicks','starved'),('trips','trips'),('outputUnits','output')]:
                assert part[name]==int(ref[field])
            assert part['logisticsMinor']==round(float(ref['freight'])*100)
        if 'flour' in r:
            assert m['missingItems']['flour']==sum(x['starved'] for x in r['flour'].values())
            assert all(x['measured']==x['starved']>=x['onOutput']>=x['episodes'] for x in r['flour'].values())
        service=r['service']
        if 'audit' in service:
            audit=service['audit']
            availability=audit['availability']
            assert service['used']=={k:x['used'] for k,x in availability.items() if x['used']}
            assert all(x['observations']>=x['covered']+x['overdue'] for x in availability.values())
            assert sum(x['due'] for x in audit['debts'])==availability['steel']['due']
            steel=Counter(audit['steel'])
            assert availability['steel']['overdue']>=steel['active']>=steel['capital']>=steel['belowFloor']
            for key,source in (('units','units'),('operations','orders'),('bulk','bulk'),('minor','minor')):
                assert sum(x[key] for k,x in audit['categories'].items() if k.endswith('_ImportPurchased'))==sum(
                    x[source] for x in service['imports'].values())
            if r.get('adaptiveV2'):
                assert r['adaptive'] and all(x['interval']>=x['intervalFloor'] for x in audit['expanded'])
            for x in audit['expanded']:
                assert x['units']>1 and x['target']>1 and sum(q for _,q in x.get('collected',[]))<=x['units']
                if x['operation']=='WholesaleSale':
                    assert 0<x['minimum']<=x['units']
                if 'trip' in x:
                    trip=x['trip']
                    assert x['tick']<=trip['dispatch']<=x['collected'][0][0]<=trip['end']<=m['end']
                    assert len(x['collected'])==1 and x['collected'][0][1]==x['units']
    assert seen
    print('Проверено миров с логистикой',len(seen))


if __name__=='__main__':
    if not __debug__:
        raise RuntimeError('Для сверки необходимы проверки Python. Запустите без -O.')
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('world',type=Path,nargs='*')
    p.add_argument('--flour',action='append',default=[],help='Имя мира из исходной пары для аудита муки')
    p.add_argument('--maintenance',action='append',default=[],help='Мир N42 с одной линией на корпус для проверки ТО')
    p.add_argument('--verify',action='store_true',help='Сверить сохранённую выборку без исходных каталогов')
    args=p.parse_args()
    if args.verify:
        if args.world or args.flour or args.maintenance:
            p.error('Для проверки компактных данных не указывайте исходные каталоги.')
        verify()
    elif not args.world or not set(args.flour+args.maintenance)<={d.name for d in args.world}:
        p.error('Нужны каталоги миров, в том числе всех отмеченных --flour и --maintenance.')
    else:
        for folder in args.world:
            data=collect(folder,folder.name in args.flour,folder.name in args.maintenance)
            print(json.dumps(data,ensure_ascii=False,separators=(',',':')),flush=True)

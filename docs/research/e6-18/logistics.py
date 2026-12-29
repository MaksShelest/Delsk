"""E6.18. Сверка занятости, движения и небольших доставок по полному миру Runner."""
import argparse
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
                 rb'TransferCancelled|HarvestCancelled|'
                 rb'CommandAccepted|CommandRejected|LogisticsTripCompleted|LogisticsJobDispatched|'
                 rb'FreightUnitsReceived|LogisticsCargoLoaded|LogisticsCargoReturned|'
                 rb'RouteCompleted|RouteCancelled|RouteConfigured|RouteTurnedBack|RouteReturned|HaulClosed)"')


def events(run,end,window,commands,state,recorded):
    paired={f"{x['outputId']['value']}:{x['inputId']['value']}" for x in state['enterprises']}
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
        if ev=='LogisticsJobDispatched':
            routes[uid]=e['reasonCode']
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
            item=e['itemId']
            q=receipt.pop(uid,0)
            x=direct[item]
            assert 0<=q<=e['quantity']
            if q<e['quantity']:
                x['undelivered']+=e['quantity']-q
            if route and route.startswith('transport:') and ':'.join(route.split(':')[1:3]) in paired:
                x['selfTrips']+=1
                x['selfUnits']+=q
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
    for actor in list(visit):
        close(actor,True)
    for leg in active.values():
        leg['ticks']=end+1-leg['tick']
        classify(leg,'movingAtEnd')
    stale=[dict(**c,closed=closed[c['route']]) for c in recorded if c['route'] in closed]
    return dict(ticks=totals,counts=counts,diagnostics=diagnostics,staleCycles=stale,direct=direct,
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


def collect(folder):
    run=folder/'run'
    assert json.loads((folder/'cost.json').read_bytes())['exit']==0
    assert json.loads((run/'run-progress.json').read_bytes())['phase']=='completed'
    stats=json.loads((run/'economy-diagnostics.json').read_bytes())
    summary=json.loads((run/'summary.json').read_bytes())
    settings=json.loads((run/'resolved-settings.json').read_bytes())
    scenario=json.loads((run/'scenario.json').read_bytes())
    window=scenario['tradeWindowTicks']
    supply=scenario['economy']['enterpriseSupply']['continuous']
    assert summary['status']=='succeeded' and stats['tick']==summary['tick']
    assert stats['stateHash']==summary['stateHash']
    timeline=stats['industrial']['windows']
    assert timeline[0]['startTick']==0 and timeline[-1]['endTick']==stats['tick']
    all_time=readings(timeline)
    state=json.loads((run/'final-state.json').read_bytes())
    # Для сравнения достаточно идентификаторов и адресов вместо всего тела команд.
    commands={}
    fields=('kind','target','itemId','quantity','offerId','enabled')
    for row in records(run/'commands.jsonl'):
        c=row['command']
        commands[c['commandId']]=dict(actorId=c['actorId'],issuedAtTick=c['issuedAtTick'],
            commandId=c['commandId'],action={k:v for k,v in c['action'].items() if k in fields})
    legs,unresolved,dispatched,transit=events(run,stats['tick'],window,commands,state,stats['openCycles'])
    flags={'return100','repeat100','failed'}
    assert sum(v for k,v in legs['ticks'].items() if k not in flags)==all_time['ownerTravelTicks']
    assert sum(x['trips'] for x in legs['direct'].values())+legs['counts']['RouteCompleted']==all_time['trips']
    return dict(world=folder.name,seed=settings['seed'],economy=settings['economyProfileId'],
                speed=settings['movementSpeedMultiplier'],versions=sorted({x['kind'] for x in settings['controllers']}),
                batch=supply.get('maintenanceBatch',0),reuse=supply.get('reuseOutput',False),
                hash=summary['stateHash'],decisions=decisions(run,window,commands,state,unresolved,dispatched),
                fleet=fleet(stats),samples=sampled(stats,scenario,transit,state),metricsVersion=stats['metricsVersion'],
                windows=[all_time]+([readings(timeline[-2:])] if len(timeline)>2 else []),
                owner={k:v for k,v in stats['ownerHaul'].items() if isinstance(v,int)},**legs)


if __name__=='__main__':
    if not __debug__:
        raise RuntimeError('Для сверки необходимы проверки Python. Запустите без -O.')
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('world',type=Path,nargs='+')
    for folder in p.parse_args().world:
        print(json.dumps(collect(folder),ensure_ascii=False,separators=(',',':')),flush=True)

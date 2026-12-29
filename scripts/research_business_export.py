"""Срезы V13. Не отождествляем оценку намерения, оплату и физическую доставку."""
from collections import Counter, defaultdict

from research_business import BusinessAudit
from research_city_export import CityExport


class PortfolioExport:
    def __init__(self):
        self.audit = BusinessAudit()
        self.city = CityExport()
        self.tables = defaultdict(list)
        self.traces = defaultdict(list)
        self.readings = {}
        self.manual = Counter()

    def event(self, row, actor):
        kind = row.get('type', '')
        if kind=='StockTransferred' and actor:
            self.manual[(row['tick']-1)//1000,actor,row['entityId'],row['itemId']]+=row['quantity']
        if kind == 'PurchaseCollected':
            actor = (row.get('actorId') or {}).get('value')
        self.audit.event(row, actor)
        self.city.event(row, actor)
        if actor and kind in ('RouteConfigured','RouteDeparture','RouteStop','RouteCompleted',
                              'RouteLoaded','RouteUnloaded','RouteSold','RouteReview',
                              'RouteTurnedBack','RouteCancelled','RouteReturned','HaulClosed'):
            self.traces[actor, row['entityId']].append((row['tick'],kind,row.get('itemId'),
                row.get('quantity',0),row.get('reasonCode',''),row.get('amountMinor',0)))

    def decision(self, row):
        d = row['data']
        action, actor = d['action'], row['actor']
        base = dict(id=row['id'],actor=actor,tick=row['firstTick'],through=row['lastTick'],
                    observations=row['repeats'],action=action,status=d['status'],reason=d['reason'],
                    plant=d.get('plant'),item=d.get('item'))
        info = d.get('details') or {}
        self.city.decision(base,d)
        if d['category']=='investment' and d['status']=='focus':
            self.tables['business-plans'].append({**base,**info})
        if d['category']!='business':
            return
        if action in ('ShopReview','FollowUp','Capacity','PersonalTravel'):
            return
        if action=='OwnerValue':
            self.tables['owner-value'].append({**base,**info})
        elif action=='EntryTransport':
            self.tables['entry-transport'].append({**base,**info['plan'],
                **{k:info[k] for k in ('site','free','raw','revenue','own','batches')}})
        elif action=='DecisionReview':
            for rank,alt in enumerate(info['alternatives'],1):
                self.tables['decision-alternatives'].append({**base,'rank':rank,'selected':rank==1,
                    'availableMinor':info['cash'],'reserveMinor':info['reserve'],**alt})
        elif action in ('Distribution','PaidPickup','ShopReturn','EntryReview'):
            self.tables['efficiency-forecast'].append({**base,**info})
        elif action=='Tour':
            self.readings[actor, info['route'], info['tick'], info['phase']] = info
        elif action=='Assets':
            for mine in info['mines']:
                self.tables['extraction-machines'].append({**base,**mine})
            self.tables['business-capacity'].append({**base, **info,'plants':len(info['lines']),
                'everProduced':sum(x['batches']>0 for x in info['lines']),
                'assignedTrucks':info['trucks'],'deployed':sum(bool(m.get('deployed')) for m in info['mines'])})
        elif action=='Location':
            options = info.get('choices') or []
            self.tables['location-decisions'].append({**base,**{k:v for k,v in info.items() if k!='choices'},
                'selected':options[0]['plot'] if options else info.get('selected')})
            for rank, choice in enumerate(options,1):
                self.tables['location-alternatives'].append({**base,'rank':rank,**choice})
        elif action=='OwnerTime':
            self.tables['owner-time-budget'].append({**base,**info})
        elif action=='Bottleneck':
            self.tables['bottlenecks'].append({**base,**info})
        elif action in ('Sourcing','PickupCost'):
            self.tables['supply-alternatives'].append({**base,**info})
        else:
            self.tables['investment-comparison'].append({**base,**info})

    def output(self, table, diagnostic, config, state, fleet=None):
        self.city.output(table, diagnostic, config, state, fleet or {})
        sectors={r['actorId']:r['industryId'] for r in config.get('startingSpecializationRoster') or []}
        for name, items in self.audit.tables(sectors):
            self.tables[name]=items
        self.tables['automation-efficiency']=list(efficiency(diagnostic,self.manual,state))
        cycles={(r['actor'],r['route'],r['end']):r for r in diagnostic.get('routeCycles') or []}
        for (actor,route), trace in sorted(self.traces.items()):
            for summary, operations in tours(actor,route,trace,self.readings,cycles):
                self.tables['route-stops'].extend(operations)
                self.tables['combined-routes'].append(summary)
        for name in ('business-plans','location-decisions','location-alternatives','investment-comparison',
                     'owner-time-budget','business-capacity','bottlenecks','extraction-machines',
                     'route-stops','combined-routes','supply-alternatives','b2b-by-item','b2b-by-pair',
                     'import-substitution','automation-efficiency','owner-value','decision-alternatives',
                     'efficiency-forecast','entry-transport'):
            rows=self.tables[name]
            table(name,rows,None if rows else ['actor','tick'])


def efficiency(diag, manual, state):
    # Received — изменение остатков с поправкой на расход по рецепту.
    # Прямые операции обслуживания в нём теряются. Сравниваем два вида доставки.
    inputs={p['id']['value']:p['inputId']['value'] for p in state.get('enterprises',())}

    for w in (diag.get('industrial') or {}).get('windows') or []:
        for p in (w.get('production') or {}).values():
            for item, x in p.get('inputs',{}).items():
                storage=inputs.get(p['enterprise'])
                n=manual[(w['endTick']-1)//1000,p['actor'],storage,item] if storage is not None else None
                truck=x.get('delivered') if w['startTick']>=(diag.get('legacyThrough') or 0) else None
                share=round(100*truck/(truck+n),3) if n is not None and truck is not None and truck+n else None
                yield dict(start=w['startTick'],end=w['endTick'],actor=p['actor'],plant=p['enterprise'],
                           item=item,**x,manualUnits=n,automaticPercent=share)


def tours(actor,route,trace,readings,cycles):
    """Идентификатор маршрута может использоваться повторно. Граница рейса — фактический выезд."""
    operations=[]
    vehicle=cycle=first=departed=arrived=capacity=fill=origin=None
    stop=1
    before=Counter()
    for tick, kind, item, qty, why, amount in trace+[(trace[-1][0],'Open',None,0,'',0)]:
        def reading(phase):
            return readings.get((actor,route,tick,phase),{})
        if kind=='RouteDeparture':
            r=reading('Departure')
            vehicle=int(why) if str(why).isdigit() else vehicle
            departed=tick
            arrived=None
            if first is None:
                first=tick
                cycle=r.get('cycle')
                origin=r.get('odometer')
                before=Counter(pay=r.get('payMinor',0),road=r.get('roadUnits',0))
            capacity=amount
            fill=qty*100/amount if amount else None
        if kind=='RouteStop':
            stop=qty+1
            departed=arrived=None
            continue
        if kind in ('RouteLoaded','RouteUnloaded','RouteSold','RouteReturned') and first is not None:
            arrival=readings.get((actor,route,departed,'Departure'),{})
            if arrived is None and departed is not None:
                # Только реальный переход к обработке. При немедленной операции прибытие совпадает с ней.
                arrived=next((t for t in range(departed,tick+1) if (actor,route,t,'Arrival') in readings),
                             tick if arrival else None)
            operations.append(dict(actor=actor,route=route,vehicle=vehicle,cycle=cycle,start=first,
                stop=stop,depart=departed,arrival=arrived,tick=tick,operation=kind,
                store=int(why) if str(why).isdigit() else arrival.get('store'),detail=why,
                item=item,units=qty,departureVolume=arrival.get('occupied'),capacity=capacity,fillPct=fill))
        if kind not in ('RouteCompleted','RouteConfigured','RouteReview','RouteCancelled','Open','HaulClosed'):
            continue
        if first is not None:
            end=reading('End') or reading('Returned') or reading(why)
            distance=end.get('odometer')
            facts=cycles.get((actor,route,tick),{})
            sources=defaultdict(Counter)
            delivered=defaultdict(Counter)
            for x in operations:
                if x['units']<=0 or x['store'] is None:
                    continue
                if x['operation']=='RouteLoaded':
                    sources[x['item']][x['store']]+=x['units']
                elif x['operation']=='RouteUnloaded':
                    delivered[x['item']][x['store']]+=x['units']
            matched=[k for k,m in sources.items() if len(m)>1 and len(delivered[k])==1 and
                     sum(m.values())==sum(delivered[k].values())]
            complete=kind=='RouteCompleted'
            if complete or operations or kind!='Open':
                summary=dict(actor=actor,route=route,vehicle=vehicle,cycle=cycle,start=first,end=tick,
                    status='Reconfigured' if kind=='RouteConfigured' else kind,reason=why if kind=='RouteReview' else '',
                    duration=tick-first+1 if kind!='Open' else None,stops=len({o['stop'] for o in operations}),
                    sources=dict(sources),receivers=dict(delivered),sameItem=matched if complete else [],
                    peakDeparturePct=max((o['fillPct'] for o in operations if o['fillPct'] is not None),default=None),
                    distance800=distance-origin if distance is not None and origin is not None else None,
                    driverMinor=end['payMinor']-before['pay'] if end else facts.get('wages'),
                    roadUnits=end['roadUnits']-before['road'] if end else None,
                    roadAccruedMinor=(end['roadUnits']-before['road'])/80000000000 if end else None)
                yield summary,operations
        operations=[]
        first=departed=arrived=None
        stop=1
        if kind=='RouteConfigured':
            vehicle=qty

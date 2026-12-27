"""Сводки по городу. Используют уже прочитанные события, окна и дневник."""
from collections import Counter, defaultdict


class CityExport:
    def __init__(self):
        self.by_shop = defaultdict(list)
        self.operations = defaultdict(Counter)
        self.carts = defaultdict(Counter)
        self.itineraries = {}
        self.sales = Counter()
        self.evaluations = {}
        self.upgrades = Counter()
        self.refusals = defaultdict(Counter)
        self.decisions = defaultdict(list)

    def event(self, row, actor):
        kind = row.get('type')
        if kind in ('ShelfChanged','BuildingUpgraded','BuildingConstructed'):
            self.by_shop[row['entityId']].append(row)
        elif kind=='ShelfSale':
            self.sales[actor,row['itemId']] += row['quantity']
        elif kind in ('VehicleBoarded','VehicleAssigned','VehicleLeft'):
            self.operations[row['entityId']][kind] += 1
        elif kind=='RouteDeparture':
            vehicle=int(row['reasonCode'])
            self.itineraries[row['entityId']]=vehicle
            self.operations[vehicle][kind]+=1
        elif kind=='RouteCompleted' and row['entityId'] in self.itineraries:
            self.operations[self.itineraries[row['entityId']]][kind]+=1
        elif kind in ('HandcartPurchased','HandcartAttached','HandcartParked'):
            self.carts[actor][kind] += 1

    def decision(self, base, data):
        a, item, action = base['actor'], base['item'], base['action']
        if action in ('Trial','StockShelf','Relist','ShopReview','StockAhead') and item:
            old = self.evaluations.get((a,item))
            if not old or old['through']<=base['through']:
                self.evaluations[a,item] = base
        if action=='UpgradeShop' and base['status']=='selected':
            self.upgrades[a] += base['observations']
        if action=='ShopReview' and base['status']=='declined':
            self.refusals[a][base['reason']] += base['observations']
        names = dict(ShopReview='retail-opportunities', Capacity='duplicate-capacity',
                     FollowUp='investment-followup',PersonalTravel='transport-decisions',
                     UpgradeShop='shop-upgrades', Relist='retail-opportunities')
        if name:=names.get(action):
            self.decisions[name].append({**base,**(data.get('details') or {})})

    def shop(self, shop, rules, end, result):
        sid, actor, level = shop['shop'],shop['actor'],shop['level']
        events = self.by_shop[sid]
        left = next((e['tick'] for e in events if e['type']=='BuildingConstructed'),0)
        upgrades = sum(e['type']=='BuildingUpgraded' for e in events)
        current = max(1,level-upgrades)
        def slots(l):
            return (5 if l==4 else l)+int(rules.get('extraShelf',False))
        used = possible = changes = 0
        base = dict(actor=actor,shop=sid)
        listed, history, removed = {},set(),set()
        last = None
        for e in events:
            tick = e['tick']
            used += len(listed)*(tick-left)
            possible += slots(current)*(tick-left)
            left=tick
            if e['type']=='BuildingUpgraded':
                current=int(e['reasonCode'])
                result['shop-upgrades'].append({**base,'tick':tick,'action':'BuildingUpgraded',
                                                'status':'completed','level':current})
            if e['type']!='ShelfChanged':
                continue
            item,price = e['itemId'],e['amountMinor']
            if e['reasonCode']=='Open':
                action = 'Reprice' if item in listed else 'List'
                if action=='List' and last:
                    result['shelf-rotation'].append({**base,'withdrawTick':last[0],'withdrawn':last[1],
                        'tick':tick,'listed':item,'different':item!=last[1]})
                    changes+=int(item!=last[1])
                    last=None
                listed[item]=price
                history.add(item)
            elif price==0 or rules.get('flexibleRotation'):
                action='Withdraw'
                if item in listed:
                    last=(tick,item)
                    removed.add(item)
                    del listed[item]
            else:
                action='Pause'
                listed[item]=price
            result['shelf-history'].append({**base,'tick':tick,'item':item,'action':action,
                         'priceMinor':price,'used':len(listed),'slots':slots(current)})
        used+=len(listed)*(end-left)
        possible+=slots(current)*(end-left)
        result['shelf-utilization'].append({**base,'slotTicks':possible,'occupiedTicks':used,
                       'sharePct':round(100*used/possible,3) if possible else None})
        row = dict(**base,level=level,slots=slots(level),occupied=len(shop['shelves']),
                   active=sum(s['shelf']['open'] for s in shop['shelves']),products=sorted(history),
                   withdrawn=sorted(removed),rotations=changes,upgrades=upgrades)
        result['shop-levels'].append(row)
        return row

    def output(self, table, diagnostic, config, state, fleet):
        rules=(config.get('cityPolicy') or {}).get('development') or {}
        result=self.decisions
        shops=defaultdict(list)
        offers=set()
        for shop in diagnostic.get('shops') or ():
            shops[shop['actor']].append(self.shop(shop,rules,diagnostic['tick'],result))
            offers.update((shop['actor'],s['shelf']['item']) for s in shop['shelves'] if s['shelf']['open'])
        stores={i['id']['value']:i for i in state.get('inventories',())}
        for b in state.get('buildings',()):
            key='inputId' if b['kind'] in ('Shop','Warehouse') else 'outputId'
            inv=(b.get(key) or {}).get('value')
            a=b['ownerId']['value']
            for slot in stores.get(inv,{}).get('stock',()):
                item=slot['itemId']
                signal=self.evaluations.get((a,item),{})
                result['unsold-stock'].append(dict(actor=a,building=b['id']['value'],kind=b['kind'],
                    storage=inv,item=item,quantity=slot['quantity'],reserved=slot['reserved'],
                    available=slot['quantity']-slot['reserved'],listed=(a,item) in offers,
                    soldFromShelves=self.sales[a,item],lastReview=signal.get('through'),
                    action=signal.get('action'),reason=signal.get('reason','Unknown'),status=signal.get('status')))
        totals=defaultdict(Counter)
        for w in (diagnostic.get('industrial') or {}).get('windows') or ():
            for key,x in w.get('actors',{}).items():
                a=int(key)
                times={k:v for k,v in x.items() if k.startswith('owner') and k.endswith('Ticks')}
                totals[a].update(times)
                totals[a].update(x.get('travelModes') or {})
                totals[a].update({k:x[k] for k in ('cartLoads','cartUnits') if k in x})
                result['owner-mobility'].append(dict(actor=a,start=w['startTick'],end=w['endTick'],**times,
                    modes=x.get('travelModes'),goals=x.get('travelGoals'),loads=x.get('cartLoads'),cargo=x.get('cartUnits')))
        cars=defaultdict(Counter)
        for v in fleet.get('vehicles',()):
            a,vid=v['owner']['value'],v['id']
            activity=(diagnostic.get('vehicles') or {}).get(str(vid))
            if activity is None:  # Промысловая машина учитывается отдельно.
                continue
            ops=self.operations[vid]
            idle=activity.get('idle') or {}
            causes=idle.get('byReason') or {}
            cars[a].update(vehicles=1,boarded=int(ops['VehicleBoarded']>0),
                           automatic=int(activity['automaticTrips']>0 or ops['RouteDeparture']>0),idleNow=int(idle.get('current',0)>0))
            result['vehicle-usage'].append(dict(actor=a,vehicle=vid,model=v['modelId'],
                boarding=ops['VehicleBoarded'],assignments=ops['VehicleAssigned'],
                departures=ops['RouteDeparture'],completedItineraries=ops['RouteCompleted'],
                automaticTrips=activity['automaticTrips'],handling=activity['handlingTicks'],
                idleTicks=sum(causes.values()),currentIdle=idle.get('current'),reasons=causes))
        for a in sorted(set(shops)|set(totals)|set(cars)|set(self.carts)):
            log=totals[a]
            cart=self.carts[a]
            has=bool(rules.get('startingCart') or cart['HandcartPurchased'] or
                     (diagnostic.get('cartTicks') or {}).get(str(a)))
            result['handcart-usage'].append(dict(actor=a,hasCart=has,purchases=cart['HandcartPurchased'],
                parked=cart['HandcartParked'],attached=cart['HandcartAttached'],
                movedTicks=(diagnostic.get('cartTicks') or {}).get(str(a),0),loadedTicks=log['CartLoaded'],
                emptyTicks=log['CartEmpty'],loadedLegs=log['cartLoads'],unitsAtDeparture=log['cartUnits']))
            result['owner-business-summary'].append(dict(actor=a,shops=len(shops[a]),
                levels=[s['level'] for s in shops[a]],slots=sum(s['slots'] for s in shops[a]),
                occupied=sum(s['occupied'] for s in shops[a]),rotations=sum(s['rotations'] for s in shops[a]),
                attempts=self.upgrades[a],upgrades=sum(s['upgrades'] for s in shops[a]),refusals=self.refusals[a],
                hasCart=has,vehicles=cars[a]['vehicles'],everBoarded=cars[a]['boarded'],
                everAutomatic=cars[a]['automatic'],idleNow=cars[a]['idleNow'],**log))
        for name in ('shop-levels','shop-upgrades','shelf-history','shelf-rotation','shelf-utilization',
                     'unsold-stock','retail-opportunities','handcart-usage','owner-mobility','vehicle-usage',
                     'duplicate-capacity','investment-followup','owner-business-summary','transport-decisions'):
            table(name,result[name],None if result[name] else ['actor','tick'])

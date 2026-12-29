"""Хронология по предметным событиям. Счётчики времени берутся из окон Runner."""
from collections import defaultdict, Counter

from research_city_report import ident


class Automation:
    def __init__(self, state, scenario):
        self.input = {ident(e['inputId']) for e in state.get('enterprises',[]) if 'inputId' in e}
        self.shelves = {ident(e['inputId']) for e in state.get('buildings',[]) if 'inputId' in e and
                        e.get('typeId') in {t.get('id') for t in scenario.get('buildingTypes',[]) if t.get('kind')=='Shop'}}
        self.volume = {i['id']:i['unitVolume'] for i in scenario.get('items',[]) if 'unitVolume' in i}
        self.people = defaultdict(dict)
        self.vehicles = defaultdict(Counter)
        self.equipment = set()
        self.routes = {}
        self.lines = set()
        self.inbound = set()
        self.cycles = Counter()
        self.delivered = set()
        self.recurring = set()

    def observe(self, event, actor):
        if not actor:
            return
        tick, kind, entity = event['tick'], event['type'], event.get('entityId')
        person = self.people[actor]
        qty = event.get('quantity',0)
        if kind in ('ProductionBatchStarted','HandcartPurchased','EquipmentPurchased','RecurringRoute','RouteCompleted'):
            person.setdefault(kind,tick)
        if kind=='EquipmentPurchased':
            self.equipment.add(entity)
        if kind=='VehiclePurchased' and entity not in self.equipment:
            person.setdefault('truck',tick)
        if kind=='VehicleAssigned':
            self.lines.add(qty)
        if kind=='EmploymentChanged' and entity in self.lines and qty>0:
            person.setdefault('driver',tick)
        if kind=='RouteConfigured':
            # При редактировании Core может оставить тот же идентификатор.
            self.recurring.discard(entity)
            self.cycles.pop(entity,None)
            self.delivered.discard(entity)
            self.routes[entity]=qty
            self.vehicles[qty]['configurations']+=1
        if kind=='RecurringRoute':
            self.recurring.add(entity)
            self.vehicles[qty]['recurring']+=1
        if kind=='UrgentDispatch' and entity in self.routes:
            self.vehicles[self.routes[entity]]['urgentTrips']+=1
        if kind in ('RouteUnloaded','StockTransferred'):
            dest=event.get('reasonCode') if kind=='RouteUnloaded' else entity
            if not str(dest).isdigit():
                return
            dest=int(dest)
            if dest not in self.input and dest not in self.shelves:
                return
            unit=self.volume.get(event.get('itemId'))
            if not unit:
                return
            auto=kind=='RouteUnloaded'
            field=('auto' if auto else 'manual')+('Supply' if dest in self.input else 'Shelf')
            person[field]=person.get(field,0)+qty*unit
            if auto and dest in self.input and qty>0:
                self.delivered.add(entity)
        if kind=='RouteCompleted' and entity in self.recurring and entity in self.delivered:
            self.delivered.remove(entity)
            self.cycles[entity]+=1
            if self.cycles[entity]>=3:
                person.setdefault('steady',tick)
        if kind=='ProductionCompleted':
            period='after' if 'RecurringRoute' in person else 'before'
            person[period+'Output']=person.get(period+'Output',0)+qty

    def summary(self, diag, history, people):
        if not history:
            return {}
        windows=(diag.get('industrial') or {}).get('windows') or []
        actors=[]
        for item in people:
            actor=item['actor']
            p=dict(actor=actor,**self.people[actor])
            sales=history['sales'].get(actor)
            if sales:
                p['firstSale']=sales.get('firstSale')
            rows=[w['actors'][str(actor)] for w in windows if type(w)==dict and str(actor) in (w.get('actors') or {})]
            for k in ('ownerHarvestTicks','ownerDrivingTicks','ownerHandlingTicks','ownerTravelTicks','ownerLoadedTicks',
                      'starvedTicks','advancedTicks','lineTicks','outputUnits','productSalesMinor','starvedWithStock','starvedNoTruck'):
                if rows and all(k in r for r in rows):
                    p[k]=sum(r[k] for r in rows)
            if 'ownerTravelTicks' in p and 'ownerLoadedTicks' in p:
                p['ownerEmptyTicks']=p['ownerTravelTicks']-p['ownerLoadedTicks']
            for side in ('Supply','Shelf'):
                auto=p.get('auto'+side,0)
                all_units=auto+p.get('manual'+side,0)
                if all_units:
                    p['auto'+side+'Share']=auto/all_units
            actors.append(p)
        trucks=[]
        grouped=defaultdict(list)
        for row in diag.get('transport') or []:
            grouped[row['vehicle']].append(row)
        for truck,rows in grouped.items():
            r=dict(vehicle=truck,actor=rows[0]['actor'],**self.vehicles[truck])
            for k in ('distance','empty','work','potential','cycles','payroll','delivered','awaitingStock','awaitingSpace',
                      'driverShortage','manualTicks','autoTicks','queue','wait','below20','legs','emptyCapacityDistance'):
                if all(k in w for w in rows):
                    r[k]=sum(w[k] for w in rows)
            if any(w.get('cargo') for w in rows):
                for key in ('units','delivered118','work118','unknown'):
                    r[key]=sum((w.get('cargo') or {}).get(key,0) for w in rows)
                if r['delivered118'] and not r['unknown']:
                    r['cyclesPer1000Volume118']=r['cycles']*1000/r['delivered118']
                    r['payrollMinorPer1000Volume118']=r['payroll']*1000/r['delivered118']
            if r.get('distance'):
                r['emptyShare']=r['empty']/r['distance']
            if r.get('potential'):
                r['allDistanceShare']=r['work']/r['potential']
            if 'routeCycles' in diag and not diag.get('legacyThrough') and not any(
                    c.get('partial') and c['vehicle']==truck for c in diag['routeCycles']):
                r['productiveCycles']=sum(c['vehicle']==truck and c['status']=='completed' and c['delivered']>0
                                          for c in diag['routeCycles'])
            if 'emptyCapacityDistance' in r and r['potential']>r['emptyCapacityDistance']:
                r['loadedShare']=r['work']/(r['potential']-r['emptyCapacityDistance'])
            trucks.append(r)
        return dict(actors=actors,trucks=trucks)

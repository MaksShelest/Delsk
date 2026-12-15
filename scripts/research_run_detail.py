"""Данные одной попытки для Markdown и analysis.json. Только зафиксированные файлы снимка."""
from collections import Counter

from research_city_report import ident
from research_health import matching_diagnostics, simulation_health

SALES = {'CapitalSettlement', 'PickupPayment', 'DeliveryPayment', 'ProvincialOutputPurchase'}


def event_totals(s):
    """Один проход журнала на всех участников. Водителя определяем на момент прибытия."""
    events = Counter()
    production, carts, purchased, drivers, assets = {}, {}, {}, {}, {}
    manual, harvest = Counter(), Counter()
    source = 'events.jsonl' if s.prefix+'events.jsonl' in s.files else 'live-events.jsonl'
    for row in s.rows(source):
        kind = row.get('type')
        events[kind] += 1
        actor, entity = ident(row.get('actorId')), row.get('entityId')
        if kind == 'ProductionCompleted' and actor is not None:
            value = production.setdefault(actor, dict(batches=0, output=Counter()))
            value['batches'] += 1
            value['output'][row['itemId']] += row['quantity']
            value['lastProductionTick'] = row['tick']
        elif kind == 'HandcartPurchased':
            carts[actor] = row['tick']
        elif kind in ('PlotPurchased', 'ParcelPurchased', 'BuildingConstructed', 'LogisticsPurchased'):
            assets.setdefault(actor, Counter())[kind] += 1
        elif kind in ('EquipmentPurchased', 'VehiclePurchased'):
            purchased[entity] = row['tick']
        elif kind == 'VehicleBoarded':
            drivers[actor] = entity
        elif kind == 'VehicleLeft':
            drivers.pop(actor, None)
        elif kind == 'MovementArrived' and actor in drivers:
            manual[drivers[actor]] += 1
        elif kind == 'PersonalEquipmentHarvestCompleted':
            harvest[entity] += 1
    if source != 'events.jsonl' or s.prefix+source in s.notes:
        return events, None
    return events, dict(production=production, carts=carts, purchased=purchased, manual=manual, assets=assets, harvest=harvest)


def accounts(s, persons):
    """Сбыт — только зачисления продавцу. Эскроу и поддержка остаются в общих денежных потоках."""
    if s.prefix+'ledger.jsonl' not in s.files:
        return {}
    result = {ident(person['accountId']): dict(incoming=Counter(), outgoing=Counter(), paidSalesMinor=0)
              for person in persons}
    for row in s.rows('ledger.jsonl'):
        code = row['reason'].partition(':')[0]
        amount = row['amountMinor']
        if (payer := result.get(ident(row['debitAccount']))) is not None:
            payer['outgoing'][code] += amount
        if (payee := result.get(ident(row['creditAccount']))) is not None:
            payee['incoming'][code] += amount
            if amount > 0 and code in SALES:
                payee['paidSalesMinor'] += amount
                payee['lastSaleTick'] = row['tick']
    return result if s.prefix+'ledger.jsonl' not in s.notes else {}


def machinery(state, fleet, diag, history):
    # Один и тот же ID добывающей машины может присутствовать в Equipment и Fleet.
    vehicles = {v['id']: v for v in fleet.get('vehicles', [])}
    purchases = {v['vehicleId']: v for v in fleet.get('purchases', [])}
    equipment = {ident(e['id']): e for e in state.get('equipment', [])}
    inventories = {ident(i['id']): i for i in state.get('inventories', [])}
    units = {u['id']: u for u in diag.get('units', []) if u['kind'] == 'equipment'}
    movement = {m['id']: m for m in (diag.get('movement') or {}).get('objects', []) if m['kind'] == 'Vehicle'}
    result = []
    for key in sorted(vehicles.keys() | equipment.keys()):
        v, machine = vehicles.get(key, {}), equipment.get(key, {})
        cargo = inventories.get(ident(v.get('cargoInventory') or machine.get('storageId')), {})
        unit = units.get(key, {})
        usage = diag.get('vehicles', {}).get(str(key), {})
        idle = (unit or usage).get('idle') or {}
        motion = movement.get(key)
        bought = purchases.get(key, {}).get('tick')
        if bought is None and history:
            bought = history['purchased'].get(key)
        result.append(dict(
            id=key, owner=ident(v.get('owner') or machine.get('ownerId')),
            kind='equipment' if machine else 'vehicle', model=v.get('modelId') or machine.get('typeId'),
            acquiredTick=bought, driver=v.get('driver'), automaticTrips=usage.get('automaticTrips'),
            manualArrivals=history['manual'][key] if history else None,
            completedCycles=machine.get('completedCycles'), extractionTicks=unit.get('advancedTicks'),
            personalHarvests=history['harvest'][key] if history and machine else None,
            personalTicks=unit.get('personalTicks'), handlingTicks=usage.get('handlingTicks'),
            movement=motion, idleTicksByReason=idle.get('byReason'), currentIdleTicks=idle.get('current'),
            occupiedVolume=cargo.get('occupiedVolume'), capacity=cargo.get('capacity')))
    return result


def detail(s, actors, agents, settings, first_sample, at, state):
    if state and state.get('tick') != s.tick:
        s.record(s.prefix+'final-state.json', 'тик состояния не совпадает с границей снимка', ValueError())
        state = {}
    raw = s.read('economy-diagnostics.json')
    diag = matching_diagnostics(s.summary, raw)
    if raw and not diag:
        s.record(s.prefix+'economy-diagnostics.json', 'нет совпадения версии, тика или хеша итогового мира', ValueError())
    health = simulation_health(s.summary, diag, s.progress, status=s.status,
                               roads=None if diag.get('movement') else s.read('roads.json'))
    events, history = event_totals(s)
    scenario = s.read('scenario.json')
    roster = settings.get('startingSpecializationRoster') or scenario.get('startingSpecializationRoster') or []
    specialties = {row['actorId']: row['industryId'] for row in roster}
    opening = {row['id']: row['cashMinor'] for row in scenario.get('participants', [])}
    if first_sample.get('tick') == 0:
        for actor in first_sample.get('participants', []):
            opening.setdefault(actor['actor'], actor.get('cashMinor'))
    persons = {ident(person['id']): person for person in state.get('participants', [])}
    money = accounts(s, persons.values())
    balances = {ident(row['id']): row for row in state.get('accounts', [])}
    vehicles = machinery(state, s.read('fleet.json'), diag, history)
    pedestrian = {m['id']: m for m in (diag.get('movement') or {}).get('objects', []) if m['kind'] == 'Pedestrian'}
    drivers = {v['driver']: v for v in vehicles if v.get('driver')}
    people = []
    samples = {a['actor']: a for a in actors}
    for actor in sorted(samples.keys() | persons.keys()):
        sample = samples.get(actor, {})
        person = persons.get(actor, {})
        account = ident(person.get('accountId'))
        cash = balances.get(account, {})
        finance = money.get(account)
        if finance and actor in opening and opening[actor] is not None:
            discrepancy = cash['balanceMinor'] - opening[actor] - sum(finance['incoming'].values()) + sum(finance['outgoing'].values())
            finance['discrepancyMinor'] = discrepancy
            if discrepancy:
                health['limits'].append(f'Участник №{actor} · начальные и конечные деньги не согласуются с проводками.')
        agent = agents.get(str(actor), {})
        factories = [u for u in diag.get('units', []) if u['actor'] == actor and u['kind'] == 'workshop']
        levels = [e['level'] for e in state.get('enterprises', []) if ident(e['ownerId']) == actor]
        pauses = Counter()
        for unit in factories:
            reasons = (unit.get('idle') or {}).get('byReason')
            if reasons is None:
                reasons = {k: v for k, v in unit['ticksByReason'].items() if k != 'Working'}
            pauses.update(reasons)
        own = [v for v in vehicles if v['owner'] == actor]
        personal = drivers.get(actor)
        task = sample.get('goal') or agent.get('goal') or None
        output = history['production'].get(actor, dict(batches=0, output={})) if history else None
        people.append(dict(
            actor=actor, specialization=specialties.get(actor), openingMinor=opening.get(actor),
            closingMinor=cash.get('balanceMinor', sample.get('cashMinor')), availableMinor=cash.get('availableMinor'),
            capitalMinor=sample.get('capitalMinor'), finance=finance, production=output,
            acquired=history['assets'].get(actor, {}) if history else None,
            buildings=Counter(row['typeId'] for row in state.get('buildings', []) if ident(row['ownerId']) == actor) if state else None,
            plots=sum(ident(row.get('ownerId')) == actor for row in state['plots']) if 'plots' in state else None,
            handcartTick=history['carts'].get(actor) if history else None,
            cartTicks=diag['cartTicks'].get(str(actor), 0) if 'cartTicks' in diag else None,
            vehicles=[v['id'] for v in own] if state else None, goal=task,
            movement=personal['movement'] if personal else pedestrian.get(actor),
            destination=person.get('destination'), level=max(levels, default=sample.get('maximumProductionLevel')) or None,
            industrialXp=sample.get('industrialXp'), workshopTicks=sum(sum(u['ticksByReason'].values()) for u in factories) if factories else None,
            workingTicks=sum(u['advancedTicks'] for u in factories) if factories else None, idleTicksByReason=pauses if factories else None,
            expansion=[r['quote'] for r in diag.get('expansionQuotes', []) if r['actor'] == actor]))
    if (s.availability()['dataState'] != 'saved' or health['limits']) and health['quality'] == 'complete':
        health.update(quality='limited', title='Есть технические ограничения')
        if not health['limits']:
            health['limits'].append('Часть первичных данных недоступна.')
    return dict(version=1, tick=s.tick, sampleTick=at, health=health, participants=people, vehicles=vehicles,
                measurementStart=diag.get('startingTick'), motionStart=diag.get('motionStart')), events

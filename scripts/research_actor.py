"""Аналитика по сохранённым данным Core. Все деньги выражены в minor."""
import csv
import gzip
import json
import argparse
from collections import defaultdict, deque
from pathlib import Path

from research_city_report import ident, load_json, stream_jsonl
from full_economy_metrics import CAPEX_REASONS, FINANCIAL_REASONS, OPERATING_REASONS, REVENUE_REASONS

EVENT_TYPES = {'ResidentPurchase','DurablePurchase', 'MunicipalFood', 'CapitalSaleSettled', 'DeliveryReceived', 'TransferCompleted', 'VehiclePurchased',
               'BuildingConstructed', 'BuildingUpgraded', 'BuildingDemolished', 'ProductionCompleted',
               'WorkshopBatchCompleted', 'WorkerHired', 'WorkerReleased', 'NegotiationAccepted',
               'NegotiationCountered', 'ServiceCompleted'}


def artifact(folder, name):
    path = folder / name
    return load_json(path) if not path.is_symlink() else None


def category(reason, incoming):
    base = reason.partition(':')[0]
    if base in FINANCIAL_REASONS or any(term in base for term in ('Funding','Escrow','Refund')):
        return 'escrow'
    if base.startswith('Provincial') and base != 'ProvincialOutputPurchase':
        return 'publicSupport'
    if base in REVENUE_REASONS or base in ('ServicePayment','PickupFine','DeliveryFine'):
        return 'receipts' if incoming else 'operating'
    if base in CAPEX_REASONS:
        return 'investment'
    if base in OPERATING_REASONS or base.endswith('Wages') or base=='ImportPurchase':
        return 'operating'
    return 'other'


def export_lines(folder, name):
    path = folder / name
    compressed = path.with_suffix(path.suffix + '.gz')
    if name != 'decisions.dag.zip' and path.is_file() and not path.is_symlink():
        yield from stream_jsonl(path)
    elif name in ('decisions.dag.zip','decisions.jsonl') and (folder/'decisions.dag.zip').is_file():
        from research_decision_archive import Archive, NAME
        with Archive(folder/NAME) as archive:
            for i in archive.find():
                yield json.loads(archive.line(i,observation=False))
    elif compressed.is_file() and not compressed.is_symlink():
        with gzip.open(compressed, 'rt', encoding='utf-8') as stream:
            for line in stream:
                try:
                    yield json.loads(line)
                except json.JSONDecodeError:
                    yield {'_invalid': True}


def finance(folder, account, opening, accounts, purchases):
    file = folder/'ledger.jsonl'
    if not file.is_file() or file.is_symlink():
        return None
    account_id = ident(account['id'])
    groups = defaultdict(lambda: {'incomingMinor': 0, 'outgoingMinor': 0, 'count': 0})
    reasons = defaultdict(lambda: {'incomingMinor': 0, 'outgoingMinor': 0, 'count': 0})
    recent = deque(maxlen=32)
    vehicle_proofs = defaultdict(list)
    vehicle_keys = {(item['tick'], item['priceMinor']) for item in purchases}
    for ordinal, row in enumerate(export_lines(folder, 'ledger.jsonl'), 1):
        if row.get('_invalid'):
            raise ValueError(f'Некорректная проводка в ledger.jsonl, строка {ordinal}')
        debit, credit = ident(row['debitAccount']), ident(row['creditAccount'])
        if account_id not in (debit, credit):
            continue
        incoming, amount, reason = account_id == credit, row['amountMinor'], row['reason']
        tag = category(reason, incoming)
        direction = 'incomingMinor' if incoming else 'outgoingMinor'
        for value in (groups[tag], reasons[reason]):
            value[direction] += amount
            value['count'] += 1
        other = debit if incoming else credit
        entry = dict(row, ordinal=ordinal, incoming=incoming, category=tag,
                     counterparty=other, counterpartyKind=accounts.get(other, {}).get('kind'))
        recent.append(entry)
        key = (row['tick'], amount)
        if not incoming and reason == 'VehiclePurchase' and key in vehicle_keys:
            vehicle_proofs[key].append(entry)
    paid_in = sum(value['incomingMinor'] for value in groups.values())
    paid_out = sum(value['outgoingMinor'] for value in groups.values())
    closing = account['balanceMinor']
    return dict(openingMinor=opening, incomingMinor=paid_in, outgoingMinor=paid_out, closingMinor=closing,
                discrepancyMinor=None if opening is None else closing-opening-paid_in+paid_out,
                categories=dict(groups), reasons=dict(reasons), recent=list(reversed(recent)),
                vehicles=[dict(item, entries=vehicle_proofs[(item['tick'], item['priceMinor'])]) for item in purchases])


def strategy(folder, actor):
    goals, latest, work = defaultdict(int), deque(maxlen=20), {'ticks': 0, 'busy': 0}
    path=folder/'agents.csv'
    if path.is_file() and not path.is_symlink():
        with path.open(encoding='utf-8',newline='') as stream:
            for row in csv.DictReader(stream):
                if int(row['actor_id'])!=actor:
                    continue
                work['ticks']+=1
                work['busy']+=int(row['busy']=='True')
                goals[row['goal']]+=1
    for row in export_lines(folder,'candidate-trace.jsonl'):
        if row.get('actor')==actor and row.get('stage')=='ControllerTurn':
            latest.append(row)
    model=artifact(folder,'model-study.json') or {}
    model_actor=next((x for x in model.get('actors',[]) if x['actorId']==actor),None)
    return dict(goalTicks=dict(goals), activity=work, recent=list(reversed(latest)),
                trace=artifact(folder,'candidate-trace-index.json'), model=model_actor, provider=model.get('provider'))


def labor_history(folder, actor):
    path=folder/'labor.csv'
    if not path.is_file() or path.is_symlink():
        return None
    result={}
    previous={}
    with path.open(encoding='utf-8',newline='') as stream:
        for row in csv.DictReader(stream):
            if int(row['owner_id'])!=actor:
                continue
            group=int(row['group_id'])
            tick,staff=int(row['tick']),int(row['headcount'])
            stats=result.setdefault(group,dict(group=group,firstTick=tick,lastTick=tick,added=0,released=0,
                                               staffedTicks=0,capacityTicks=0,reasons=defaultdict(int)))
            if group in previous and previous[group][0]==tick-1:
                difference=staff-previous[group][1]
                stats['added']+=max(0,difference)
                stats['released']+=max(0,-difference)
            stats['staffedTicks']+=staff
            stats['capacityTicks']+=int(row['capacity'])
            stats['reasons'][row['reason']]+=1
            stats['lastTick']=tick
            previous[group]=(tick,staff)
    return list(result.values())


def transport(folder, actor, state):
    services=artifact(folder,'services.json') or {}
    roads=artifact(folder,'roads.json') or {}
    orders=[o for o in services.get('orders',[]) if actor in (ident(o['customer']),ident(o['carrier']))]
    latest=orders[-20:]
    payments=defaultdict(int)
    if latest:
        order_keys={f"ServicePayment:{order['id']}" for order in latest}
        for row in export_lines(folder,'ledger.jsonl'):
            if row.get('reason') in order_keys:
                payments[row['reason']]+=row['amountMinor']
    has_roads=bool(roads)
    contributions=[work for cell in roads.get('cells',[]) for work in cell.get('contributions',[])
                   if ident(work['builder'])==actor]
    groups=defaultdict(lambda: {'quantity':0,'paidMinor':0,'settlements':0})
    for row in state.get('deliveryContracts',[]) + state.get('marketAllocations',[]):
        seller=ident(row.get('supplier',row.get('seller')))
        buyer=ident(row.get('buyer'))
        if actor not in (seller,buyer) or row.get('paidMinor',0)<=0:
            continue
        key=(seller,buyer,row['itemId'])
        group=groups[key]
        group['quantity']+=row.get('deliveredQuantity',row.get('collectedQuantity',0))
        group['paidMinor']+=row['paidMinor']
        group['settlements']+=1
    return dict(services=[dict(order,paidMinor=payments[f"ServicePayment:{order['id']}"]) for order in latest],
                serviceCount=len(orders), roadWork=contributions if has_roads else None,
                payments=[dict(seller=seller,buyer=buyer,item=item,**amount) for (seller,buyer,item),amount in groups.items()],
                systems=[system for system in state.get('logistics',[]) if ident(system.get('owner'))==actor or ident(system.get('ownerId'))==actor])


def final_actor(folder, actor):
    folder = Path(folder)
    state, summary = artifact(folder,'final-state.json'), artifact(folder,'summary.json')
    if not state or not summary:
        return {'available': False, 'reason': 'Итоговое состояние ещё не выгружено.'}
    people = state['participants']
    person = next((p for p in people if ident(p['id']) == actor), None)
    if person is None:
        raise ValueError('Участника нет в этой попытке')
    accounts = {ident(a['id']): a for a in state['accounts']}
    account = accounts[ident(person['accountId'])]
    owned = lambda items, key='ownerId': [row for row in items if ident(row.get(key)) == actor]
    diagnostic = artifact(folder,'economy-diagnostics.json') or {}
    if diagnostic.get('version') != 1 or diagnostic.get('tick') != state['tick'] or diagnostic.get('stateHash') != summary.get('stateHash'):
        diagnostic = {}
    city = artifact(folder,'public-economy.json') or {}
    scenario = artifact(folder,'scenario.json') or {}
    own_scenario = next((p for p in scenario.get('participants', []) if ident(p['id']) == actor), {})
    fleet = artifact(folder,'fleet.json') or {}
    development = artifact(folder,'development.json') or {}
    grants = owned(development.get('grants', []), 'owner')
    xp = defaultdict(int)
    for grant in grants:
        xp[grant['industry']] += grant['xp']
    purchases = owned(fleet.get('purchases', []), 'owner')
    events = deque(maxlen=30)
    receipt_commands = {purchase['commandId']: purchase for purchase in purchases}
    for event in export_lines(folder, 'events.jsonl'):
        if ident(event.get('actorId')) != actor:
            continue
        receipt = receipt_commands.get(event.get('commandId'))
        if receipt is not None and event['type'] == 'VehiclePurchased' and event['entityId'] == receipt['vehicleId']:
            receipt['eventSequence'] = event['sequence']
        if event['type'] in EVENT_TYPES:
            events.append(event)
    negotiations = artifact(folder,'negotiations.json') or []
    own_negotiations = [n for n in negotiations if any(
        actor in (ident(r['terms']['buyer']), ident(r['terms']['seller'])) for r in n['revisions'])]
    offers = [offer for offer in city.get('labor', {}).get('offers', []) if ident(offer['owner']) == actor]
    groups = owned(state['employmentGroups'])
    percent = ((scenario.get('economy') or {}).get('workshops') or {}).get('cyclePercent', 100)
    for group in groups:
        scale = percent if group.get('role') == 'Production' else 100
        group['wagePer100Minor'] = (group['wageMinor'] * 10000 + scale//2) // scale
    controllers = artifact(folder,'controllers.json') or []
    controller = next((c.get('kind') for c in controllers if ident(c.get('actor'))==actor), None)
    from research_catalog import policy_label, strategy_roles
    role = strategy_roles(artifact(folder,'resolved-model.json')).get(str(actor))
    return dict(available=True, controller=controller, controllerLabel=policy_label(controller,role) if role else None,
                tick=state['tick'], stateHash=summary.get('stateHash'),
                participants=[ident(p['id']) for p in people], person=person, account=account,
                capital=next((d['capital'] for d in diagnostic.get('participants', []) if d['actor']==actor), None),
                publicCapital=next((d['capitalMinor'] for d in city.get('participants', []) if ident(d['actor'])==actor), None),
                valuation=city.get('valuationVersion'), inventories=owned(state['inventories']), plots=owned(state['plots']),
                buildings=owned(state['buildings']), enterprises=owned(state['enterprises']),
                recipeStaff={r['id']: dict(full=r.get('requiredStaff'), minimum=r.get('minimumStaff'))
                             for r in scenario.get('recipes', [])},
                equipment=owned(state['equipment']), vehicles=owned(fleet.get('vehicles', []), 'owner'),
                groups=groups, fundedOffers=offers if city.get('labor') else None,
                laborHistory=labor_history(folder, actor),
                labor=dict(employed=sum(g['headcount'] for g in groups), capacity=sum(g['capacity'] for g in groups),
                           fundedVacancies=sum(o['vacancies'] for o in offers) if city.get('labor') else None),
                industryXp=dict(xp) if development else None,
                expansionQuotes=[q['quote'] for q in diagnostic.get('expansionQuotes',[]) if q['actor']==actor],
                units=[u for u in diagnostic.get('units', []) if u['actor']==actor] if diagnostic else None,
                observedTicks=diagnostic.get('observedTicks'),
                finance=finance(folder, account, own_scenario.get('cashMinor'), accounts, purchases),
                events=list(reversed(events)), decisions=strategy(folder, actor),
                transport=transport(folder,actor,state),
                negotiations=[dict(id=n['id'], status=n['status'], current=n['current'], contractId=n.get('contractId'))
                              for n in own_negotiations[-20:]],
                contracts=[c for c in state.get('deliveryContracts', []) if actor in (ident(c.get('buyer')), ident(c.get('supplier')))][-20:])


if __name__ == '__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('attempt',type=Path)
    parser.add_argument('--actor',type=int,required=True)
    options=parser.parse_args()
    print(json.dumps(final_actor(options.attempt,options.actor),ensure_ascii=False,indent=2))

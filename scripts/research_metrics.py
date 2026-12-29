"""Derived metrics over existing private runner exports; never an economic simulator.
Author: Шелестов Максим Евгеньевич.
"""
import csv
import json
from collections import Counter
from pathlib import Path
from analyze_paired_series import model_counts, quantile
from research_health import matching_diagnostics
from research_industry import comparative_measures, industry


def measure(directory):
    folder = Path(directory)
    def load(name):
        return json.loads((folder/name).read_text(encoding='utf-8'))
    summary, manifest = load('summary.json'), load('manifest.json')
    if summary['status'] != 'succeeded' or manifest.get('developerBuild') or manifest.get('researchModified') or not manifest.get('cleanComparisonEligible', False):
        raise ValueError('Incomplete/Developer/intervened exports cannot enter clean comparisons')
    city, state, scenario = load('public-economy.json'), load('final-state.json'), load('scenario.json')
    prices = {i['id']: i['basePriceMinor'] for i in scenario['items']}
    # В длинной серии журнал труда может содержать миллионы строк.
    # Это выборка состояний совместимости, точное время даёт наблюдатель промышленности.
    max_wage = idle_samples = 0
    with (folder/'labor.csv').open(encoding='utf-8', newline='') as stream:
        for row in csv.DictReader(stream):
            max_wage = max(max_wage, int(row['wage_minor']))
            if row['ready'] != 'True':
                idle_samples += int(row['headcount'])
    traces = model_counts(folder)
    result = dict(stateHash=summary['stateHash'], ticks=summary['tick'],
        capitalMinor=city['capitalMinor'], cashMinor=sum(a['balanceMinor'] for a in state['accounts'] if a['kind']=='Participant'),
        employment=city['employed'], maximumWageMinor=max_wage, idleWorkerTicks=idle_samples,
        payrollMinor=sum(a['balanceMinor'] for a in state['accounts'] if a['kind']=='WagesSink'),
        outputBaseMinor=sum(f['produced']*prices[f['itemId']] for f in state['flows']),
        harvestedUnits=sum(f['harvested'] for f in state['flows']),
        completedTrips=sum(l['completedTrips'] for l in state['logistics']),
        lateDeliveries=sum(c['status']=='Expired' for c in state['deliveryContracts']),
        latePickups=sum(c['releasedQuantity']>0 for c in state['marketAllocations']),
        elections=len(state['elections']['results']), winner=state['elections']['firstVictory'],
        economicMode=state['elections'].get('mode'),
        productionBuildings=sum(b['kind']=='Production' for b in state['buildings']) if 'buildings' in state else None,
        producedUnits=sum(f['produced'] for f in state['flows']),
        vehicles=len((load('fleet.json') or {}).get('vehicles', [])) if (folder/'fleet.json').exists() else None,
        negotiations=len(load('negotiations.json')), modelRequests=traces['requested'], fallback=traces['fallbackResolved'],
        modelLatencyP50Ms=quantile(traces['latencies'], .5) if traces['latencies'] else None,
        modelLatencyP95Ms=quantile(traces['latencies'], .95) if traces['latencies'] else None)
    if (folder/'strategy-summary.json').exists():
        info=load('strategy-summary.json')
        result.update(strategy=info,modelApplied=traces['modelResolved'],
                      modelErrors=sum(a['errors'] for a in info['actors']),
                      modelChanged=sum(a['changed'] for a in info['actors']))
    if (folder/'measurement.json').is_file():
        result['measurement'] = load('measurement.json')
    if (folder/'model-study.json').is_file():
        result['modelStudy'] = load('model-study.json')
    if (folder/'profile.json').exists():
        profile=load('profile.json');result.update(profile)
        result['capitalChangeMinor']=profile['finalCapitalMinor']-profile['initialCapitalMinor']
    if (folder/'economy-diagnostics.json').is_file():
        diag = matching_diagnostics(summary, load('economy-diagnostics.json'))
        services = load('services.json') if (folder/'services.json').is_file() else None
        result.update(comparative_measures(industry(diag, services)))
    # Один классификатор проводок у обычных и изменённых в конструкторе экономик.
    if (scenario.get('economyProfileId') or '').startswith(('vnext-', 'real-economy-')):
        from full_economy_metrics import measure as full_measure
        result.update(full_measure(folder))
        full=result['fullEconomy'];a=full['actors'].values()
        # На счёте начисленных зарплат остался заработок за вычетом покупок жителей.
        result['payrollMinor'] += sum(v for k,v in full['ledgerReasons'].items() if k in
            ('ResidentPurchase','ConsumerImport','DurablePurchase','DurableImport') or k.startswith('ResidentIncomeTax'))
        result['industrialXp']=sum(sum(grants.values()) for grants in full['experience'].values())
        result['provincialSupportAccepted']=full['events'].get('ProvincialSupportAccepted',0)
        result['productionStopReasons']=dict(Counter(w['reasonCode'] for e in state['enterprises']
                                                    for w in (e.get('workshops') or [e]) if w['reasonCode'] != 'Working'))
        revenue=sum(r.get('salesRevenueMinor',0)+r.get('serviceRevenueMinor',0)+r.get('roadRevenueMinor',0)+r.get('workRewardMinor',0)+r.get('compensationMinor',0) for r in a)
        result['realizedRevenueMinor']=revenue
        result['operatingCashProfitMinor']=sum(r['operatingReceiptResultMinor'] for r in a) if not full['unclassifiedActorCashMinor'] else None
        result['operatingCashMargin']=result['operatingCashProfitMinor']/revenue if revenue and result['operatingCashProfitMinor'] is not None else None
        result['profitDefinition']=('Операционный результат учитывает оплаченные продажи и услуги, покупки товаров и услуг, '
                                    'зарплаты, энергию, аренду, дорожные платежи и штрафы. Материалы для стройки входят в покупки. '
                                    'Инвестиции, резервы, запасы на складе, амортизация и стоимость личного времени владельца исключены.')
        return result

    # Realized operating cash result; capex/escrow deposits/returns and unsold stock are not revenue.
    participant_accounts = {p['accountId']['value'] for p in state['participants']}
    revenue = costs = 0
    with (folder/'ledger.jsonl').open(encoding='utf-8') as stream:
        for line in stream:
            row = json.loads(line)
            if row['reason'] in ('CapitalSettlement','DeliveryPayment','PickupPayment') and row['creditAccount']['value'] in participant_accounts:
                revenue += row['amountMinor']
            if row['reason'] in ('Wages','LogisticsWages','EquipmentTravelWages','Energy','ResourceLease') and row['debitAccount']['value'] in participant_accounts:
                costs += row['amountMinor']
    # Actual payments, not funding/holds. Internal payments cancel in the city aggregate.
    buyers = {p['id']['value'] for p in state['participants']}
    purchases = sum(a['paidMinor'] for a in state['marketAllocations'] if a['buyer']['value'] in buyers)
    purchases += sum(c['paidMinor'] for c in state['deliveryContracts']
                     if c['buyer'] is not None and c['buyer']['value'] in buyers)
    fines = sum(c['fineMinor'] for c in state['deliveryContracts']) + sum(a['fineMinor'] for a in state['marketAllocations'])
    profit = revenue-purchases-costs-fines
    result.update(realizedRevenueMinor=revenue,operatingCashProfitMinor=profit,
                  operatingCashMargin=profit/revenue if revenue else None,
                  profitDefinition='Realized trade receipts minus actual input purchases/payroll/energy/lease/fines; excludes capex, unsold stock, depreciation and opportunity costs. Not accrual net profit.')
    return result

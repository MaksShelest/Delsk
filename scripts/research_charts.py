"""Временные ряды по имеющимся выгрузкам, без реконструкции пропущенных данных."""
from collections import defaultdict
import csv
from functools import lru_cache

from research_actor import category, export_lines
from research_city_report import ident, load_json, stream_jsonl

CITY = {
    'city_capital_minor':'cityCapitalMinor', 'municipal_minor':'municipalMinor',
    'treasury_minor':'treasuryBalanceMinor', 'city_cash_minor':'participantCashMinor',
    'population':'population', 'unemployed':'unemployed', 'funded_jobs':'fundedJobs', 'employed':'employed', 'vacancies':'fundedVacancies',
    'potential_capacity':'potentialCapacity', 'harvested':'harvested', 'produced':'produced',
}
PARTICIPANTS = {
    'capital_minor':'capitalMinor', 'property_minor':'propertyMinor', 'vehicles':'vehicles',
    'production_level':'maximumProductionLevel', 'industrial_xp':'industrialXp',
    'funded_vacancies':'fundedVacancies', 'working_productions':'workingProductions',
    'no_input':'noInput', 'no_output_space':'noOutputSpace',
}
LABOR = {'worker_capacity', 'wage_rate_minor'}
FINANCE = {'income_minor', 'expense_minor', 'sales_minor', 'support_minor', 'investment_minor',
           'operation_net_minor', 'wage_paid_minor'}
EVENTS = {
    'participant_output':({'ProductionCompleted','WorkshopBatchCompleted'}, 'quantity'),
    'shipments':({'LogisticsTripCompleted'}, None),
    'cargo_units':({'LogisticsTripCompleted'}, 'quantity'),
    'paid_deals':({'CapitalSaleSettled','DeliveryReceived'}, None),
    'paid_deal_minor':({'CapitalSaleSettled','DeliveryReceived'}, 'amountMinor'),
    'rejected_commands':({'CommandRejected'}, None),
}
DECISIONS = {'actions', 'selected_goals', 'alternatives'}
MODEL = {'model_requests', 'model_valid', 'model_applied', 'model_fallback', 'model_stale',
         'model_latency_ms', 'model_queue_ms', 'model_core_accepted'}
INTERVAL = FINANCE | EVENTS.keys() | DECISIONS | MODEL | {'harvested','produced'}
# На графике поток относится к своему исходному окну (1–1000 тиков).
WINDOWS = {
    'city_payroll_minor': 'payrollMinor', 'retained_staff': 'retained', 'units_per_worker': 'unitsPerThousand',
    'funded_income_minor': 'fundedMinor', 'food_reserve': 'reserve', 'food_unmet': 'unmet',
    'city_stock_in_minor': 'externalInMinor', 'city_stock_out_minor': 'externalOutMinor',
    'buy_orders': 'buyOrders', 'filled_orders': 'filledBuyOrders', 'trading_pairs': 'tradingPairs',
    'delivery_time': 'meanDeliveryTicks', 'incoming_ticks': 'incomingTicks', 'pickup_wait': 'waitingForPickupTicks',
    'missing_output': 'lostUnits', 'delivery_cost_minor': 'logisticsMinor', 'savings_minor': 'localSavingMinor',
    'delegated_legs': 'delegatedLegs', 'manual_legs': 'manualLegs', 'empty_legs': 'emptyLegs',
    'old_road_ticks': 'oldRoadTicks', 'remote_units': 'remoteUnits', 'traffic_delays': 'delays',
    'road_stages': 'roadStages', 'owner_travel': 'ownerTravelTicks', 'vehicle_use_pct': 'vehicleUsePct',
    'steel_price_minor': 'importPrice.steel', 'plank_price_minor': 'importPrice.plank',
    'cement_price_minor': 'importPrice.cement', 'road_fees_minor': 'roadFeesMinor',
    'resident_budget_minor': 'budgetMinor', 'resident_spent_minor': 'residentIntervalMinor',
    'municipal_food_minor': 'aidIntervalMinor', 'business_sales_minor': 'internalSalesMinor',
    'outside_sales_minor': 'externalSalesMinor', 'import_payments_minor': 'importsMinor',
    'all_money_minor': 'moneyMinor', 'cash_error_minor': 'errorMinor', 'active_cash_minor': 'activeCashMinor',
    'fulfillment_pct': 'deliverySuccessPct', 'shortage_ticks': 'importStockoutTicks',
    'actual_work': 'working', 'line_use_pct': 'advancePct', 'line_capacity_pct': 'capacityPct',
    'starvation_pct': 'starvedPct', 'output_per_tick': 'unitsPerTick', 'old_road_cells': 'oldRoadDistance',
    'vehicle_speed': 'speed', 'payload_pct': 'payloadPct', 'traffic_delay': 'maxWaitingTicks',
}
METRICS = CITY.keys() | PARTICIPANTS.keys() | LABOR | INTERVAL | WINDOWS.keys()


def chart_source(metric):
    if metric in WINDOWS:
        return 'economy-diagnostics.json'
    if metric in CITY or metric in PARTICIPANTS:
        return 'economy-samples.jsonl'
    if metric in LABOR:
        return 'labor.csv'
    if metric in FINANCE:
        return 'ledger.jsonl'
    if metric in EVENTS:
        return 'events.jsonl'
    if metric in MODEL:
        return 'model-decisions.jsonl'
    return 'candidate-trace.jsonl' if metric == 'alternatives' else 'decisions.jsonl'


def sample_points(path, metric, actor):
    for row in stream_jsonl(path):
        if 'tick' not in row:
            continue
        if metric in CITY:
            yield row['tick'], '0', row.get(CITY[metric])
        else:
            for participant in row.get('participants', ()):
                who = str(participant['actor'])
                if not actor or actor == who:
                    yield row['tick'], who, participant.get(PARTICIPANTS[metric])


def labor_points(path, metric, actor):
    from itertools import groupby
    with path.open(encoding='utf-8', newline='') as stream:
        for tick, rows in groupby(csv.DictReader(stream), lambda row: int(row['tick'])):
            aggregate = defaultdict(lambda: [0, 0])
            for row in rows:
                who = row['owner_id']
                if actor and actor != who:
                    continue
                headcount = int(row['headcount'])
                value = aggregate[who]
                value[0] += int(row['capacity']) if metric == 'worker_capacity' else headcount * int(row.get('wage_per_100_minor') or int(row['wage_minor']) * 100)
                value[1] += headcount
            for who, (value, employed) in aggregate.items():
                yield tick, who, value if metric == 'worker_capacity' else value / employed if employed else None


def event_values(path, metric, accounts):
    seen_responses = set()
    for row in export_lines(path.parent, path.name.removesuffix('.gz')):
        tick = row.get('tick')
        if type(tick) is not int:
            continue
        if metric in FINANCE:
            amount = row['amountMinor']
            for key, incoming in (('creditAccount', True), ('debitAccount', False)):
                actor = accounts.get(ident(row[key]))
                if actor is None:
                    continue
                reason = row['reason']
                tag = category(reason, incoming)
                value = {
                    'income_minor': amount if incoming else 0,
                    'expense_minor': amount if not incoming else 0,
                    'sales_minor': amount if tag == 'receipts' and incoming else 0,
                    'support_minor': amount if tag == 'publicSupport' and incoming else 0,
                    'investment_minor': amount if tag == 'investment' and not incoming else 0,
                    'operation_net_minor': (amount if incoming else -amount) if tag in ('receipts','operating') else 0,
                    'wage_paid_minor': amount if not incoming and reason.partition(':')[0].endswith('Wages') else 0,
                }[metric]
                yield tick, actor, value
        elif metric in EVENTS:
            types, field = EVENTS[metric]
            paid = metric in ('paid_deals','paid_deal_minor')
            if row.get('type') in types and row.get('actorId') is not None and (not paid or row.get('amountMinor',0)>0):
                yield tick, ident(row['actorId']), row[field] if field else 1
        elif metric in MODEL and path.name=='strategy.jsonl':
            status=row.get('status')
            detail=row.get('details') or {}
            accepted=(detail.get('result') or {}).get('status')=='Accepted'
            value={
                'model_requests':int(status=='Requested'),
                'model_valid':int(status=='Response' and detail.get('reason')=='Accepted'),
                'model_applied':int(status=='Execution' and accepted),
                'model_fallback':int(status in ('Fallback','RestoredWithoutPending')),
                'model_stale':int(status=='Fallback' and detail.get('reason') in ('Expired','ChangedConditions','NoLongerActionable')),
                'model_latency_ms':detail.get('latencyMilliseconds'),
                'model_queue_ms':detail.get('queueMilliseconds'),
                'model_core_accepted':int(accepted)
            }[metric]
            if value is not None:yield tick,row['actorId'],value
        elif metric in MODEL:
            trace = row.get('trace') or {}
            resolution = trace.get('resolution')
            reason = trace.get('reasonCode')
            response_metric = metric in ('model_valid','model_latency_ms','model_queue_ms')
            if response_metric and (trace.get('latencyMilliseconds') is None or reason == 'QueueFull'):
                continue
            if response_metric:
                decision = trace.get('decisionId')
                if decision in seen_responses:
                    continue
                seen_responses.add(decision)
            value = {
                'model_requests': int(resolution == 'Requested'),
                'model_valid': int(resolution == 'ModelResolved' or (trace.get('evidence') or {}).get('parsed') is True),
                'model_applied': int(resolution == 'ModelResolved'),
                'model_fallback': int(resolution == 'FallbackResolved'),
                'model_stale': int(reason in ('DecisionExpired','StaleRelevantState','ApplyTickMissed')),
                'model_latency_ms': trace.get('latencyMilliseconds'),
                'model_queue_ms': (trace.get('adviceTiming') or {}).get('queueMilliseconds'),
                'model_core_accepted': row.get('coreAccepted'),
            }[metric]
            if value is not None:
                yield tick, ident(row['actor']), value
        elif metric == 'alternatives':
            if row.get('stage') in ('Preferred','Outranked','Filtered'):
                yield tick, ident(row['actor']), 1
        elif row.get('decision'):
            value = len(row.get('commandIds', ())) if metric == 'actions' else int(bool(row['decision'].get('actions')))
            yield tick, ident(row['actor']), value


@lru_cache(maxsize=32)
def source_chart(path, stamp, metric, first, last, actor, view, horizon, state_path=None, state_stamp=None):
    """Keep extrema and endpoints after the range and interval are applied."""
    last = min(last, horizon) if horizon is not None else last
    source = path.name
    if metric in WINDOWS:
        from research_health import matching_diagnostics
        from research_industry import industry
        summary = load_json(state_path) if state_path is not None else {}
        diagnostic = matching_diagnostics(summary or {}, load_json(path))
        series = industry(diagnostic)
        points = ((w['endTick'], '0', w.get(WINDOWS[metric])) for w in series.get('windows', ()))
    elif source == 'economy-samples.jsonl':
        points = sample_points(path, metric, actor)
        if view == 'interval' and metric in ('harvested','produced'):
            def differences(samples):
                previous = None
                for tick, who, value in samples:
                    if value is not None and tick < first:
                        previous = None
                    elif value is not None:
                        if previous is not None:
                            yield tick, who, value - previous
                        previous = value
            points = differences(points)
    elif metric in LABOR:
        points = labor_points(path, metric, actor)
    else:
        state = load_json(state_path) if state_path is not None else None
        accounts = {ident(p['accountId']): ident(p['id']) for p in (state or {}).get('participants', ())}
        aggregate = defaultdict(lambda: [0, 0])
        observed = defaultdict(set)
        interval = 60
        first_bucket = first // interval
        rate = metric.endswith('_ms')
        cumulative = view == 'cumulative' and not rate
        for tick, who, value in event_values(path, metric, accounts):
            who = str(who)
            if (not actor or actor == who) and tick <= last and (cumulative or tick >= first):
                bucket = max(first,tick) if cumulative else max(first_bucket,tick//interval)
                observed[who].add(bucket)
                aggregate[who,bucket][0] += value
                aggregate[who,bucket][1] += 1
        def intervals():
            for who in sorted(observed, key=int):
                total = 0
                if cumulative:
                    ticks = observed[who] if metric == 'alternatives' else observed[who] | {first,last}
                    for tick in sorted(ticks):
                        total += aggregate[who,tick][0]
                        yield tick, who, total
                    continue
                for bucket in range(first_bucket,last//interval+1):
                    value, count = aggregate.get((who,bucket), (0,0))
                    if (not rate and metric != 'alternatives') or count:
                        yield min(last,(bucket+1)*interval-1), who, value/count if rate else value
        points = intervals()
    return reduce_chart(points, metric, first, last, horizon, source)


def reduce_chart(points, metric, first, last, horizon, source):
    reduction = ChartReduction(first, last)
    for tick, who, raw in points:
        reduction.push(tick, who, raw)
    return reduction.result(metric, horizon, source)


class ChartReduction:
    def __init__(self, first, last):
        self.first, self.last = first, last
        self.width = max(1, (last-first+24)//24)
        self.count = 0
        self.bounds = {}
        self.buckets = {}

    def push(self, tick, who, raw):
        self.count += 1
        if not self.first <= tick <= self.last or type(raw) not in (int,float):
            return
        point = tick, raw
        start, end = self.bounds.setdefault(who, (point,point))
        self.bounds[who] = min(start,point), max(end,point)
        key = who, (tick-self.first)//self.width
        low, high = self.buckets.get(key, (point,point))
        self.buckets[key] = point if raw < low[1] else low, point if raw > high[1] else high

    def result(self, metric, horizon, source):
        selected = {(who,tick,value) for (who,_),pair in self.buckets.items() for tick,value in pair}
        selected.update((who,tick,value) for who,pair in self.bounds.items() for tick,value in pair)
        rows = [dict(tick=str(tick),actor_id=who,**{metric:str(value)})
                for who,tick,value in sorted(selected,key=lambda p:(p[1],int(p[0])))]
        return dict(rows=rows,sourceRows=self.count,horizon=horizon,metric=metric,source=source)


OVERVIEW_CITY = ('treasury_minor','municipal_minor','population','employed','unemployed','funded_jobs','potential_capacity','vacancies','harvested','produced')


@lru_cache(maxsize=16)
def overview_samples(path, stamp, first, last, view):
    maps = {key:ChartReduction(first, last) for key in (*OVERVIEW_CITY, 'cash_minor', 'capital_minor')}
    previous = {}
    horizon = None
    actors = set()
    for row in stream_jsonl(path):
        tick = row.get('tick')
        if type(tick) is not int:
            continue
        horizon = tick
        people = row.get('participants', ())
        actors.update(str(p['actor']) for p in people)
        if not first <= tick <= last:
            continue
        for key in OVERVIEW_CITY:
            raw = row.get(CITY[key])
            if view == 'interval' and key in ('harvested', 'produced'):
                value = raw - previous[key] if type(raw) is int and key in previous else None
                if type(raw) is int:
                    previous[key] = raw
            else:
                value = raw
            maps[key].push(tick, '0', value)
        for person in people:
            who = str(person['actor'])
            maps['cash_minor'].push(tick, who, person.get('cashMinor'))
            maps['capital_minor'].push(tick, who, person.get('capitalMinor'))
    return dict(actors=sorted(actors, key=int), horizon=horizon, metrics={
        key: value.result(key, horizon, path.name) for key, value in maps.items()})


@lru_cache(maxsize=8)
def overview_legacy_metrics(path, stamp, first, last, view):
    maps = {key:ChartReduction(first, last) for key in ('treasury_minor','population','employed','harvested','produced')}
    previous = {}
    horizon = None
    with path.open(encoding='utf-8-sig', newline='') as stream:
        for row in csv.DictReader(stream):
            tick = int(row['tick'])
            horizon = tick
            if not first <= tick <= last:
                continue
            row['employed'] = (str(int(row['population'])-int(row['unemployed']))
                               if row.get('population') and row.get('unemployed') else None)
            for key, reduction in maps.items():
                raw = int(row[key]) if row.get(key) else None
                value = raw
                if view == 'interval' and key in ('harvested', 'produced') and raw is not None:
                    value = raw - previous[key] if key in previous else None
                    previous[key] = raw
                reduction.push(tick, '0', value)
    return {key: value.result(key, horizon, path.name) for key, value in maps.items()}


@lru_cache(maxsize=16)
def population_chart(path, stamp, samples, sample_stamp, first, last):
    """Точное t0 из среза. Метрики содержат один факт на тик с t1."""
    initial = next(stream_jsonl(samples),{}) if samples else {}
    points = {}
    reduction = ChartReduction(first,last)
    previous = None
    horizon = None
    def push(tick,value):
        nonlocal previous,horizon
        horizon=tick
        if not first<=tick<=last:
            return
        reduction.push(tick,'0',value)
        if tick%10000==0 or (previous!=value and len(points)<4096):
            points[tick]=value
        previous=value
    if initial.get('tick')==0 and type(initial.get('population')) is int:
        push(0,initial['population'])
    with path.open(encoding='utf-8-sig',newline='') as stream:
        rows=csv.DictReader(stream)
        if 'population' not in (rows.fieldnames or ()):
            return None
        for row in rows:
            if row.get('population') and row.get('tick'):
                push(int(row['tick']),int(row['population']))
    if not horizon:
        return None
    data=reduction.result('population',horizon,'metrics.csv + economy-samples.jsonl' if 0 in points else 'metrics.csv')
    points.update((int(row['tick']),int(row['population'])) for row in data['rows'])
    data['rows']=[dict(tick=str(t),actor_id='0',population=str(n)) for t,n in sorted(points.items())]
    return data

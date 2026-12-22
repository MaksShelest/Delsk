"""Границы наблюдения для обычного и частичного экономического снимка."""
from collections import Counter, defaultdict
import re


def delta(a, b, column):
    x, y = a.get(column), b.get(column)
    if type(x) in (float, int) and type(y) in (float, int) and y >= x:
        return round(y-x, 6)


def performance_windows(records):
    """Разности накопителей одного запуска. Время фоновых фаз может пересекаться."""
    start = end = None

    def window(a, b):
        ticks = b['tick']-a['tick']
        row = dict(start=a['tick'], end=b['tick'])
        for key in ('elapsedSeconds', 'simulationSeconds', 'serviceSeconds', 'checkpointSeconds',
                    'exportSeconds', 'modelWaitSeconds', 'pauseSeconds', 'allocatedBytes'):
            row[key] = delta(a, b, key)
        for key in ('workingSetBytes','peakWorkingSetBytes','checkpointTick','checkpointBytes','checkpointMs'):
            row[key] = b.get(key)
        for key in ('gen0','gen1','gen2','pauseMs'):
            row['gc_'+key] = delta(a.get('gc') or {}, b.get('gc') or {}, key)
        for key in ('managedBytes','lohBytes'):
            row[key] = (b.get('gc') or {}).get(key)
        for key in ('turns','events','commands','postings'):
            row[key] = (b.get('scale') or {}).get(key)
            row[key+'Added'] = delta(a.get('scale') or {}, b.get('scale') or {}, key)
        row.update((b.get('scale') or {}).get('cache') or {})
        for key in ('core-step','step-9','invariant-ValidateLandInvariants','invariant-ValidateCapitalDemandInvariants',
                    'invariant-ValidateElectionInvariants','invariant-ValidateDeliveryInvariants','invariant-ValidateProductionContent',
                    'observations','policy','policy-and-feedback','history-record','state-hash',
                    'hash-prepare','hash-serialize','hash-sha256','hash-wait','invariant-capital-budgets','economy-observation','economy-snapshot',
                    'save-diagnostics','save-encode','save-gzip','save-compression','save-envelope',
                    'save-write-flush','save-verify-new','save-verify-old','save-replace'):
            old, new = (v.get('phases') or {} for v in (a,b))
            # Фаза появляется в профиле при первом измерении.
            prior = old.get(key, {'milliseconds':0} if old or a.get('startTick')==a['tick'] else {})
            row[key+'Ms'] = delta(prior, new.get(key, {}), 'milliseconds')
        seconds = row['simulationSeconds']
        row['ticksPerSecond'] = round(ticks/seconds, 4) if seconds and ticks else None
        row['msPerTick'] = round(1000*seconds/ticks, 4) if seconds and ticks else None
        return row

    for r in records:
        if type(r.get('tick')) is not int:
            continue
        if start is None:
            start = r
        elif r['tick'] < end['tick']:
            return
        elif r['tick'] > start['tick'] and r['tick']-start['tick'] >= 1000:
            yield window(start,r)
            start = r
        end = r
    if end and (end['tick'] > start['tick'] or end.get('elapsedSeconds') != start.get('elapsedSeconds')):
        yield window(start,end)


def treasury(payments, samples, initial):
    """Выделенные группы потоков на счёте казны. Не смешиваем с общей денежной массой."""
    if not payments:
        return
    balances = {s['tick']:s['city'].get('treasury') for s in samples}
    balances.setdefault(0,initial)
    periods = defaultdict(Counter)
    for p in payments:
        row = periods[p['start'],p['end']]
        reason = p['reason'].split(':')[0]
        if p['to']=='Treasury':
            if reason in ('SalesTax','EnterpriseIncomeTax','ResidentIncomeTax'):
                group='tax'
            elif reason in ('Energy','RoadRevenue','ResourceLease'):
                group='regularExTax'
            elif reason in ('Construction','BuildingUpgrade','VehiclePurchase','ParcelPurchase',
                            'PlotPurchase','ResourcePurchase','EquipmentPurchase','WorkshopOutfit'):
                group='assets'
            elif reason in ('ProvincialSupportAppropriation','PublicGrant'):
                group='support'
            else:
                group='otherIn'
        elif p['from']=='Treasury':
            if reason=='MunicipalFood':
                row['orders']+=p['minor']
            if reason=='SocialPay':
                group='social'
            elif reason in ('OfficePay','UtilityPay'):
                group='salary'
            elif reason.startswith('Provincial'):
                group='provincial'
            else:
                group='otherOut'
        else:
            continue
        row[group]+=p['minor']
    incoming=('tax','regularExTax','assets','support','otherIn')
    outgoing=('salary','social','provincial','otherOut')
    for (start,end), row in sorted(periods.items()):
        before, after = balances.get(start), balances.get(end)
        net=sum(row[k] for k in incoming)-sum(row[k] for k in outgoing)
        change=after-before if before is not None and after is not None else None
        yield dict(start=start, end=end, opening=before, closing=after,
                   **{k:row[k] for k in incoming+outgoing}, net=net, change=change, orders=row['orders'],
                   structural=row['tax']+row['regularExTax']-row['salary']-row['social']-row['orders'],
                   residual=change-net if change is not None else None)


def export_windows(diag):
    """Пустые поля старого накопителя после загрузки не являются измеренными нулями."""
    windows=(diag.get('industrial') or {}).get('windows') or []
    if isinstance(windows,dict):
        return [dict(id=k,values=v) for k,v in windows.items()]
    through=diag.get('legacyThrough')
    if not through:
        return windows
    result=[]
    for window in windows:
        if window.get('startTick',0)>=through:
            result.append(window)
            continue
        plants={}
        for key,plant in window.get('production',{}).items():
            inputs={k:dict(row,trips=None,delivered=None,deliveredVolume=None,
                           itineraryTrips=None,unloadEvents=None) for k,row in plant.get('inputs',{}).items()}
            plants[key]=dict(plant,inputs=inputs,lastBatchTick=None,haltTicks=None,longestHalt=None,
                             currentReason=None,reasonTicks=None,openRoutes=None)
        actors={k:dict(row,ownerIdleTicks=None) for k,row in window.get('actors',{}).items()}
        result.append(dict(window,production=plants,actors=actors))
    return result


def businesses(windows, milestones):
    last=defaultdict(dict)
    for w in windows:
        for actor in w.get('actors',{}):
            for t in range(w['startTick'],w['endTick'],100):
                last[actor].update(milestones.get((t,int(actor)),{}))
        for b in w.get('production',{}).values():
            yield dict(end=w['endTick'],**{k:b.get(k) for k in (
                'actor','enterprise','start','lineTicks','advanced','workPoints','batches','output',
                'lastBatchTick','haltTicks','longestHalt','currentReason','reasonTicks','stops','constraint')},
                **last[str(b['actor'])])


def cycle_payments(cycles):
    totals = defaultdict(Counter)
    for c in cycles:
        if c['status']=='completed':
            v=totals[(c['end']-1)//100*100,c['actor'],c['route']]
            v.update(events=1,minor=c['wages'],units=c['delivered'],partial=int(c['partial']))
    return totals


def safe_fault(fault):
    if not isinstance(fault,dict):
        return None
    def symbol(v):
        return v if isinstance(v,str) and re.fullmatch(r'[A-Za-z0-9._+<>\x60-]{1,140}',v) else None
    return dict(tick=fault.get('tick') if type(fault.get('tick')) is int else None,
                **{k:fault.get(k) for k in ('bytes','limitBytes','writtenBytes') if type(fault.get(k)) is int},
                disabled=fault.get('disabled') is True, stack=[symbol(v) for v in (fault.get('stack') or [])[:12]],
                **{k:symbol(fault.get(k)) for k in ('stage','exception','code')})


def boundaries(s, diag, sample):
    failure=s.read('run-failure.json')
    p=s.progress
    recovery=failure.get('recoveryTick',p.get('checkpointTick'))
    windows=(diag.get('industrial') or {}).get('windows') or []
    can_resume=True if recovery is not None else False if (p.get('checkpointFault') or {}).get('disabled') else None
    return dict(target=s.info.get('target'), start=s.start, executed=failure.get('executed',p.get('tick')),
                confirmed=failure.get('confirmed',p.get('lastCompletedTick')), sample=sample,
                diagnostics=diag.get('tick'), observed=failure.get('diagnosticsTick',diag.get('tick')), legacyThrough=diag.get('legacyThrough'),
                industrial=max((w.get('endTick') for w in windows if type(w)==dict),default=None),
                community=max((r['tick'] for r in diag.get('community') or []), default=None),
                recovery=recovery, canResume=failure.get('canResume',can_resume),
                fault=safe_fault(failure.get('fault')), checkpointFault=safe_fault(p.get('checkpointFault')))


def snapshot_detail(diag, initial):
    """Только итоговые строки для карточки браузера и Markdown."""
    periods=list(treasury(diag.get('payments'),diag.get('community') or [],initial))
    flows={}
    if periods:
        for key in ('tax','regularExTax','assets','support','otherIn','salary','social','provincial','otherOut','net','residual','orders','structural'):
            flows[key]=sum(r[key] for r in periods) if all(r.get(key) is not None for r in periods) else None
    latest=[v for v in diag.get('availability') or [] if v['tick']==diag.get('tick')]
    cycles=diag.get('routeCycles')
    service={}
    if isinstance(cycles,list):
        closed=[c for c in cycles if c['status']=='completed' and not c.get('partial')]
        service=dict(completed=len(closed),productive=sum(c['delivered']>0 for c in closed),
                     unloaded=sum(c['delivered'] for c in closed),paid=sum(c['wages'] for c in closed),
                     opened=len(diag.get('openCycles') or []),interrupted=sum(c['status']=='interrupted' for c in cycles),
                     partial=sum(bool(c.get('partial')) for c in cycles))
    return dict(treasury=flows,inputs=latest,cycles=service,legacyThrough=diag.get('legacyThrough'))

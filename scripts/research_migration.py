"""Оценки Core до найма. Нет наблюдений старой версии — нет строки."""
from collections import Counter


def migration_rows(windows):
    for w in windows:
        m = w.get('migration')
        if not m or not m['steps']:
            continue
        checks = m['checks']
        counts = Counter(c['reason'] for c in checks)
        def mean(key):
            return round(sum(c[key] for c in checks)/len(checks),3) if checks else None
        yield dict(start=w['startTick'], end=w['endTick'], steps=m['steps'], checks=len(checks),
                   successes=counts['Admitted'], arrivals=sum(c['arrivals'] for c in checks),
                   privateMean=mean('workforce'), fundedMean=mean('funded'), sustainedMean=mean('demand'),
                   eligibleEmployedMean=mean('employed'), thresholdMean=mean('threshold'),
                   covered=counts['DemandCovered'], temporary=counts['NotSustained'],
                   belowThreshold=counts['BelowEmployment'], cap=counts['PopulationCap'],
                   shortagePct=round(100*m['shortage']/m['steps'],3),
                   surplusPct=round(100*m['surplus']/m['steps'],3),
                   decisions=checks)


def export_migration(table, windows):
    checks = [c for w in windows for c in w.get('cityChecks') or ()]
    if not checks:
        table('migration',migration_rows(windows))
        return
    table('migration',checks)
    table('population-history', (dict(tick=r['tick'],start=r['initial'],before=r['before'],
        residents=r['before']+r['change'],arrivals=max(0,r['change']),departures=max(0,-r['change']),
        maximum=r['maximum'],enabled=r['enabled']) for r in checks))
    table('migration-blockers', (dict(start=w['startTick'],end=w['endTick'],reason=k,checks=n)
        for w in windows for k,n in Counter(r['reason'] for r in w.get('cityChecks') or ()
            if r['rate']<=0 and r['change']==0).items()), ['start','end','reason','checks'])


def population_history(diag):
    samples=diag.get('community')
    checks=[c for w in (diag.get('industrial') or {}).get('windows') or () for c in w.get('cityChecks') or ()]
    if not samples or not checks:
        return samples
    result=[]
    index=arrivals=departures=0
    for sample in samples:
        while index<len(checks) and checks[index]['tick']<=sample['tick']:
            delta=checks[index]['change']
            arrivals+=max(0,delta)
            departures+=max(0,-delta)
            index+=1
        c=checks[max(0,index-1)]
        m=dict(initial=c['initial'],maximum=c['maximum'],enabled=c['enabled'],arrivals=arrivals,departures=departures,
               rate=c['rate'] if index else 0,reason=c['reason'] if index else 'Pending')
        if index:
            m.update(smoothed=c['smoothed'],factors=[c[k] for k in ('employment','purchasing','food','other','fiscal','roads')])
        result.append(dict(sample,city=dict(sample['city'],migration=m)))
    return result

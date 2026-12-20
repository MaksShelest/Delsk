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

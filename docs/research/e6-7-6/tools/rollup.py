"""Среднее по одинаковым мирам. Доли считаются по общему знаменателю."""
from collections import Counter, defaultdict
from statistics import median
import csv
from results import table, DOC, pct

DATA=DOC/'data'


def load(name):
    with (DATA/(name+'.csv')).open() as f:
        return list(csv.DictReader(f))


def groups(rows):
    for arm in 'ABCD':
        names={('first' if arm in 'AB' else 'run')+f'-{arm}-{seed}' for seed in [42,100,101]}
        yield arm,[r for r in rows if r['run'] in names]


def aggregate():
    groups_by_arm={}
    metrics='localUnits localDeals localResidents localTurnover consumption consumedTypes localTypes consumerImports importUnits unmet pending spent savings grossIncome netIncome treasury taxTotal structural trade money netExternal provincial changeExSupport cashChangeExGrants inventory processingEstimate processCost investmentMinor pairs sellers buyers products deals payments units npcTurnover direct shop industryPairs repeating negotiations accepted trials successfulTrials unsuccessfulTrials restocks lateLocal orders orderDemand payable closed fullyLocal partial expired wait capitalSales imports businessImports outputUnits batches mixedBatches upgrades lineTicks advancedTicks starvedTicks ownerTravelTicks ownerHandlingTicks ownerTrips empty combined compared localBetter relief demand observedRecipes machineUnits'
    for arm,rows in groups(load('matrix')):
        assert len(rows)==3 and all(r['validEstimates']=='10' and float(r['speed'])==1 and r['mode']=='fast' for r in rows)
        values={k:round(sum(int(r[k]) for r in rows)/3,4) for k in metrics.split()}
        for name,a,b in [('localSpentPct','localResidents','spent'),('importPct','consumerImports','spent'),
                         ('localPct','localUnits','demand'),('paidPct','consumption','demand'),('spendPct','spent','netIncome'),
                         ('utilization','advancedTicks','lineTicks'),('shortage','starvedTicks','lineTicks'),
                         ('processingReturnPct','processingEstimate','processCost'),('postOrderPct','lateLocal','orderDemand'),
                         ('supportPct','provincial','money')]:
            values[name]=pct(sum(int(r[a]) for r in rows),sum(int(r[b]) for r in rows))
        groups_by_arm[arm]=values
    table('means',[dict(arm=k,**v) for k,v in groups_by_arm.items()])
    effects=[]
    for key in groups_by_arm['A']:
        a,b,c,d=[groups_by_arm[k][key] for k in 'ABCD']
        if None not in [a,b,c,d]:
            effects.append(dict(metric=key,A=a,B=b,C=c,D=d,economyV8=round(b-a,4),economyV9=round(d-c,4),
                                policy13=round(c-a,4),policy14=round(d-b,4),joint=round(d-a,4),
                                interaction=round(d-c-b+a,4)))
    table('effects',effects)


def decisions():
    results=[]
    for arm,rows in groups(load('decisions')):
        kinds=defaultdict(Counter)
        for r in rows:
            goal=r['goal']
            if goal in ('Decision.StockShelf','Decision.Trial','Decision.StockAhead'):
                kind='shelf'
            elif goal.startswith('Decision.'):
                kind=goal[9:]
            else:
                kind='audit.'+goal
            kinds[kind][r['reason']]+=int(r['count'])
        for kind,buckets in sorted(kinds.items()):
            for reason,count in buckets.most_common():
                rejected=buckets.total()-buckets['Chosen']
                results.append(dict(arm=arm,group=kind,reason=reason,count=count,
                    ofAll=pct(count,buckets.total()),ofDeclined=pct(count,rejected)
                    if reason!='Chosen' and not kind.startswith('audit.') else None))
    table('reasons',results)


def profitability():
    data=[]
    for v in (13,14):
        rows=load(f'{v}/standard')
        for tier,(lo,hi) in enumerate([(75,85),(100,115),(130,140)],start=1):
            for version in (1,2,3):
                group=[r for r in rows if int(r['tier'])==tier and int(r['version'])==version]
                for k in ('productionPct','fullPct'):
                    values=[float(r[k]) for r in group]
                    data.append(dict(profile=v,tier=tier,version=version,metric=k,count=len(values),
                                     minimum=min(values),maximum=max(values),median=round(median(values),3),
                                     targetMin=lo,targetMax=hi,hits=sum(lo<=n<=hi for n in values)))
    table('tiers',data)
    a={r['recipe']:r for r in load('13/standard')}
    b=load('14/standard')
    changes=[]
    for r in b:
        old=a[r['recipe']]
        price=float(r['base'])
        changes.append(dict(recipe=r['recipe'],tier=r['tier'],oldInputs=old['inputs'],newInputs=r['inputs'],
                       oldQuantity=old['units'],newQuantity=r['units'],price=price,
                       oldCost=old['unit'],newCost=r['unit'],oldMargin=old['productionPct'],newMargin=r['productionPct'],
                       oldFull=old['fullPct'],newFull=r['fullPct'],atFive=pct(price*.95-float(r['unit']),float(r['unit'])),
                       targetPrice=round(float(r['unit'])*[0,1.8,2.1,2.35][int(r['tier'])]/.99,2)))
    table('changes',changes)


if __name__=='__main__':
    aggregate()
    decisions()
    profitability()

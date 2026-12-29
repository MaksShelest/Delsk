"""Привязка сохранённых оценок проектов V11 к проводкам и фактическим открытиям."""
from bisect import bisect_right
from collections import Counter, defaultdict
from pathlib import Path
import sys
from compare import rows, write, DOC
from audit import GRANTS, CAPEX
from evidence import read, records


def trace(folder,out):
    base=folder/'run'
    report=read(base/'economy-diagnostics.json')['market']
    game=read(base/'scenario.json')
    world=read(base/'final-state.json')
    horizon=game['economy']['enterpriseSupply'].get('investmentHorizonTicks',24000)
    actors={p['accountId']['value']:p['id']['value'] for p in world['participants']}
    opening={p['id']:p['cashMinor'] for p in game['participants']}
    cash=Counter(opening)
    operating=Counter()
    invested=Counter()
    timelines=defaultdict(list)
    for a in cash:
        timelines[a].append((0,cash[a],0,0))
    counts=[dict(world=folder.name,omitted=report['omitted'],**c)
        for c in report['counts'] if c['goal']=='Decision.NewIndustry']
    if not counts:return
    for entry in records(base/'ledger.jsonl'):
        t=entry['tick']
        purpose=entry['reason'].split(':')[0]
        amount=entry['amountMinor']
        for field,sign in [('debitAccount',-1),('creditAccount',1)]:
            a=actors.get(entry[field]['value'])
            if a is None:continue
            cash[a]+=sign*amount
            if sign<0 and purpose in CAPEX:invested[a]+=amount
            elif sign<0 or purpose not in GRANTS:operating[a]+=sign*amount
            timelines[a].append((t,cash[a],operating[a],invested[a]))
    for owner in rows(out/'owners.csv'):
        a=int(owner['actor'])
        assert cash[a]==int(owner['cash'])
        assert invested[a]==int(owner['investment'])
        assert operating[a]==int(owner['beforeInvestment'])
    development=rows(out/'development.csv')
    samples=[]
    for e in report['opportunities']:
        if e['candidateAction']!='NewIndustry':continue
        a=e['participant']
        t=e['tick']
        opened=next((int(r['tick']) for r in development if r['event']=='BuildingConstructed'
            and int(r['tick'])>=t and int(r['actor'])==a and r['kind']==e['sourceOfDemand']),None)
        tape=timelines[a]
        def at(tick): return tape[bisect_right(tape,tick,key=lambda row:row[0])-1]
        _,balance,before,spent=at(t)
        gain=e['expectedProfit']+e['requiredCapital']
        revenue=round(horizon*e['requiredCapital']/gain,1) if gain>0 else ''
        samples.append(dict(world=folder.name,**e,horizon=horizon,cashAtTick=balance,
            forecastPaybackTicks=revenue,subsequentOpening=opened,
            ownerOperatingAfterReview=operating[a]-before,ownerCapitalAfterReview=invested[a]-spent,
            ownerOperatingAfterOpening=operating[a]-at(opened)[2] if opened else '',
            ownerNetAfterOpening=operating[a]-at(opened)[2]-invested[a]+at(opened)[3] if opened else ''))
    write(out/'projects.csv',samples)
    write(out/'reasons.csv',counts)


def extract(root):
    for path in sorted((root/'evidence').glob('trial*/*/protocol.json')):
        out=path.parent
        if not (out/'reasons.csv').exists():
            trace(root/out.parent.name/out.name,out)
            print(out.parent.name,out.name,flush=True)


if __name__=='__main__':extract(Path(sys.argv[1]))

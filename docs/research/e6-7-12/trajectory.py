"""Динамика внутри одного непрерывного мира со сверкой конечных агрегатов."""
from collections import Counter
from pathlib import Path
import sys
from evidence import DATA,read,records,sha,write,pct
from audit import GRANTS,CAPEX

def trace(folder):
    run=folder/'run'
    d=read(run/'economy-diagnostics.json')
    states=read(run/'final-state.json')
    owners={p['accountId']['value']:p['id']['value'] for p in states['participants']}
    income=Counter()
    cash=Counter()
    investments=Counter()
    turns=[]
    rows=[]
    t=0
    history=iter(records(run/'ledger.jsonl'))
    entry=next(history,None)
    for snap in d['community']:
        end=snap['tick']
        if end%6000 and end!=d['tick']:continue
        while entry and entry['tick']<=end:
            a=owners.get(entry['debitAccount']['value'])
            b=owners.get(entry['creditAccount']['value'])
            reason=entry['reason'].split(':')[0]
            amount=entry['amountMinor']
            if a:
                cash[a]-=amount
                if reason in CAPEX:investments[a]+=amount
            if b and reason not in GRANTS:
                cash[b]+=amount
                if a:income['b2b']+=amount
                elif reason in ('ResidentPurchase','DurablePurchase'):income['residents']+=amount
                elif reason=='InstitutionPurchase':income['municipality']+=amount
                elif reason=='CapitalSettlement':income['ordinary']+=amount
                elif reason=='KitPayment':income['technology']+=amount
            entry=next(history,None)
        city=snap['city']
        totals=city['data']['consumers']['totals']
        def units(k):return sum(r[k] for r in totals)
        local=units('localUnits')
        gross=sum(income.values())
        internal=gross-income['ordinary']-income['technology']
        turns.append(dict(world=folder.name,tick=end,span=end-t,npc=gross/100,internal=internal/100,
            b2b=income['b2b']/100,exports=(gross-internal)/100,share=pct(internal,gross),
            coverage=pct(local+units('importUnits'),units('demand')),local=pct(local,units('demand')),
            treasury=city['treasury']/100,shortfall=city['data']['shortfall']/100,
            operating=(sum(cash.values())+sum(investments.values()))/100,after=sum(cash.values())/100))
        for actor in owners.values():
            rows.append(dict(world=folder.name,tick=end,actor=actor,operating=(cash[actor]+investments[actor])/100,
                invested=investments[actor]/100,after=cash[actor]/100,operatingPerMinute=round((cash[actor]+investments[actor])*.6/end,3)))
        t=end
    assert t==d['tick'] and not entry
    x=d['experiment']
    for k in ('residents','municipality','b2b','ordinary','technology'):
        assert income[k]==x['commerce']['turnover'][k]['minor'],(folder,k,income[k],x['commerce']['turnover'][k])
    for owner in x['owners']:
        a=owner['actor']
        assert cash[a]==owner['afterInvestment'] and investments[a]==owner['investment']
    return turns,rows

def main(root,dest=DATA):
    turns=[]
    owners=[]
    for run in read(dest/'protocol.json'):
        case=run['case']
        if int(case.split('-')[2])<=6000:continue
        folder=root/('extension' if run['source'] else 'additional')/case
        assert run['files']['ledger.jsonl']==sha(folder/'run/ledger.jsonl')
        a,b=trace(folder)
        turns.extend(a)
        owners.extend(b)
    write(dest/'trajectory.csv',turns)
    write(dest/'trajectory_owners.csv',owners)

if __name__=='__main__':main(*map(Path,sys.argv[1:]))

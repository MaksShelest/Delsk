"""Как менялись деньги всех собственников вместе. Внутренние платежи взаимно погашаются."""
from collections import Counter
import json
from pathlib import Path
import sys
from derive import HERE, read, save, load
from research_diary_export import CAPEX, GRANTS


def collect(folder):
    run=folder/'run'
    owners={p['accountId']['value'] for p in read(run/'final-state.json')['participants']}
    assert len(owners)==11
    totals=Counter()
    for line in (run/'ledger.jsonl').open('rb'):
        entry=json.loads(line)
        payer=entry['debitAccount']['value'] in owners
        payee=entry['creditAccount']['value'] in owners
        if not (payer or payee):continue
        reason=entry['reason'].split(':')[0]
        for sign,involved in ((1,payee),(-1,payer)):
            if not involved:continue
            category='grant' if reason in GRANTS else 'investment' if sign<0 and reason in CAPEX else 'current'
            for start in (0,60000):
                if start==0 or entry['tick']>start:
                    totals[start,category,reason]+=sign*entry['amountMinor']
    rows=load(folder.parent/'tables'/folder.name,'periods')
    for start in (0,60000):
        for kind,name,sign in [('current','operating',1),('investment','investment',-1)]:
            cash=sum(x for (t,c,k),x in totals.items() if t==start and c==kind)
            assert cash==sign*sum(round(float(r[name])*100) for r in rows if int(r['start'])>=start),(folder,start,kind,cash)
    return totals


if __name__=='__main__':
    data={Path(f).name:collect(Path(f))for f in sys.argv[1:]}
    a,b=data['K42'],data['L42']
    records=[dict(start=t,kind=c,reason=k,K42=a[t,c,k]/100,L42=b[t,c,k]/100,
                  delta=(b[t,c,k]-a[t,c,k])/100)for t,c,k in sorted(a.keys()|b.keys())]
    save(HERE/'data','ledger',records)

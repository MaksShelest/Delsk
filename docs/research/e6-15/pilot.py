"""Короткое сравнение в одинаковых границах. Оба кандидата стартуют с нуля."""
from collections import Counter
import csv
import json
from pathlib import Path
import sys

sys.path.insert(0,str(Path(__file__).resolve().parents[3]/'scripts'))
from research_diary_export import CAPEX, GRANTS, SALES


def assess(folder,end=8000):
    run=folder/'run'
    owners={p['accountId']['value'] for p in json.loads((run/'final-state.json').read_bytes())['participants']}
    assert len(owners)==11
    totals=Counter()
    for line in (run/'ledger.jsonl').open('rb'):
        e=json.loads(line)
        if e['tick']>end:
            break
        a=e['debitAccount']['value'] in owners
        b=e['creditAccount']['value'] in owners
        k=e['reason'].split(':')[0]
        n=e['amountMinor']
        if k in GRANTS:
            continue
        if a and k in CAPEX:
            totals['investment']+=n
        else:
            totals['operating']+=(b-a)*n
        if a and k=='ImportPurchase':
            totals['imports']+=n
        if b and k in SALES:
            totals['paid']+=n
            if a:
                totals['b2b']+=n
    plans=set()
    for line in (run/'commands.jsonl').open('rb'):
        e=json.loads(line)
        if e['submittedAtTick']>=end:
            break
        c=e['command']
        if (c['action'].get('mandate') or {}).get('target'):
            plans.add(c['commandId'])
    for line in (run/'events.jsonl').open('rb'):
        if b'ImportPurchased' not in line:
            continue
        e=json.loads(line)
        if e['tick']>end:
            break
        if e['commandId'] in plans:
            totals['planImports']+=e['amountMinor']
        if e['itemId']=='flour':
            totals['flour']+=e['amountMinor']
    rows=json.loads((run/'economy-diagnostics.json').read_bytes())['industrial']['windows'][:end//1000]
    assert len(rows)==end//1000
    def total(key):
        return sum(a[key] for w in rows for a in w['actors'].values())
    assert total('importsMinor')==totals['imports']
    money={k:totals[k]/100 for k in ('paid','b2b','operating','investment','imports','flour','planImports')}
    return dict(world=folder.name,through=end,**money,targets=len(plans),output=total('outputUnits'),
                load=round(total('advancedTicks')*100/total('lineTicks'),2),
                road=round(total('ownerTravelTicks')*100/(11*end),2))


if __name__=='__main__':
    import argparse
    parser=argparse.ArgumentParser()
    parser.add_argument('--end',type=int,choices=(4000,8000),default=8000)
    parser.add_argument('folders',type=Path,nargs='+')
    args=parser.parse_args()
    rows=[assess(f,args.end) for f in args.folders]
    writer=csv.DictWriter(sys.stdout,list(rows[0]),lineterminator='\n')
    writer.writeheader()
    writer.writerows(rows)

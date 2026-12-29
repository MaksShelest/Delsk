"""Дешёвые парные сравнения по проводкам и диагностике C# за (0, end]."""
from collections import Counter
import csv
import gzip
import json
from pathlib import Path
from statistics import median
import sys

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parents[2]/'scripts'))
from research_diary_export import CAPEX, GRANTS, SALES


def lines(path):
    with (path.open('rb') if path.exists() else gzip.open(str(path)+'.gz')) as f:
        yield from f


def screen(folder,ends):
    run=folder/'run'
    stats=json.loads((run/'economy-diagnostics.json').read_bytes())
    summary=json.loads((run/'summary.json').read_bytes())
    assert summary['status']=='succeeded' and stats['tick']==summary['tick']
    state=json.loads((run/'final-state.json').read_bytes())
    actors={p['accountId']['value']:p['id']['value'] for p in state['participants']}
    assert len(actors)==11
    ends=sorted(e for e in ends if e<=stats['tick'])
    totals=Counter()
    pairs=set()
    income=Counter(dict.fromkeys(actors.values(),0))
    def row(end):
        windows=stats['industrial']['windows'][:end//1000]
        assert len(windows)==end//1000 and not any(w['living']['errorMinor'] for w in windows)
        def total(k):
            return sum(a[k] for w in windows for a in w['actors'].values())
        assert total('importsMinor')==totals['imports']
        return dict(world=folder.name,end=end,**{k:totals[k]/100 for k in ('paid','b2b','imports','investment')},
                    income=income.total()/100,net=(income.total()-totals['investment'])/100,
                    median=median(income.values())/100,negative=sum(n<0 for n in income.values()),
                    pairs=len(pairs),payments=totals['payments'],output=total('outputUnits'),
                    load=round(total('advancedTicks')*100/total('lineTicks'),2),
                    travel=round(total('ownerTravelTicks')*100/(11*end),2),trips=total('trips'),
                    wagesRoad=total('logisticsMinor')/100)
    results=[]
    for line in lines(run/'ledger.jsonl'):
        event=json.loads(line)
        while ends and event['tick']>ends[0]:
            results.append(row(ends.pop(0)))
        if not ends:
            break
        a=actors.get(event['debitAccount']['value'])
        b=actors.get(event['creditAccount']['value'])
        k=event['reason'].split(':')[0]
        n=event['amountMinor']
        if k in GRANTS:
            continue
        if a and k in CAPEX:
            totals['investment']+=n
        elif a:
            income[a]-=n
        if b:
            income[b]+=n
        if a and k=='ImportPurchase':
            totals['imports']+=n
        if b and k in SALES:
            totals['paid']+=n
            if a:
                assert a!=b
                pairs.add((a,b))
                totals['b2b']+=n
                totals['payments']+=1
    results.extend(row(end) for end in ends)
    for r in results:
        r.update(boxes=0,left='',drives=0,chips=0,kits=0)
    for line in lines(run/'events.jsonl'):
        if not (b'"type":"KitCompleted"' in line or b'"type":"KitSale"' in line or
                b'"type":"CapitalSaleSettled"' in line or
                b'"type":"ProductionCompleted"' in line and b'"itemId":"box"' in line):
            continue
        x=json.loads(line)
        for r in results:
            if x['tick']>r['end']:
                continue
            if x['type']=='KitCompleted':
                r['kits']+=1
            elif x['type']=='ProductionCompleted':
                r['boxes']+=x['quantity']
            elif x['itemId'] in ('drive','prochip'):
                r['drives' if x['itemId']=='drive' else 'chips']+=x['quantity']
    if results[-1]['end']==state['tick']:
        results[-1]['left']=sum(s['quantity'] for i in state['inventories'] for s in i['stock'] if s['itemId']=='box')
    return results


if __name__=='__main__':
    rows=[row for folder in sys.argv[1:] for row in screen(Path(folder),[8000,16000,20000])]
    writer=csv.DictWriter(sys.stdout,list(rows[0]),lineterminator='\n')
    writer.writeheader()
    writer.writerows(rows)

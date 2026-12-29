"""Recompute paired ten-thousand-tick windows from Runner worlds. No server needed."""
from collections import Counter
import csv
import json
from pathlib import Path
import sys

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/'e6-16'))
from screen import screen, lines


def summarize(folder,end=10000):
    run=folder/'run'
    info=json.loads((run/'run-progress.json').read_bytes())
    totals=screen(folder,[end])[0]
    totals.update(seed=int(info['seed']),config=info['configHash'])
    private={}
    offers={}
    counts=Counter()
    for line in lines(run/'commands.jsonl'):
        if b'OfferWholesale' not in line:
            continue
        x=json.loads(line)
        if x['submittedAtTick']>=end:
            break
        c=x['command']
        offers[c['commandId']]=c['action']['wholesale']['buyer']
    for line in lines(run/'events.jsonl'):
        if b'Wholesale' not in line:
            continue
        x=json.loads(line)
        if x['tick']>end:
            break
        key=x['entityId']
        if x['type']=='WholesaleOffered':
            private[key]=offers[x['commandId']]
        if not private.get(key):
            continue
        counts[x['type']]+=1
        if x['type']=='WholesaleSale':
            counts.update(bilateralMinor=x['amountMinor'],bilateralUnits=x['quantity'])
    totals.update({k:counts[k] for k in ('WholesaleOffered','WholesaleAccepted','WholesaleCancelled','WholesaleExpired',
                                         'WholesaleSale','bilateralUnits','bilateralMinor')})
    return totals


if __name__=='__main__':
    rows=[summarize(Path(f)) for f in sys.argv[1:]]
    for seed in set(r['seed'] for r in rows):
        assert len({r['config'] for r in rows if r['seed']==seed})==1
    writer=csv.DictWriter(sys.stdout,list(rows[0]),lineterminator='\n')
    writer.writeheader()
    writer.writerows(rows)

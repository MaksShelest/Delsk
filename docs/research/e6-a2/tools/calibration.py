"""Ошибка переноса собственных продаж и повторная атрибуция. Вне решений NPC."""
from pathlib import Path
from collections import Counter
import json
import sys
from worlds import SETS
from e62_results import read,records,write_csv
from research_operating import SALES

def study(root,out):
    predictions=[]
    attribution=[]
    for group in SETS:
        key=group+'B'
        path=root/key/'run'
        payments=[e for e in records(path/'events.jsonl')
                  if e['type'] in SALES and e['amountMinor']>0 and e['quantity']>0 and e['tick']<=6000]
        for c in read(path/'controllers.json'):
            a=c['actor']['value']
            memory=json.loads(c['stateJson'])['memory']
            triples=[(e['tick'],e['itemId'],e['quantity'],e['amountMinor']) for e in payments if e['actorId']['value']==a]
            for t in range(1000,6000,1000):
                for i in sorted({i for w,i,_,_ in triples if t-750<=w<=t}):
                    before=sum(q for w,item,q,_ in triples if i==item and t-750<=w<=t)
                    after=sum(q for w,item,q,_ in triples if i==item and t<w<=t+1000)
                    predictions.append(dict(run=key,actor=a,tick=t,item=i,previous=before,projected=before*1000//750,next=after))
            projects=[p for p in memory['investments'] if p['useful']]
            entries=Counter()
            for tick,i,q,amount in triples:
                if tick>memory['receiptTick']: continue
                times=sum(p['item']==i and p['useful']<tick<=p['useful']+p['horizon'] for p in projects)
                if times:
                    entries['distinct']+=amount
                    entries['booked']+=times*amount
                    entries['multiple']+=int(times>=2)
                    entries['max']=max(entries['max'],times)
            assert entries['booked']==sum(p['receipts'] for p in projects)
            attribution.append(dict(run=key,actor=a,productive=len(projects),distinct=entries['distinct'],
                booked=entries['booked'],overlapCount=entries['multiple'],maxCredits=entries['max']))
    write_csv(out/'forecast.csv',predictions)
    write_csv(out/'attribution.csv',attribution)
    for k in SETS:
        rows=[r for r in predictions if r['run']==k+'B']
        att=[r for r in attribution if r['run']==k+'B']
        print(k,len(rows),sum(abs(r['projected']-r['next']) for r in rows),sum(r['next'] for r in rows),
              sum(r['next']==0 for r in rows),sum(r['distinct'] for r in att),sum(r['booked'] for r in att),
              sum(r['overlapCount'] for r in att))
if __name__=='__main__':
    study(*map(Path,sys.argv[1:]))

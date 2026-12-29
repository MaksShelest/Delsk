"""Возврат и повторное снятие одного и того же товара с полки."""
from collections import Counter
import json
from pathlib import Path
import sys
from branches import save
from screen import lines,screen


def count(folder):
    run=folder/'run'
    end=json.loads((run/'summary.json').read_bytes())['tick']
    relisted=set()
    for line in lines(run/'decision-journal.jsonl'):
        if b'"action":"Relist"' not in line:
            continue
        r=json.loads(line)
        x=r['data']
        if x['status']=='selected' and x['action']=='Relist':
            relisted.add((r['actor'],x['item'],r['firstTick']+1))
    recent={}
    totals=Counter()
    for line in lines(run/'events.jsonl'):
        if b'"type":"ShelfChanged"' not in line and b'"type":"ShelfSale"' not in line:
            continue
        e=json.loads(line)
        t,a,item=e['tick'],e['actorId']['value'],e['itemId']
        key=(a,e['entityId'],item)
        prev=recent.pop(key,None)
        if e['type']=='ShelfSale':
            continue
        if e['reasonCode']=='Open' and (a,item,t) in relisted:
            recent[key]=t
            totals[t,a,item,'relisted']+=1
        if e['reasonCode']=='Closed' and prev is not None and t-prev<=10:
            totals[t,a,item,'closed']+=1
    for limit in sorted({20000,end}):
        closed=Counter()
        opened=0
        for (t,a,item,k),n in totals.items():
            if t<=limit:
                if k=='closed':
                    closed[a,item]+=n
                else:
                    opened+=n
        yield dict(world=folder.name,end=limit,relisted=opened,closedWithoutSale=closed.total(),
                   most=' '.join(f'{a}/{item}={n}' for (a,item),n in closed.most_common(5)))


if __name__=='__main__':
    root=Path(sys.argv[1])
    save('rotation',(x for w in ('N42','N100','N101','J') for x in count(root/w)))
    save('rotation-start',screen(root/'J',[8000,16000,20000]))

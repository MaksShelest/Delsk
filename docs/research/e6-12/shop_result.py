"""Два продолжения одной точки. Сравнение от первого различающегося решения."""
import argparse
from collections import Counter
import json
from itertools import zip_longest
from pathlib import Path
from compact import rows, read, save
from study import SALES, GRANTS, CAPEX, IMPORT


def divergence(left,right):
    with (left/'commands.jsonl').open('rb') as a, (right/'commands.jsonl').open('rb') as b:
        for index,(x,y) in enumerate(zip_longest(a,b)):
            if x!=y:
                first,second=json.loads(x),json.loads(y)
                time=min(first['submittedAtTick'],second['submittedAtTick'])
                return dict(tick=time,identicalCommands=index,first=first,second=second)
    raise ValueError('Одинаковые команды')


def measure(data,start,actor):
    state=read(data/'final-state.json')
    diag=read(data/'economy-diagnostics.json')
    assert diag['tick']==state['tick']==70000 and state['population']==diag['community'][-1]['city']['residents']
    assert read(data/'summary.json')['status']=='succeeded'
    ids={p['accountId']['value']:p['id']['value'] for p in state['participants']}
    end=state['tick']
    series={(stop,who):Counter() for stop in (start+5000,end) for who in (0,actor)}
    for entry in rows(data/'ledger.jsonl'):
        t=entry['tick']
        if t<=start:
            continue
        kind=entry['reason'].split(':')[0]
        amount=entry['amountMinor']
        source=ids.get(entry['debitAccount']['value'])
        target=ids.get(entry['creditAccount']['value'])
        for (stop,who),box in series.items():
            if t>stop:
                continue
            if kind in SALES and target and (not who or target==who):
                box[SALES[kind]]+=amount
                box['paid']+=amount
            if kind in IMPORT and (not who or source==who):
                box['imports']+=amount
            for a,factor in [(source,-1),(target,1)]:
                if not a or (who and a!=who) or kind in GRANTS:
                    continue
                if factor<0 and kind in CAPEX:
                    box['investment']+=amount
                else:
                    box['operating']+=amount*factor
    for (stop,who),box in series.items():
        box['after']=box['operating']-box['investment']
        yield dict(world=data.parent.name,start=start,end=stop,actor=who,
                   **{k:box[k]/100 for k in ('paid','resident','municipal','b2b','export','tech',
                                           'imports','operating','investment','after')},
                   finalPopulation=state['population'],hash=diag['stateHash'])


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('reference',type=Path)
    p.add_argument('control',type=Path)
    p.add_argument('destination',type=Path)
    a=p.parse_args()
    first,second=a.reference/'run',a.control/'run'
    diff=divergence(first,second)
    assert diff['tick']>=60000
    save(a.destination,'shop-divergence',[diff])
    print(diff['tick'],diff['identicalCommands'])
    actor=diff['first']['authenticatedActor']['value']
    save(a.destination,'shop-result',[row for data in (first,second) for row in measure(data,diff['tick'],actor)])

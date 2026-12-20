"""Адресные решения E6.3, последующие команды и денежный результат окна в 250 тиков."""
import argparse
from collections import defaultdict, Counter
import json
from pathlib import Path

from e62_results import read, records, write_csv
from research_decision_archive import Archive, NAME
from research_operating import SALES

CASES = {
    'R2': [(2,9697),(2,10070),(3,12506),(4,14015),(4,14205),(5,9920),(6,10218)],
    'R3': [(1,13544),(2,7047),(2,9562),(3,7311),(4,4454),(4,5079),(4,13002),(5,7767),(6,7819)],
    'R6': [(3,5001)],
    'P2': [(3,5789)],
}


def stock(o,store):
    inv=next(i for i in o['inventories'] if i['id']==store)
    return ' '.join(f"{r['itemId']}={r['quantity']-r['reserved']}" for r in inv['stock'])


def cases(root, run, picks):
    path=root/run/'run'
    products={r['outputItem'] for r in read(path/'scenario.json')['recipes']}
    events=defaultdict(list)
    results={}
    for e in records(path/'events.jsonl'):
        if e['type'] in ('CommandAccepted','CommandRejected'):
            results[e['commandId']]=(e['tick'],e['reasonCode'] or e['type'])
        if e['type'] in SALES or e['type']=='ProductionCompleted':
            events[(e['actorId'] or {}).get('value')].append(e)
    with Archive(path/NAME) as archive:
        for actor,tick in picks:
            chosen=None
            tape=[]
            following=None
            for index in archive.find(actor,tick,tick+250):
                row=json.loads(archive.line(index,False))
                if row['voting']:
                    continue
                d=row['decision']
                if not chosen:
                    assert row['tick']==tick and d.get('business'),(run,tick)
                    chosen=d
                    o=json.loads(archive.line(index,True))['observation']
                elif d.get('business'):
                    following=f"{row['tick']} {d['goal']} {d['business']['constraint']}"
                    break
                for action,cid in zip(d['actions'],row['commandIds'],strict=True):
                    t,reason=results[cid]
                    tape.append(f"{cid} {action['kind']} {action['itemId']} {action['quantity']} @ {t} {reason}")
            b=chosen['business']
            plant=next(p for p in o['enterprises'] if p['id']['value']==b['plant'])
            window=[e for e in events[actor] if tick<e['tick']<=tick+250]
            sold=[e for e in window if e['type'] in SALES and e['itemId'] in products and e['amountMinor']>0]
            made=[e for e in window if e['type']=='ProductionCompleted']
            yield dict(run=run,actor=actor,tick=tick,plant=b['plant'],reason=plant['reasonCode'],
                       inputs=stock(o,plant['inputId']),outputs=stock(o,plant['outputId']),
                       bag=stock(o,o['participant']['inventoryId']),goal=chosen['goal'],
                       **{k:b[k] for k in ('constraint','item','available','need','benefit','cost','duration',
                                            'riskPercent','stalled','review')},excluded=' '.join(b['excluded']),
                       alternatives=' '.join(f"{c['goal']}={c['score']}" for c in chosen['candidates']),
                       commands=' / '.join(tape),next=following,output250=sum(e['quantity'] for e in made),
                       paid250=sum(e['amountMinor'] for e in sold))


def divergence(root):
    tapes={}
    for run in ('R1','R2','R3'):
        tape=defaultdict(list)
        for e in records(root/run/'run/commands.jsonl'):
            c=e['command']
            tape[c['actorId']['value']].append((e['submittedAtTick'],c['action']))
        tapes[run]=tape
    def describe(run,action):
        tick,a=action
        x=a['target']
        return dict(run=run,tick=tick,kind=a['kind'],item=a['itemId'],units=a['quantity'],
                    target=f"{x['x']},{x['z']}",offer=a['offerId'],plot=a['plot']['value'],recipe=a['recipeId'],
                    source=a['source']['value'],destination=a['destination']['value'])
    for a,b in (('R1','R2'),('R2','R3')):
        for actor in sorted(tapes[a]):
            for n,(x,y) in enumerate(zip(tapes[a][actor],tapes[b][actor])):
                if x!=y:
                    for run,action in ((a,x),(b,y)):
                        yield dict(pair=a+'-'+b,actor=actor,index=n+1,**describe(run,action))
                    break


def short_windows(root):
    for run in ('R1','R2','P1','P2','P3','R3','P4','R6'):
        path=root/run/'run'
        products={r['outputItem'] for r in read(path/'scenario.json')['recipes']}
        times=[t for t in (5000,6500,7000) if t<=read(path/'summary.json')['tick']]
        rows={t:Counter() for t in times}
        for e in records(path/'events.jsonl'):
            if e['type'] not in SALES|{'ProductionCompleted','VehiclePurchased','BuildingUpgraded','RecipeChanged'}:
                continue
            for t in times:
                if e['tick']>t:
                    continue
                if e['type'] in SALES:
                    if e['itemId'] in products and e['amountMinor']>0:
                        rows[t]['paid']+=e['amountMinor']
                elif e['type']=='ProductionCompleted':
                    rows[t]['output']+=e['quantity']
                else:
                    rows[t][e['type']]+=1
        for t,r in rows.items():
            yield dict(run=run,tick=t,output=r['output'],paid=r['paid'],upgraded=r['BuildingUpgraded'],
                       purchased=r['VehiclePurchased'],changes=r['RecipeChanged'])


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    parser.add_argument('out',type=Path)
    args=parser.parse_args()
    write_csv(args.out/'divergence.csv',list(divergence(args.root)))
    write_csv(args.out/'cases.csv',[row for run,picks in CASES.items() for row in cases(args.root,run,picks)])
    write_csv(args.out/'probe-windows.csv',list(short_windows(args.root)))

"""Сверка выпуска, доступности в лавке и остатков выбранного конечного товара."""
from argparse import ArgumentParser
from collections import Counter, defaultdict
from pathlib import Path
import json
from portfolio import read
from study import open_data
from proof import save


def matching(path, item):
    marker=json.dumps(item).encode()
    with open_data(path) as f:
        for line in f:
            if marker in line:
                yield json.loads(line)


def measure(name,root,item):
    stats=defaultdict(Counter)
    snapshot=read(root/'final-state.json')
    outputs={p['outputId']['value'] for p in snapshot['enterprises']}
    for store in snapshot['inventories']:
        for row in store['stock']:
            if row['itemId']==item:
                owner=store['ownerId']['value']
                stats[owner]['stock']+=row['quantity']
                stats[owner]['reserved']+=row['reserved']
                if store['id']['value'] in outputs:
                    stats[owner]['atOutput']+=row['quantity']
    for e in matching(root/'events.jsonl',item):
        if e['itemId']!=item or not e.get('actorId'):
            continue
        actor=e['actorId']['value']
        kind=e['type']
        if kind=='ShelfChanged':
            stats[actor]['shelfChanges']+=1
        key={'ProductionCompleted':'made','CapitalSaleSettled':'capital',
             'ResidentPurchase':'toResidents','DurablePurchase':'toResidents'}.get(kind)
        if key:
            stats[actor][key]+=e['quantity']
    for j in matching(root/'decision-journal.jsonl',item):
        d=j['data']
        if d.get('item')!=item or d.get('action')!='Trial':
            continue
        c=stats[j['actor']]
        c['trialRecords']+=1
        c['trialObservations']+=j['repeats']
        if d.get('reason')=='NoSlot':
            c['noSlot']+=j['repeats']
            c.setdefault('firstNoSlot',j['firstTick'])
            c['lastNoSlot']=j['lastTick']
    for actor,c in sorted(stats.items()):
        yield dict(world=name,actor=actor,item=item,**{k:c[k] for k in (
            'made','shelfChanges','trialRecords','trialObservations','noSlot','toResidents','capital',
            'stock','atOutput','reserved')},firstNoSlot=c.get('firstNoSlot'),lastNoSlot=c.get('lastNoSlot'),
            remainder=c['made']-c['toResidents']-c['capital']-c['stock'])


if __name__=='__main__':
    parser=ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('item')
    parser.add_argument('sources',nargs='+')
    args=parser.parse_args()
    records=[]
    for spec in args.sources:
        name, _, folder=spec.rpartition('=')
        path=Path(folder)
        records.extend(measure(name or path.name,path/'run',args.item))
    save(args.out,records)

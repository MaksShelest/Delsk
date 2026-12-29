"""Состояние задания, запасы и подтверждения работы по последним тикам."""
from collections import Counter
import json
from pathlib import Path
import sys
from strategy import write


def crosscheck(world):
    def read(name):
        return json.loads((world/'run'/(name+'.json')).read_bytes())
    s=read('final-state')
    diag=read('economy-diagnostics')
    inv={i['id']['value']:i for i in s['inventories']}
    boxes=Counter()
    for i in inv.values():
        for x in i['stock']:
            if x['itemId']=='box':
                boxes[i['ownerId']['value']]+=x['quantity']
    v=next(x for x in s['flows'] if x['itemId']=='box')
    assert boxes.total()==v['initial']+v['produced']+v['imported']-v['recipeInput']-v['exported']-v.get('finalUse',0)
    yield 'boxes',dict(world=world.name,produced=v['produced'],imported=v['imported'],exported=v['exported'],
        consumed=v.get('finalUse',0),used=v['recipeInput'],left=boxes.total(),
        owners=' '.join(f'{a}={q}' for a,q in boxes.most_common()))
    if not world.name.startswith(('M','N')):
        return
    applied={}
    with (world/'run/commands.jsonl').open('rb') as f:
        for buf in f:
            if b'"kind":"SetSupplyPolicy"' in buf:
                c=json.loads(buf)['command']
                applied[c['commandId']]=c['notBeforeTick']
    for e in s['enterprises']:
        plant=e['id']['value']
        d=e.get('delegation') or {}
        policy=d.get('policy',{})
        lines=[l for l in s['logistics'] if l['enterpriseId']['value']==plant]
        def stock(key):
            return ' '.join(x['itemId']+'='+str(x['quantity'])for x in inv[e[key]['value']]['stock'])
        for line in lines or [{}]:
            vehicle=line.get('vehicleId',0)
            trips=[q for q in diag['transport'] if vehicle and q['vehicle']==vehicle and q['cycles']]
            trip=line.get('trip') or {}
            yield 'dispatch',dict(world=world.name,actor=e['ownerId']['value'],plant=plant,
                recipe=e['recipeId'],lineReason=e['reasonCode'],inputs=stock('inputId'),outputs=stock('outputId'),
                policyAt=applied.get(d.get('command'),''),budget=policy['budgetMinor']/100 if policy else '',
                capital=policy.get('capital',''),local=policy.get('local',''),supply=d.get('reason',''),
                carrier=line.get('id',{}).get('value',''),vehicle=vehicle or '',inbound=line.get('inboundEnabled',''),
                outbound=line.get('enabled',''),jobs=len(line.get('queue',[])),carrierReason=line.get('reasonCode',''),
                item=trip.get('itemId',''),quantity=trip.get('quantity',''),completed=line.get('completedTrips',''),
                lastWindowEnd=max((t['end'] for t in trips),default=''))


if __name__=='__main__':
    rows={'boxes':[],'dispatch':[]}
    for path in map(Path,sys.argv[1:]):
        for key,row in crosscheck(path):
            rows[key].append(row)
    for name,bucket in rows.items():
        write(name,bucket)

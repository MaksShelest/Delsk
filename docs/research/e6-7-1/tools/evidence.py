"""Сверка эпизодов по собственным решениям, платежам и фактическим действиям Core."""
from collections import defaultdict
from pathlib import Path
import json
import sys
from measure_series import DATA, analyse, run, table


def examples(root):
    decisions={('F73129',3,'Restock',5940),('F73129',3,'SaleAfter',5960),('F73129',4,'Rush',5936),
               ('F42',1,'Combine',710),('F42',2,'Later',2495),('C42',1,'Decline',2505),('C42',7,'Buffer',1074)}
    intervals={'F73129':[(3,5893,5960),(4,5936,5965),(9,5956,5956)],
               'F42':[(1,710,802),(2,2495,2597)],'C42':[(1,2505,2506),(4,434,619),(7,1074,1200)]}
    found=set()
    facts=defaultdict(list)
    for key,spans in intervals.items():
        path=root/key/'run'
        diag=run.read(path/'economy-diagnostics.json')
        for person in diag['market']['traders']:
            for e in person['examples']:
                mark=(key,person['actor'],e['event'],e['tick'])
                if mark in decisions:
                    found.add(mark)
                    facts[key].append(dict(actor=person['actor'],source='controller',**e))
        with (path/'events.jsonl').open() as stream:
            for e in map(json.loads,stream):
                actor=(e.get('actorId') or {}).get('value')
                if (e['type'] in ('DeliveryPacked','DeliveryReceived','TransferCompleted','CapitalSaleSettled',
                        'ProductionCompleted','HarvestCompleted','ShelfChanged','ShopPurchase','ResidentPurchase')
                        and any(actor==who and a<=e['tick']<=b for who,a,b in spans)):
                    facts[key].append(dict(actor=actor,source='Core',tick=e['tick'],event=e['type'],
                        item=e['itemId'],quantity=e['quantity'],paidMinor=e['amountMinor'],ref=e['entityId']))
        for order in run.read(path/'final-state.json')['deliveryContracts']:
            if (key,order['id']) in (('F42',4262),('F73129',9223)):
                assert order['status']=='Fulfilled'
                facts[key].append(dict(actor=order['supplier']['value'],source='Core',tick=order['createdTick'],
                    event='Order',buyer=order['buyer']['value'],ref=order['id'],deadline=order['deadlineTick'],
                    closed=order['closedTick'],units=order['deliveredQuantity'],gross=order['paidMinor']))
        facts[key].sort(key=lambda e:e['tick'])
    assert found==decisions
    assert any(e['event']=='ShopPurchase' and e['paidMinor']==1224 for e in facts['F73129'])
    run.save(DATA/'examples.json',facts)


def pilot(root):
    out=analyse(root,['C42','F42'])
    rows=[]
    for w,c in zip(out['worlds'],out['commerce']):
        meta=run.read(root/w['run']/'cost.json')
        summary=run.read(root/w['run']/'run/summary.json')
        rows.append(dict(run=w['run'],revision=meta['revision'],ticks=meta['ticks'],requests=c['requests'],
            reasons=c['reasons'],contracts=c['contracts'],fulfilled=c['fulfilled'],units=w['interUnits'],
            production=w['production'],paid=w['paid'],operating=w['operating'],capital=w['capital'],
            state=summary['stateHash'],controller=summary['controllerStateHash']))
    table(DATA/'pilot.csv',rows)


if __name__=='__main__':
    root=Path(sys.argv[1])
    examples(root/'runs')
    pilot(root/'pilot')

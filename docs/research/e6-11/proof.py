"""Компактные свидетельства подготовленных опытов. Вход — файлы тестов DELSK_E611."""
import argparse
import csv
import json
from pathlib import Path


def save(path, records):
    rows = list(records)
    fields = dict.fromkeys(k for row in rows for k in row)
    with path.open('w', newline='', encoding='utf-8') as stream:
        writer = csv.DictWriter(stream, fields, lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def record(source, out):
    out.mkdir(parents=True, exist_ok=True)

    def test(name):
        return json.loads((source/(name+'.json')).read_bytes())

    locations=[]
    for mode in ('manual','truck'):
        for count in (0,50):
            for x in test(f'sectors-{mode}{count}')['observed']:
                previous, chosen=x['previous'],x['chosen']
                row=dict(mode=mode,periodBatches=count or 'initial',sector=x['id'])
                for side,plan in [('v12',previous),('v13',chosen)]:
                    for k in ('plot','landMinor','manualTicks','mixedTicks','freightTicks','expenseMinor','scoreMinor'):
                        row[f'{side}_{k}']=plan[k]
                row['estimatedSavingMinor']=previous['scoreMinor']-chosen['scoreMinor']
                locations.append(row)
    save(out/'test-sites.csv',locations)
    contest=test('contest')
    save(out/'test-reserve.csv', (dict(tick=x['tick'],actor=x['actorId']['value'],plot=x['entityId'],
         rank=next(i for i,p in enumerate(contest['original']['choices'],1) if p['plot']==x['entityId']))
         for x in contest['purchases']))
    save(out/'test-growth.csv',(test('expansion-'+k)['test'] for k in ('Feasible','OwnerCapacity')))
    projects=[]
    for item,core in (("gravel",False),("flour",False),("flour",True)):
        for busy in (True,False):
            trial=test(f'growth-{item}-{busy}-{core}')
            expansion=next(x for x in trial['reports'] if x['item']==item)
            chosen=trial['focus'] or {}
            projects.append(dict(item=item,busy=busy,paidSignal=120 if core else 10,recordedBread=120 if core else 0,
                offer=expansion['action'],**expansion['details'],newSector=trial['sector'],
                chosen=chosen.get('kind'),id=chosen.get('plant'),payback=chosen.get('payback')))
    save(out/'test-projects.csv',projects)
    offers=[]
    for name in ('BuyLocal','BuyImport'):
        decision=test(name)
        for k,q in decision['reports'][0]['details'].items():
            if k in ('local','import'):
                quote=q or decision['offer']['shelf']
                offers.append(dict(goal=decision['goal'],source=k,admitted=bool(q),
                    **{n:quote.get(n) for n in ('shop','price','units','ticks','fees','penalty')}))
    save(out/'test-sourcing.csv',offers)
    tours=test('tours')
    one=test('autonomy')
    paid=test('paid')
    full=test('full')
    save(out/'test-trips.csv',(dict(dispatch=k,**tours[k]) for k in ('combined','single')))
    save(out/'test-readings.csv',(dict(dispatch=mode,**r) for mode,field in
          [('combined','readings'),('single','separate')] for r in tours[field]))
    decisions=[]
    for mode,case in [('prepared',one),('paid',paid)]:
        for x in case['choices']:
            for op,result in zip(x['actions'],x['result'],strict=True):
                decisions.append(dict(scenario=mode,tick=x['tick'],goal=x['goal'],reason=x['reason'],
                    action=op['kind'],vehicle=op['vehicleId'],result=result))
    save(out/'test-autonomous.csv',(dict(scenario=k,**{name:a[name] for name in
        ('start','finish','truck','tour','assigned','delivered','before','after')},machine=m['id']['value'],
        store=m['storageId']['value'],**m['position']) for k,a in [('prepared',one),('paid',paid)] for m in a['equipment']))
    save(out/'test-paid-readings.csv',(r for r in paid['readings'] if r['tick']>=paid['assigned']))
    save(out/'test-supply.csv',(dict(scenario=k,tick=r['tick'],action=r['action'],status=r['status'],
        decisionReason=r['reason'],**r['details']) for k,a in [('prepared',one),('paid',paid)] for r in a['reports']))
    save(out/'test-commands.csv',decisions)
    events=[]
    for mode,data in [('specified',tours['events']),('prepared',one['events']),
                      ('paid',paid['receipt']+paid['events']),
                      ('full',full['delivered'])]:
        for x in data:
            if x['type']!='RouteWages':
                events.append(dict(scenario=mode,**{k:x[k] for k in ('tick','sequence','type','entityId',
                                   'itemId','quantity','amountMinor','reasonCode','commandId')}))
    save(out/'test-freight.csv',events)


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('source',type=Path)
    p.add_argument('out',type=Path)
    args=p.parse_args()
    record(args.source,args.out)

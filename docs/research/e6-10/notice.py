"""Сверка дневника с доступным наблюдением V12, без использования скрытого мира."""
from study import rows, write
from research_decision_archive import Archive
from collections import Counter, defaultdict
from pathlib import Path
import json
import argparse


def analyze(folder, out):
    d=folder/'run'
    checks=defaultdict(list)
    if (d/'decision-journal.meta.json').exists():
        for r in rows(d/'decision-journal.jsonl'):
            f=r['data']
            if f['category']=='market' and f.get('item')=='furniture':
                # Сопоставляем только начало серии. Состав входных данных мог измениться между повторами.
                checks[r['firstTick'],r['actor']].append(r)
    goals=defaultdict(Counter)
    delivered={(x['commandId'],x['actorId']['value']) for x in rows(d/'events.jsonl')
               if x['type']=='TransferCompleted'}
    previous={}
    handoffs=defaultdict(Counter)
    first, last={},{}
    summary=defaultdict(Counter)
    cases=[]
    with Archive(d/'decisions.dag.zip') as ar:
        retail=ar.fields.index(b'"retail":')
        for i,(t,a) in enumerate(ar.rows):
            if t==0:
                continue
            entry=ar._entry('turns',i)
            meta=json.loads(entry['metadata'])
            if meta.get('voting') or not meta.get('decision'):
                continue
            choice=meta['decision']
            window=(a,(t-1)//10000)
            goals[window][choice['goal']+'/'+choice.get('reason','')]+=1
            # Пара зеркальных передач одной партии по объёму. Происхождение
            # взаимозаменяемых единиц неизвестно. В зачёт идут только две квитанции.
            for cmd,x in zip(meta['commandIds'],choice['actions']):
                if x['kind']!='Transfer' or (cmd,a) not in delivered:
                    continue
                route=x['source']['value'],x['destination']['value']
                key=window+(choice['reason'],x['itemId'])
                c=handoffs[key]
                c['transfers']+=1
                c['last']=t
                c.setdefault('first',t)
                prior=previous.get(a)
                if prior and prior[:3]==(route[::-1],x['quantity'],key):
                    c['reversed']+=1
                    if t-prior[3]<=5:
                        c['immediate']+=1
                previous[a]=route,x['quantity'],key,t
            first.setdefault(window,t)
            last[window]=t
            if (t,a) not in checks:
                continue
            market=json.loads(ar._render(entry['roots'][retail]))
            residents=[x for x in market['residents'] if x['itemId']=='furniture' and not x['municipal']]
            # В Retail.Residents также есть средняя корзина. В последние 200 тиков
            # объявление о мебели добавлено последним (Institutions.AdvertisedNeeds).
            notice=residents[-1] if residents and t%1000>=800 else None
            announced=notice['quantity'] if notice else 0
            signals=[x['sales'] for x in market['consumerSignals'] if x['sales']['item']=='furniture']
            paid=sum(x['localUnits']+x['importUnits'] for x in signals)
            active=sum(x['item']=='furniture' for x in market['consumerOrders'])
            for r in checks.pop((t,a)):
                f=r['data']
                count=summary[f['action'],f['reason']]
                count['groups']+=1
                if announced:
                    count['withResidents']+=1
                if active:
                    count['withOrder']+=1
                if signals:
                    count['withHistory']+=1
                if paid:
                    count['withPaid']+=1
                if announced and not f.get('demand') and 'demand' in f:
                    count['zeroWithResidents']+=1
                label=(f['action'],f['reason'],bool(announced),bool(active),bool(signals))
                if not count[label] or t==2881 and a==5 or t==3385 and a==5:
                    cases.append(dict(world=folder.name,tick=t,actor=a,id=r['id'],repeats=r['repeats'],
                        action=f['action'],reason=f['reason'],notice=announced,referenceCeiling=notice['unitPriceMinor'] if notice else None,
                        signals=len(signals),paid=paid,orders=active,signal=f.get('signal'),demand=f.get('demand'),
                        importMinor=f.get('referenceImportMinor'),priceMinor=f.get('priceMinor'),
                        estimatedMinor=f.get('estimateMinor'),duration=f.get('duration'),goal=choice['goal']))
                count[label]+=1
    # На Idle без Record, команды и обратной связи архив наблюдения не создаётся.
    for missing in checks.values():
        for r in missing:
            f=r['data']
            summary[f['action'],f['reason']]['unobserved']+=1
    for (a,w,why,item),c in sorted(handoffs.items()):
        if why!='FleetService' and c['immediate']<5:
            continue
        out['transfers'].append(dict(world=folder.name,actor=a,start=w*10000,reason=why,item=item,
            transfers=c['transfers'],reversed=c['reversed'],immediate=c['immediate'],first=c['first'],last=c['last']))
    for k,g in sorted(goals.items()):
        a,w=k
        out['turns'].append(dict(world=folder.name,actor=a,start=w*10000,first=first[k],last=last[k],turns=g.total(),
            top=' | '.join(f'{reason}={n}' for reason,n in g.most_common(5))))
    for (action,why),g in sorted(summary.items()):
        out['notices'].append(dict(world=folder.name,action=action,reason=why,matched=g['groups'],unobserved=g['unobserved'],withResidents=g['withResidents'],
            withOrder=g['withOrder'],withHistory=g['withHistory'],withPaid=g['withPaid'],zeroWithResidents=g['zeroWithResidents']))
    out['examples'].extend(cases)


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('out',type=Path)
    p.add_argument('runs',type=Path,nargs='+')
    opts=p.parse_args()
    opts.out.mkdir(exist_ok=True,parents=True)
    total=defaultdict(list)
    for folder in opts.runs:
        print(folder,flush=True)
        analyze(folder,total)
    for key,table in total.items():
        write(opts.out/(key+'.csv'),table)

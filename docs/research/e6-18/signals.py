"""Ограниченный поиск повторных сигналов в CommunityHistory и журнале решений."""
from collections import Counter, defaultdict
from pathlib import Path
import json
import sys
from measure import HERE, rows


def scan(folder):
    run=folder/'run'
    read=lambda name:json.loads((run/f'{name}.json').read_bytes())
    summary=read('summary')
    assert summary['status']=='succeeded'
    d=read('economy-diagnostics')
    assert d['stateHash']==summary['stateHash']
    seed=read('scenario')['seed']
    step=100
    timeline=defaultdict(list)
    for x in d['availability']:
        c=x['context']
        if not c or not c['required']:
            continue
        key=(x['actor'],x['enterprise'],x['item'])
        # Собственный общий запас включает груз в пути и товар на выдаче.
        # Нельзя складывать эти признаки в одну доступную партию.
        short=max(0,c['required']-x['input'])
        reason='covered'
        if short:
            if x['inTransit']:
                reason='inTransit'
            elif x['waiting']:
                reason='waiting'
            elif c['inHand']:
                reason='inHand'
            elif x['ownFree']>=c['required']:
                reason='elsewhere'
            elif x['orderable']>=short and c['demand']>=short:
                reason='localQuote'
            else:
                reason='other'
        timeline[key].append((x['tick'],reason,x))
    warnings=defaultdict(list)
    for key,history in timeline.items():
        first=0
        for i,(tick,reason,x) in enumerate(history):
            if i and history[i-1][:2]!=(tick-step,reason):
                first=i
            if reason in ('covered','other') or i-first<2:
                continue
            if i+1<len(history) and history[i+1][:2]==(tick+step,reason):
                continue
            warnings[reason].append((i-first+1,key,history[first],history[i],history[i+1] if i+1<len(history) else None))
    selected=defaultdict(list)
    journal=run/'decision-journal.jsonl'
    examples={k:sorted(v,key=lambda row:(-row[0],row[1],row[2][0]))[:2] for k,v in warnings.items()}
    for group in examples.values():
        for _,(actor,plant,item),start,end,_ in group:
            selected[actor].append((actor,start[0],end[0],plant,item))
    decisions={}
    if journal.exists() or Path(str(journal)+'.gz').exists():
        for j in rows(journal):
            data=j['data']
            if data.get('status')!='selected':
                continue
            for key in selected.get(j['actor'],()):
                _,start,end,plant,item=key
                t=j['lastTick']
                if start-step<t<=end:
                    business=(data.get('details') or {}).get('business') or {}
                    score=(data.get('item')==item,business.get('plant')==plant,t)
                    if key not in decisions or score>decisions[key][0]:
                        decisions[key]=(score,dict(tick=t,goal=data['action'],item=data.get('item'),
                            reason=data.get('reason'),plant=business.get('plant'),excluded=business.get('excluded')))
    def brief(observation):
        if not observation:
            return None
        tick,reason,x=observation
        return dict(tick=tick,signal=reason,**{k:x[k] for k in ('input','ownFree','inTransit','waiting','orderable')},
            **{k:x['context'][k] for k in ('required','busy','idleVehicles','reserved','inputRoom','demand','funds')})
    for reason,group in sorted(examples.items()):
        for count,(actor,plant,item),start,end,after in group:
            yield dict(world=folder.name,seed=seed,signal=reason,episodes=len(warnings[reason]),samples=count,
                actor=actor,plant=plant,item=item,before=brief(start),
                observedDecision=decisions.get((actor,start[0],end[0],plant,item),(None,None))[1],
                last=brief(end),nextSample=brief(after) if after and after[0]==end[0]+step else None)
    # Одновременные объявления — наблюдения дефицита, не состоявшиеся сделки.
    demand=defaultdict(Counter)
    for view in d['community']:
        for need in view['market']:
            if need['quantity']>0:
                demand[need['constraint']].update(samples=1,units=need['quantity'],funded=need['funded'])
    yield dict(world=folder.name,seed=seed,signal='market',observations=demand)


if __name__=='__main__':
    dest=HERE/'data'/'signals.jsonl'
    previous=defaultdict(list)
    if dest.exists():
        for record in rows(dest):
            previous[record['world']].append(record)
    for path in map(Path,sys.argv[1:]):
        previous[path.name]=list(scan(path))
    with dest.open('w',encoding='utf-8') as stream:
        for key in sorted(previous):
            for record in previous[key]:
                print(json.dumps(record,ensure_ascii=False,separators=(',',':')),file=stream)

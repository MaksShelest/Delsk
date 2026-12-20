"""Парные продолжения. Малые исходные JSON сохраняем вместе с результатом."""
from pathlib import Path
from statistics import median
import csv
import json
import sys
from run import PLAN, DOC, read, save, sha


def summary(xs):
    total=sum(xs)
    return dict(n=len(xs),wins=sum(x>0 for x in xs),losses=sum(x<0 for x in xs),ties=xs.count(0),
                total=total,median=median(xs),worst=min(xs),best=max(xs),looLow=total-max(xs),looHigh=total-min(xs))


def csv_file(path,rows):
    with path.open('w',newline='') as stream:
        writer=csv.DictWriter(stream,fieldnames=rows[0],lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def main(root,out):
    old=read(root/'pair-version.json')
    new=read(root/'recheck-version.json')
    assert old['design']==sha(DOC/'data/design.json') and old['economy']==new['economy']
    entries=[]
    rows=[]
    for seed,length in PLAN['pairs']:
        path=root/'pairs'/str(seed)
        check=root/'recheck'/str(seed)
        trial=read(path/'result.json')
        assert trial['seed']==seed and trial['cost']==read(path/'cost.json')['cost']
        entry=dict(trial=trial)
        entries.append(entry)
        if trial.get('missing'):
            continue
        p=read(path/'prediction.json')
        changed=read(check/'prediction.json')
        assert read(check/'checked.json')['observation']==p['observation']==changed['observation']
        entry.update(first=p,recheck=changed,prefix=read(check/'cost.json')['cost'])
        assert entry['prefix']==p['tick']+1
        assert trial['haul']['first']==trial['uninterrupted'] and trial['supply']['first']!=trial['uninterrupted']
        assert trial['cost']==entry['prefix']+p['tick']%100+2*length
        c=changed['comparison']
        for a,b in zip(trial['haul']['windows'],trial['supply']['windows'],strict=True):
            assert b['at']==a['at']
            at=b['at']
            diff={k:b[k]-v for k,v in a.items() if k not in ('at','firstPaid')}
            forecast=None
            if at==c['horizon'] and not c['first']['excluded'] and not c['second']['excluded']:
                forecast=c['second']['flow']-c['first']['flow']
            rows.append(dict(seed=seed,actor=p['actor'],industry=trial['industry'],tick=p['tick'],at=at,
                F=int(p['f']),Flow=int(p['flow']),initialP=int(p['planner']),P=int(changed['planner']),
                original=p['comparison']['reason'],reason=c['reason'],item=c['item'],goal=p['goal'],
                haul=a['ocf'],supply=b['ocf'],**diff,forecast=forecast,
                error=None if forecast is None else diff['ocf']-forecast,haulFirstPaid=a['firstPaid'],supplyFirstPaid=b['firstPaid']))
    save(out/'forks.json',dict(original=old,recheck=new,entries=entries))
    csv_file(out/'pairs.csv',rows)
    stats=[]
    for at in (300,1000,3000):
        group=[r for r in rows if r['at']==at]
        for mode in ('B','F','Flow','initialP','P','supply','P-F'):
            choice=lambda r: int(mode=='supply') if mode in ('supply','B') else r[mode] if mode!='P-F' else r['P']-r['F']
            stats.append(dict(at=at,mode=mode,**summary([r['ocf']*choice(r) for r in group])))
            if at==1000:
                print(stats[-1])
    csv_file(out/'effects.csv',stats)


if __name__=='__main__':
    main(Path(sys.argv[1]),Path(sys.argv[2]))

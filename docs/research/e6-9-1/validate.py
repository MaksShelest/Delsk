"""Эквивалентность режимов, исторические проверки и полная сверка опубликованных таблиц."""
from pathlib import Path
from collections import Counter
import sys
import json
from combine import GROUPS, BASE, OLD, DATA, read, rows
from measure import sha


def check(root):
    checks=[]
    def record(a,name,b,fields):
        same={k:a[k]==b[k] for k in fields}
        checks.append(dict(test=name,state=a['stateHash'],controller=a['controllerStateHash'],same=same))
        assert all(same.values()),(name,same)

    def brief(name):
        s=read(root/name/'run/summary.json')
        assert s['status']=='succeeded'
        return s

    paired=['stateHash','controllerStateHash','tick','flows','accounts']
    ident=brief('verify/I-42-1250-fast')
    record(ident,'fast-scientific',brief('verify/I-42-1250-scientific'),paired)
    record(ident,'resume',brief('resumed'),paired)
    for arm,path,key in [('A',BASE,'C'),('B',OLD,'J')]:
        current=brief('legacy/'+arm+'-42-6000-fast')
        original=next(d for d in read(path/'protocol.json') if d['case']==key+'-42-6000-fast'
                      and (arm=='A' or d.get('series')=='trial5'))
        record(current,arm+' baseline',original,paired[:2])
    if (root/'verifyR').exists():
        record(brief('verifyR/R-42-1250-fast'),'resume R',brief('resumedR'),paired)
        record(brief('verifyR/I-42-1250-fast'),'old/new defaults I',ident,paired)
    for arm,source in [('I',ident),('R',brief('verifyR/R-42-1250-fast'))]:
        record(brief('recheck/'+arm+'-42-1250-fast'),'specialization off '+arm,source,paired)
    record(brief('legacy/I-42-1250-fast'),'legacy correction I',ident,paired)
    record(brief('recheck/I-42-6000-fast'),'6k default I',brief('main/I-42-6000-fast'),paired)
    focus=brief('recheck/S-42-1250-fast')
    record(focus,'S fast-scientific',brief('recheck/S-42-1250-scientific'),paired)
    record(focus,'S resume',brief('resumedS'),paired)
    for arm,group in [('A','legacy'),('B','legacy'),('I','main'),('S','focus'),('R','stock')]:
        case=arm+'-42-6000-fast'
        record(brief('final/'+case),'route optimization '+arm,brief(group+'/'+case),paired)
        if (root/'final2').exists():
            record(brief('final2/'+case),'hopper safety '+arm,brief(group+'/'+case),paired)
    announced=brief('checkT/T-42-1250-fast')
    record(announced,'T fast-scientific',brief('checkT/T-42-1250-scientific'),paired)
    record(announced,'T resume',brief('resumedT'),paired)
    record(brief('checkT/I-42-6000-fast'),'notice off I',brief('main/I-42-6000-fast'),paired)
    for seed in [42,100,101]:
        record(brief(f'rotation/U-{seed}-6000-fast'),f'empty shelf vs notices {seed}',
               brief(f'notice/T-{seed}-6000-fast'),paired)
    if (root/'route42').exists():
        record(brief('route42'),'route optimization I 24000',brief('long/I-42-24000-fast'),paired)
    for name,seed,stop in [('rescue',42,9000),('rescue100',100,22120)]:
        if not (root/name).exists():continue
        # Сверка по полному префиксу, включая историю до контрольной точки.
        assert brief(name)['tick']==stop
        counts={}
        for file in ('commands.jsonl','events.jsonl','ledger.jsonl'):
            reference=root/name/'run'/file
            with reference.open('rb') as partial,(root/f'stocklong/R-{seed}-24000-fast/run'/file).open('rb') as full:
                for i,line in enumerate(partial,1):
                    assert line==full.readline(),(file,i)
                counts[file]=i
        checks.append(dict(test=f'R-{seed} resume to {stop} vs new start',lines=counts))
    print(checks,flush=True)
    data=rows(DATA/'worlds.csv')
    protocol={(r['group'],r['case']):r for r in read(DATA/'protocol.json')}
    assert len(protocol)==len(data)
    levels=Counter()
    for r in rows(DATA/'owners.csv'):
        ids=r['group'],r['world']
        for n in range(1,int(r['highest'])+1):levels[ids,n]+=1
    for r in data:
        ids=r['group'],r['world']
        assert all(levels[ids,n]==int(r['owners'+str(n)]) for n in range(1,6))
        assert float(r['moneyError'])==float(r['goodsError'])==0
        if ids[0] in GROUPS:
            item=protocol[ids]
            world=root/ids[0]/ids[1]
            summary=brief(Path(ids[0])/ids[1])
            assert all(summary[k]==item[k] for k in paired[:2])
            assert sha(world/'run/scenario.json')==item['scenario']
            assert item['dlls']==read(world/'cost.json')['dlls']
    intro=read(root/'plants/kit-17.json')
    assert sum(r['amountMinor'] for r in intro['payments'])==intro['order']['budget']
    assert len({r['creditAccount']['value'] for r in intro['payments']})==2
    assert len(rows(DATA/'prepared.csv'))==31 and len(rows(DATA/'pair.csv'))==7
    report=dict(checks=checks,worlds=len(data),moneyErrors=0,goodsErrors=0,
        prepared=31,pairCases=6,kit=dict(handoff=intro['handoff'],paid=intro['tick'],payments=intro['payments']),
        independent=sorted(f.name for f in (root/'plants').glob('*.json')))
    (DATA/'validation.json').write_text(json.dumps(report,indent=2,ensure_ascii=False)+'\n')

if __name__=='__main__':check(Path(sys.argv[1]))

"""Сверка повторов на отдельных выходах. Никаких изменений игровых результатов."""
from pathlib import Path
import sys
from evidence import DATA, read, write, sha

def main(root,dest=DATA):
    rows=[]
    def compare(name,left,right):
        x=read(left/'run/summary.json')
        y=read(right/'run/summary.json')
        a=read(left/'run/manifest.json')
        b=read(right/'run/manifest.json')
        assert x['status']==y['status']=='succeeded' and a['configHash']==b['configHash']
        for k in ('tick','flows','accounts','stateHash','controllerStateHash'):assert x[k]==y[k],(name,k)
        record=dict(test=name,world=left.name,repeat=right.name,old=a['commit'],new=b['commit'],
            state=x['stateHash'],controller=x['controllerStateHash'],config=b['configHash'],
            restoredAt=read(right/'run/run-progress.json')['startTick'])
        for k in ('events','ledger','commands'):
            assert sha(left/f'run/{k}.jsonl')==sha(right/f'run/{k}.jsonl'),(name,k)
            record[k]=sha(right/f'run/{k}.jsonl')
        rows.append(record)
    for arm in 'EP':
        case=arm+'-42-6000-fast'
        compare('archive',root/'final'/case,root/'replica'/case)
        compare('kit',root/'replica'/case,root/'post'/case)
    for arm,source in (('A','worlds'),('P','replica')):
        case=arm+'-42-6000-fast'
        compare('load',root/source/case,root/'release-restore'/case)
    for batch in ('additional','replica'):
        compare('modes',root/batch/'E-42-420-fast',root/batch/'E-42-420-scientific')
    write(dest/'verification.csv',rows)
    prior=root/'additional/E-42-24000-fast/run'
    continuation=root/'extension/E-42-50000-fast/run'
    assert read(prior/'manifest.json')['configHash']==read(continuation/'manifest.json')['configHash']
    prefix=[]
    for name in ('ledger.jsonl','events.jsonl','commands.jsonl'):
        n=0
        with (prior/name).open('rb') as left,(continuation/name).open('rb') as right:
            for n,line in enumerate(left,1):
                assert right.readline()==line,(name,n)
            assert n>0 and right.readline()
        prefix.append(dict(journal=name,lines=n,through=24000,prefixHash=sha(prior/name)))
    write(dest/'continuation.csv',prefix)
    pilot=[]
    for arm in 'EP':
        for seed in (42,100,101,137,211):
            for batch in ('worlds','next','final'):
                case=f'{arm}-{seed}-6000-fast'
                source=root/batch/case
                if arm=='P' and seed==211 and batch=='worlds':
                    reason=(source/'log').read_text().strip()
                    assert 'InvalidProductionReference' in reason
                    pilot.append(dict(world=case,batch=batch,status=reason,commit='c092773e'))
                    continue
                m=read(source/'run/manifest.json')
                r=read(source/'run/summary.json')
                assert r['status']=='succeeded' and r['tick']==6000
                x=read(source/'run/economy-diagnostics.json')['experiment']['commerce']['turnover']
                pilot.append(dict(world=case,batch=batch,status=r['status'],commit=m['commit'],
                    **{k:x[k]['coins'] for k in ('npc','internal','residents','municipality','exports','b2b')},
                    state=r['stateHash'],controller=r['controllerStateHash']))
    write(dest/'corrections.csv',pilot)

if __name__=='__main__':main(*map(Path,sys.argv[1:]))

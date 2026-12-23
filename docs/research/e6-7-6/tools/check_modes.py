"""Сверка E6.7.5, режимов и возобновления E6.7.6. Измеряется только Release Runner."""
from pathlib import Path
import json
import sys

from results import table,cases,DOC
sys.path.insert(0,str(DOC.parent/'e6-7-5/tools'))
from verify import compare,record,read,summary,digest
from verify74 import Archive


def recovery(a,b):
    # Счётчики попытки и выборка её объяснений начинаются после восстановления.
    assert summary(a)==summary(b)
    names=('metrics.csv','controllers.json','final-state.json','commands.jsonl','ledger.jsonl',
           'events.jsonl','commerce.jsonl','negotiations.json','agents.csv','labor.csv')
    for name in names:
        assert digest(a/name)==digest(b/name),name
    start=read(b/'run-progress.json')['startTick']
    assert start==5000
    before,after=[read(d/'economy-diagnostics.json') for d in (a,b)]
    assert after['market']['fromExclusive']==start
    assert all(x['tick']>start for x in after['market']['opportunities'])
    for key in ('fromExclusive','counts','opportunities'):
        before['market'].pop(key)
        after['market'].pop(key)
    assert before==after, [k for k in before if before[k]!=after[k]]
    def samples(d):
        with (d/'economy-samples.jsonl').open() as f:
            return {row['tick']:row for row in map(json.loads,f) if row['tick']>start}
    left=samples(a)
    assert left==samples(b)
    with Archive(a/'decisions.dag.zip') as x,Archive(b/'decisions.dag.zip') as y:
        assert x.rows==y.rows
        for i in range(len(x.rows)):
            assert x.line(i)==y.line(i),('observation',i)
        return dict(start=start,compared=names,expandedTurns=len(x.rows),commonSamples=len(left))


def main(root,partial):
    previous=read(DOC.parent/'e6-7-5/data/evidence.json')['runs']
    proof,builds,stats,windows={},{},[],[]
    for name in [*cases(),'run-D-42-resume']:
        folder=root/name/'run'
        if partial and (not (folder/'summary.json').exists() or 'exit' not in read(folder.parent/'cost.json')):
            continue
        row,bands=record(folder)
        build=name.split('-')[0]
        cost=read(folder.parent/'cost.json')
        assert builds.setdefault(build,cost['dlls'])==cost['dlls']
        # Исключаем локальные файлы постобработки, оставляем каталоги игры и восстановления.
        row['disk']=sum(x.stat().st_size for x in folder.parent.rglob('*') if x.is_file()
                        and (folder in x.parents or x.relative_to(folder.parent).parts[0].startswith('recovery.json')))
        hp=read(folder/'host-profile.json')
        phases={x['phase']:x for x in hp['phases']}
        for phase in ('policy','policy-and-feedback','v2-operations','v2-forecast','v2-strategy','step-6','field-graph-Retail'):
            row[phase]=round(phases.get(phase,{}).get('milliseconds',0)/1000,5)
        row['forecastUpdates']=phases.get('v2-forecast',{}).get('calls',0)
        row['cpu']=round(read(folder/'run-progress.json')['cpuSeconds'],3)
        row['recoveryBytes']=sum(r['bytes'] for r in map(json.loads,(folder/'recovery-times.jsonl').read_text().splitlines())) if (folder/'recovery-times.jsonl').exists() else 0
        stats.append(row)
        windows+=bands
        s=summary(folder)
        check=dict(world=s['stateHash'],controller=s['controllerStateHash'],turns=s['controllerDecisionTurns'],
                   rejected=s['controllerRejections'],ticks=cost['ticks'],build=build)
        if name.startswith('first-A-'):
            control=previous['market-13-fast-'+name.split('-')[-1]]
            assert all(check[k]==control[k] for k in ['world','controller'])
            check['sameAs675']=True
        proof[name]=check
    reference=root/'run-D-42/run'
    evidence=dict(builds=builds,runs=proof,ticks=sum(row['ticks'] for row in stats))
    if 'run-D-42-resume' in proof:
        evidence['resume']=recovery(reference,root/'run-D-42-resume/run')
    if 'run-D-42-science' in proof:
        evidence['modes']=compare(root/'run-D-42-science/run',reference)
    table('performance',stats)
    table('thousands',windows)
    (DOC/'data/evidence.json').write_text(json.dumps(evidence,indent=2)+'\n')
    print(len(stats),'worlds, including pilots and continuation',evidence['ticks'],'ticks')


if __name__=='__main__':
    main(Path(sys.argv[1]),'--partial' in sys.argv)

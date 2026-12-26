"""Сравнение одного и того же продолжения. Стартовая загрузка и финальная выгрузка отделены."""
import sys
from pathlib import Path
from measure import records,read,sha,write

def compare(root,runs):
    sample=[]
    for group in runs:
        case=root/group
        meta=read(case/'cost.json')
        assert meta['exit']==0
        path=case/'run'
        summary=read(path/'summary.json')
        assert summary['status']=='succeeded' and summary['tick']==20600
        origin=next(records(path/'performance.jsonl'))
        assert origin['tick']==20000
        final=next(d for d in records(path/'performance.jsonl') if d['tick']==summary['tick'])
        result=dict(case=group,source=meta['origin'],assembly=meta['dlls']['Simulation.Core.dll'],
            state=summary['stateHash'],controller=summary['controllerStateHash'],
            start=origin['tick'],end=final['tick'],observed=final['tick']-origin['tick'],
            seconds=round(final['elapsedSeconds']-origin['elapsedSeconds'],4),
            cpu=round(final['cpuSeconds']-origin['cpuSeconds'],4),rssMiB=round(meta['rssKiB']/1024,1),
            allocated=final['allocatedBytes']-origin['allocatedBytes'],totalCpu=meta['cpu'])
        for log in ('events','commands','ledger'):
            result[log]=sha(path/(log+'.jsonl'))
        for phase in ('step-5','core-step','observations','invariant-ValidateLogisticsInvariants'):
            info=final['phases'][phase]
            result[phase]=round(info['milliseconds']/1000,4)
            result[phase+'Bytes']=info['allocatedBytes']
        sample.append(result)
    for k in ('source','state','controller','events','commands','ledger','start','end'):
        assert all(r[k]==sample[0][k] for r in sample),k
    return sample

if __name__=='__main__':
    root=Path(sys.argv[1])
    runs=sys.argv[2:] or ['perfBefore','perfAfter','perfCells']
    assert len(runs)>=2
    data=compare(root,runs)
    write(Path(__file__).parent/'data/routes.csv',data)
    for r in data:print(r['case'],r['cpu'],r['allocated'])

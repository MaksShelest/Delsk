"""Проверка двух полных архивов лаборатории, включая загрузку кадра в отдельном процессе Linux."""
from pathlib import Path
import argparse
import hashlib
import json
import resource
import subprocess
import time


def read(path):
    return json.loads(path.read_text(encoding='utf-8'))


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def measure(directory, dll):
    status = read(directory/'run-progress.json')
    summary = read(directory/'summary.json')
    assert status['status']=='completed' and status['tick']==1250 and status['workerLimit']==1
    checkpoints=directory/'world-checkpoints'
    point=read(checkpoints/'index.json')['points'][-1]
    path=checkpoints/point['file']
    assert point['stateHash']==summary['stateHash'] and point['tick']==1250
    with (directory/'performance.jsonl').open() as stream:
        start=next(json.loads(s) for s in stream if json.loads(s)['phase']=='exporting')
    profiles=read(directory/'economy-profile.json')
    timing=[]
    for _ in range(3):
        before=resource.getrusage(resource.RUSAGE_CHILDREN)
        begin=time.perf_counter()
        subprocess.run(['dotnet',dll,'--inspect-frame',path,'1250',point['stateHash']],check=True,stdout=subprocess.DEVNULL)
        after=resource.getrusage(resource.RUSAGE_CHILDREN)
        timing.append(dict(wall=round(time.perf_counter()-begin,4),cpu=round(
            after.ru_utime+after.ru_stime-before.ru_utime-before.ru_stime,4)))
    fields=('scale','configHash','workerLimit','simulationSeconds','elapsedSeconds','cpuSeconds',
            'exportSeconds','ticksPerSecond','peakWorkingSetBytes','allocatedBytes','phases')
    return dict(profile=profiles['id'],checkpoint=point,checkpointSha=digest(path),
                inspectSeconds=timing,exportCpuSeconds=round(status['cpuSeconds']-start['cpuSeconds'],5),
                bytes=sum(x.stat().st_size for x in directory.rglob('*') if x.is_file()),
                files={x:digest(directory/x) for x in ('events.jsonl','ledger.jsonl','commands.jsonl','economy-profile.json')},
                **{k:status[k] for k in fields})


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('dll',type=Path)
    parser.add_argument('paths',nargs=2,type=Path)
    options=parser.parse_args()
    pair=[measure(p,options.dll) for p in options.paths]
    Path(__file__).with_suffix('.json').write_text(json.dumps(pair,indent=2)+'\n')

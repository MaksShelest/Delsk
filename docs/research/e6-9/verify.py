"""Сверка контрольного мира, режимов исследователя и продолжения."""
import json
from pathlib import Path
import sys
from compare import DOC, OLD
from evidence import read, sha

FIELDS=('stateHash','controllerStateHash','accounts','flows','tick')


def check(root,output):
    prior=next(c for c in read(OLD/'protocol.json') if c['case']=='C-42-6000-fast')
    tests=[]
    for group,paths in [
        ('V10',['control/C-42-6000-fast','controlfinal/A-42-6000-fast']),
        ('I',['trial4/I-42-1250-fast','trial4/I-42-1250-scientific','resumed']),
        ('J',['trial7/J-42-1250-fast','trial7/J-42-1250-scientific','resumed7'])]:
        expected=None
        for key in paths:
            src=root/key
            report=read(src/'run/summary.json')
            progress=read(src/'run/run-progress.json')
            cost=read(src/'cost.json')
            assert cost['exit']==0 and report['status']=='succeeded'
            if expected is None:expected=report
            for field in FIELDS:assert report[field]==expected[field],(key,field)
            if group=='V10':
                for field in FIELDS[:2]:assert report[field]==prior[field]
            if key.startswith('resumed'):assert progress['startTick']==1000
            tests.append(dict(group=group,case=key,equals=paths[0],start=progress['startTick'],
                tick=report['tick'],fields=FIELDS,summarySha=sha(src/'run/summary.json'),
                stateHash=report['stateHash'],controllerStateHash=report['controllerStateHash'],cost=cost))
    output.mkdir(exist_ok=True,parents=True)
    (output/'validation.json').write_text(json.dumps(tests,ensure_ascii=False,indent=2)+'\n')


if __name__=='__main__':check(Path(sys.argv[1]),DOC/'data')

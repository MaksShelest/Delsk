"""Проверка начислений и выдачи между сохранениями одной партии."""
from collections import Counter
import csv
import json
from pathlib import Path
import sys
import zipfile
from repair import meters


def trace(folder,scenario):
    assert scenario["economyProfileId"]=="real-economy-v1-20"
    total=Counter()
    for path in sorted(folder.glob('M42-*.zip')):
        with zipfile.ZipFile(path) as a:
            settings=json.loads(a.read('resolved-settings.json'))
            tick=int(path.stem.split('-')[-1])
            assert settings['economyProfileId']=='real-economy-v1-20'
            snapshot=Counter()
            for asset,kind,item,issued,due in meters(a.read,scenario):
                snapshot[kind,item,'paid']+=issued
                snapshot[kind,item,'due']+=due
                if due:
                    snapshot[kind,item,'overdue']+=1
                snapshot[kind,item,'count']+=1
        for kind in ('plant','machine','vehicle'):
            for item in ('spare','lubricant'):
                due=snapshot[kind,item,'due']
                paid=snapshot[kind,item,'paid']
                issued=paid-total[kind,item,'paid']
                accrued=issued+due-total[kind,item,'due']
                assert issued>=0 and accrued>=0
                yield dict(through=tick,kind=kind,item=item,newlyDue=accrued,issued=issued,
                           cumulative=paid,due=due,assets=snapshot[kind,item,'count'],
                           overdue=snapshot[kind,item,'overdue'])
        total=snapshot


if __name__=='__main__':
    rows=list(trace(Path(sys.argv[1]),json.loads(Path(sys.argv[2]).read_bytes())))
    out=csv.DictWriter(sys.stdout,list(rows[0]),lineterminator='\n')
    out.writeheader()
    out.writerows(rows)

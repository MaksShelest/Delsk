"""Размеры исходных индексов, включая пустые позиции от измерителей."""
import argparse
import json
from pathlib import Path
import sys
import zipfile
from measure import HERE,dump

sys.path.insert(0,str(HERE.parents[2]/'scripts'))
from research_decision_archive import verify_archive, NAME, LIMIT


def count(folder):
    run=folder/'run'
    storage=json.loads((run/'decisions-storage.json').read_bytes())
    closed=json.loads((run/'export-complete.json').read_bytes())
    assert closed['complete'] and closed['controllerHistory']==NAME
    assert closed['controllerDecisionTurns']==storage['turns']
    with (run/NAME).open('rb') as f:
        verify_archive(f,storage)
        with zipfile.ZipFile(f) as z:
            assert max(e.file_size for e in z.infolist())<=LIMIT
            index=json.loads(z.read('index.json'))
            assert index['version']==1 and len(index['rows'])==storage['turns']
            n=index['nodes']
            step=index['nodePage']
            assert step==2048
            used=0
            for i in range((n+step-1)//step):
                page=json.loads(z.read('nodes/'+str(i)))
                assert len(page)==min(step,n-i*step)
                used+=len(page)-page.count(None)
    return dict(world=folder.name,end=closed['tick'],sha256=storage['archiveSha256'],
                turns=storage['turns'],slots=n,holes=n-used,nodes=used,overLimit=max(used-8000000,0))


if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('folders',type=Path,nargs='+')
    p.add_argument('--out',type=Path,default=HERE/'data'/'archive-slots.csv')
    a=p.parse_args()
    if not __debug__:
        p.error('Нужны проверки без -O')
    result=[]
    for folder in a.folders:
        row=count(folder)
        print(row,flush=True)
        result.append(row)
    dump(a.out,result)

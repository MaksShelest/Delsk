"""Экономический ZIP для результатов bench.py через стандартный расчёт лаборатории."""
import argparse
import csv
import gzip
import io
import json
import os
from pathlib import Path
import shutil
import sys
import tempfile
import zipfile

sys.path.insert(0,str(Path(__file__).resolve().parents[3]/'scripts'))
from research_analysis import Snapshot, economic_package


def unpack(source, attempt):
    attempt.mkdir(parents=True)
    for f in source.iterdir():
        if not f.is_file():
            continue
        if f.suffix=='.gz':
            with gzip.open(f) as stream, (attempt/f.stem).open('xb') as dest:
                shutil.copyfileobj(stream,dest)
        else:
            try:
                os.link(f.resolve(),attempt/f.name)
            except OSError:
                shutil.copyfile(f,attempt/f.name)


def package(source, output, workspace):
    folder=workspace/'runs'/'cli'/'1'
    unpack(source/'run',folder)
    cost=json.loads((source/'cost.json').read_bytes())
    summary=json.loads((folder/'summary.json').read_bytes())
    cfg=json.loads((folder/'resolved-settings.json').read_bytes())
    assert cost['exit']==0 and summary['status']=='succeeded'
    job=dict(id='cli',attempt=1,arm=0,ticks=summary['tick'],seed=cfg['seed'],command=cost['command'],
             recording='normal',decisionJournal=cfg['decisionJournal'],status=summary['status'],indexedHistory=True)
    series=dict(id='e6-11-cli',job=job,plan=dict(ordinaryNpcCount=len(cfg['controllers'])-1,recording='normal'))
    snap=Snapshot(workspace,series,1)
    with output.open('xb') as out:
        economic_package(snap,out,lambda phase: print(phase,flush=True))
    print('Проверка',snap.incomplete,snap.missing,list(snap.issues))
    assert not snap.incomplete
    with zipfile.ZipFile(output) as z:
        assert not z.testzip()
        def rows(name):
            with io.TextIOWrapper(z.open(name+'.csv'),encoding='utf-8-sig') as f:
                yield from csv.DictReader(f)
        assert sum(int(x['records']) for x in rows('decision-summary'))==sum(1 for _ in z.open('decision-journal.jsonl'))
        totals={name:sum(int(r['minor']) for r in rows(name)) for name in ['b2b-by-item','b2b-by-pair']}
        assert len(set(totals.values()))==1
        print(totals,'files',len(z.namelist()))


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('source',type=Path)
    p.add_argument('output',type=Path)
    a=p.parse_args()
    with tempfile.TemporaryDirectory() as tmp:
        package(a.source,a.output,Path(tmp))

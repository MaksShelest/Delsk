"""Две короткие развилки от сохранённых миров E6.3. Исходная ветка уже есть в R3/R6."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import time

from e62_results import read, records, save
from research_operating import SALES

BRANCHES = (('F1','R3',4,13000),('F2','R6',3,5000))


def branch(root,dll,revision,name,base,actor,start):
    source=root/base
    target=root/name
    target.mkdir()
    slot='recovery.json'
    shutil.copyfile(source/(slot+'.bak'),target/slot)
    shutil.copytree(source/(slot+'.parts'),target/(slot+'.parts'),copy_function=os.link)
    snapshot=slot+f'.economy-t{start}.json'
    shutil.copyfile(source/snapshot,target/snapshot)
    before=read(source/snapshot)
    assert before['tick']==start
    end=start+250
    cmd=['dotnet',dll,'--load',target/slot,'--ticks',str(end),'--output',target/'run',
         '--research-human','algorithmic','--research-continue-after-victory','true','--research-ballot','self',
         '--compress-controller-turns','true','--indexed-history','true','--progress','true',
         '--host-profile','true','--economy-diagnostics','true','--economy-sample','true']
    clock=time.monotonic()
    with (target/'log').open('w') as stream:
        subprocess.run(cmd,env=dict(os.environ,DELSK_COMMIT=revision,DELSK_WORKERS='2',DOTNET_PROCESSOR_COUNT='2'),
                       stdout=stream,stderr=subprocess.STDOUT,check=True)
    save(target/'cost.json',dict(revision=revision,seconds=round(time.monotonic()-clock,3),
         policySha256=hashlib.sha256((dll.parent/'Agents.Algorithmic.dll').read_bytes()).hexdigest()))


def measure(path,start,end,actor):
    products={r['outputItem'] for r in read(path/'scenario.json')['recipes']}
    events=[e for e in records(path/'events.jsonl') if start<e['tick']<=end]
    def metrics(only):
        rows=[e for e in events if only is None or (e['actorId'] or {}).get('value')==only]
        return dict(changes=sum(e['type']=='RecipeChanged' for e in rows),
                    output=sum(e['quantity'] for e in rows if e['type']=='ProductionCompleted'),
                    paid=sum(e['amountMinor'] for e in rows if e['type'] in SALES and
                             e['itemId'] in products and e['amountMinor']>0),
                    rejected=sum(e['type']=='CommandRejected' for e in rows))
    return dict(owner=metrics(actor),city=metrics(None))


def results(root):
    for name,base,actor,start in BRANCHES:
        folder=root/name/'run'
        before=read(root/base/f'recovery.json.economy-t{start}.json')
        progress=read(folder/'run-progress.json')
        assert progress['startTick']==start and progress['tick']==start+250 and progress['status']=='completed'
        assert read(folder/'manifest.json')['configHash']==read(root/base/'run/manifest.json')['configHash']
        yield dict(id=name,base=base,actor=actor,start=start,end=start+250,startHash=before['stateHash'],
                   stateHash=read(folder/'summary.json')['stateHash'],**read(root/name/'cost.json'),
                   matrix=measure(root/base/'run',start,start+250,actor),
                   final=measure(folder,start,start+250,actor))


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    parser.add_argument('out',type=Path)
    parser.add_argument('--dll',type=Path)
    parser.add_argument('--revision')
    args=parser.parse_args()
    if args.dll:
        if not args.revision:
            parser.error('--revision обязателен при запуске')
        for spec in BRANCHES:
            branch(args.root,args.dll,args.revision,*spec)
    save(args.out,list(results(args.root)))

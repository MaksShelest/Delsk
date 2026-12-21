"""Продолжение от последней точки. В бюджет входят только заново исполненные тики."""
from pathlib import Path
import subprocess
import sys
import json
from filecmp import cmp
from study import DOC, run
DLL, PLAN, read, save = run.DLL, run.PLAN, run.read, run.save

root=Path(sys.argv[1]).resolve()
checks={}
for key in ('C42','D41719','C73129'):
    folder=root/key
    start=json.loads((folder/'run/recovery-times.jsonl').read_text().splitlines()[-1])['tick']
    assert start==5000
    output=root/('resume-'+key)
    if not output.exists():
        charged = sum(read(p)['ticks'] for p in root.rglob('cost.json'))
        if charged + PLAN['horizon'] - start > PLAN['limit']:
            raise ValueError('Исчерпан бюджет')
        output.mkdir()
        save(output/'cost.json',dict(ticks=PLAN['horizon']-start,source=key))
        subprocess.run(['dotnet',DLL,'--script','baseline','--load',folder/'recovery.json','--output',output/'run',
                        '--ticks',str(PLAN['horizon']),'--recovery-seed',key[1:],'--research-human','algorithmic',
                        '--research-continue-after-victory','true','--research-ballot','self',
                        '--compress-controller-turns','true','--indexed-history','true','--progress','true',
                        '--economy-diagnostics','true','--economy-sample','true'],check=True)
    reference=read(folder/'run/summary.json')
    replay=read(output/'run/summary.json')
    assert read(output/'run/run-progress.json')['startTick']==start
    fields=['tick','stateHash','controllerStateHash']
    assert all(replay[k]==reference[k] for k in fields)
    for name in ('commands.jsonl','ledger.jsonl','events.jsonl','commerce.jsonl'):
        assert cmp(folder/'run'/name,output/'run'/name,shallow=False), (key,name)
    checks[key]=dict(start=start,**{k:replay[k] for k in fields})
save(DOC/'data/recovery.json',checks)

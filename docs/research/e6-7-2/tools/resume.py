"""Возобновить последнюю тысячу из точки V8, проверить журнал и измерители."""
from filecmp import cmp
import json
from pathlib import Path
import subprocess
import sys
from enterprise import DOC, run


def check(root, key):
    folder=root/key
    source=folder/'run'
    start=json.loads((source/'recovery-times.jsonl').read_text().splitlines()[-1])['tick']
    assert start==5000
    target=root/('resume-'+key)
    output=target/'run'
    if not target.exists():
        target.mkdir()
        run.save(target/'cost.json',dict(ticks=6000-start,source=key))
        subprocess.run(['dotnet',run.DLL,'--script','baseline','--load',folder/'recovery.json','--output',output,
                        '--ticks','6000','--recovery-seed',key[1:],'--research-human','algorithmic',
                        '--research-continue-after-victory','true','--research-ballot','self',
                        '--compress-controller-turns','true','--indexed-history','true','--progress','true',
                        '--economy-diagnostics','true','--economy-sample','true'],check=True)
    reference=run.read(source/'summary.json')
    replay=run.read(output/'summary.json')
    assert run.read(output/'run-progress.json')['startTick']==start
    fields=['tick','stateHash','controllerStateHash']
    assert all(replay[k]==reference[k] for k in fields),(key,'hash')
    journals=[]
    for name in ('commands.jsonl','ledger.jsonl','events.jsonl','commerce.jsonl'):
        if (source/name).exists():
            assert cmp(source/name,output/name,shallow=False), (key,name)
            journals.append(name)
    old,new=(run.read(f/'economy-diagnostics.json') for f in (source,output))
    assert old['ownerHaul']==new['ownerHaul'],(key,'ownerHaul')
    assert old['industrial']==new['industrial'],(key,'industrial')
    assert old['market']['traders']==new['market']['traders'],(key,'traders')
    return dict(start=start,**{k:replay[k] for k in fields},identical=journals,ownerHaul=True,industrial=True,traders=True)


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    results={k:check(root,k) for k in ('H42',)}
    run.save(DOC/'data/recovery.json',results)

"""Явная загрузка .bak должна восстановить и промышленные окна, и рейсы."""
from pathlib import Path
import json
import subprocess
import sys
from series import DOC,run


def test(root, target):
    folder=root/'F73129'
    target.mkdir()
    run.save(target/'cost.json',dict(ticks=100,source='F73129'))
    path=target/'run'
    subprocess.run(['dotnet',run.DLL,'--script','baseline','--load',folder/'recovery.json.bak',
        '--output',path,'--ticks','4100','--recovery-seed','73129','--research-human','algorithmic',
        '--research-continue-after-victory','true','--research-ballot','self',
        '--compress-controller-turns','true','--indexed-history','true','--progress','true',
        '--economy-diagnostics','true','--economy-sample','true'],check=True)
    data=run.read(path/'economy-diagnostics.json')
    assert run.read(path/'run-progress.json')['startTick']==4000
    assert data['startingTick']==0 and data['observedTicks']==data['tick']==4100
    source=run.read(folder/'recovery.json.economy-t4000.json')
    assert data['ownerHaul']['trips']>=source['freight']['owners']['trips']>0
    with (folder/'run/commands.jsonl').open() as stream:
        expected=[line for line in stream if json.loads(line)['submittedAtTick']<4100]
    assert (path/'commands.jsonl').read_text()==''.join(expected)
    run.save(DOC/'data/backup.json',dict(start=4000,tick=data['tick'],observed=data['observedTicks'],
        tripsAtLoad=source['freight']['owners']['trips'],tripsAtEnd=data['ownerHaul']['trips'],commands=len(expected)))


if __name__=='__main__':
    test(Path(sys.argv[1]).resolve(),Path(sys.argv[2]).resolve())

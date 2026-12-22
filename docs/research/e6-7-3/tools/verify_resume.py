"""Возобновить D42 с последней промежуточной точки и сверить журналы."""
from pathlib import Path
import sys
from city import DOC,run
from resume import check

if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    data=check(root,'D42')
    a,b=(run.read(root/folder/'run/economy-diagnostics.json') for folder in ('D42','resume-D42'))
    assert a['community']==b['community'] and a['payments']==b['payments']
    run.save(DOC/'data/recovery.json',dict(D42=dict(**data,community=True,payments=True)))

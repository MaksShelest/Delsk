"""Два коротких контроля тождественности 1.11 после добавления кода города."""
import csv
from pathlib import Path
import sys
from city import DOC,run


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    checks={}
    for arm in 'AB':
        key=arm+'42'
        interval=key+'-1000'
        folder=root/interval
        if not folder.exists():
            run.run(root,interval)
        original=root/key/'run'
        with (original/'metrics.csv').open() as stream:
            expected=next(r['state_hash'] for r in csv.DictReader(stream) if r['tick']=='1000')
        actual=run.read(folder/'run/summary.json')['stateHash']
        assert expected==actual
        for file in ('commands.jsonl','ledger.jsonl','events.jsonl','commerce.jsonl'):
            prefix=(folder/'run'/file).read_bytes()
            with (original/file).open('rb') as stream:
                assert stream.read(len(prefix))==prefix,file
        checks[key]=dict(tick=1000,state=actual,prefix=True)
    run.save(DOC/'data/compatibility.json',checks)

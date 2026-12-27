"""Сверка при разной частоте снимков. Все распакованные ходы, включая проекцию."""
import argparse
import hashlib
from pathlib import Path
from portfolio import read
from compare import digest
from proof import save
from research_decision_archive import Archive


def measure(path):
    with Archive(path/'decisions.dag.zip') as archive:
        h=hashlib.sha256()
        for i in range(len(archive.rows)):
            for part in archive.chunks(i):
                h.update(part)
        return h.hexdigest(),len(archive.rows)


def compare(first,second,output):
    rows=[]
    for src in (first,second):
        path=src/'run'
        snapshot=read(path/'summary.json')
        assert snapshot['status']=='succeeded'
        logical,turns=measure(path)
        print(src.name,turns,logical,flush=True)
        rows.append(dict(world=src.name,tick=snapshot['tick'],state=snapshot['stateHash'],
                    memory=snapshot['controllerStateHash'],turns=turns,logical=logical,
                    **{n:digest(path/n) for n in ('scenario.json','controllers.json','commands.jsonl',
                        'events.jsonl','ledger.jsonl','final-state.json','economy-diagnostics.json',
                        'decision-journal.jsonl','decision-journal.meta.json','decisions.dag.zip')}))
    save(output,rows)
    for k in rows[0]:
        if k not in ('world','decisions.dag.zip'):
            assert rows[0][k]==rows[1][k],k


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('first',type=Path)
    parser.add_argument('second',type=Path)
    parser.add_argument('output',type=Path)
    args=parser.parse_args()
    compare(args.first,args.second,args.output)

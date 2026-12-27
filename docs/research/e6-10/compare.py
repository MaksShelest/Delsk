"""Сверка двух каталогов исследования, в том числе после --load."""
import argparse
import hashlib
import json
import zipfile

from pathlib import Path

from study import open_data, read, write


def compare_archive(first, second):
    # При наличии дополнительного снимка 3D индекс включает пустой хвост
    # узлов измерителей. Важны все корни, наблюдаемые данные и порядок.
    with zipfile.ZipFile(first) as x, zipfile.ZipFile(second) as y:
        left, right = [json.loads(z.read('index.json')) for z in (x,y)]
        a, b = left.pop('nodes'), right.pop('nodes')
        assert left == right, 'Изменился индекс ходов'
        page = left['nodePage']
        for start in range(0,len(left['rows']),left['turnPage']):
            name = 'turns/'+str(start//left['turnPage'])
            assert x.read(name) == y.read(name), name
        for start in range(0,max(a,b),page):
            name = 'nodes/'+str(start//page)
            l = x.read(name) if start<a else b'[]'
            r = y.read(name) if start<b else b'[]'
            if l!=r:
                u,v = json.loads(l),json.loads(r)
                assert u+[None]*(page-len(u)) == v+[None]*(page-len(v)), name
        print(len(left['rows']), 'ходов совпало, узлов в индексах',a,b)


def digest(path):
    with open_data(path) as source:
        h = hashlib.sha256()
        while data := source.read(1024*1024):
            h.update(data)
        return h.hexdigest()


def compare_prefix(first,second,output,tick):
    """Сверка среза непрерывного запуска и завершённой на этом тике реплики."""
    expected=read(first/f'motion-{tick}.json')
    got=read(second/'run/summary.json')
    assert expected['tick']==got['tick']==tick and expected['stateHash']==got['stateHash']
    matches=[]
    for kind in ('commands','events','ledger'):
        field='submittedAtTick' if kind=='commands' else 'tick'
        # Приказ на границе будет обработан только следующим шагом.
        last=tick-1 if field=='submittedAtTick' else tick
        for folder in (first,second):
            h=hashlib.sha256()
            count=0
            with open_data(folder/'run'/(kind+'.jsonl')) as f:
                for line in f:
                    if json.loads(line)[field]>last:
                        break
                    count+=1
                    h.update(line)
            matches.append(dict(world=folder.name,file=kind,rows=count,sha256=h.hexdigest()))
    write(output,matches)
    assert all(a['sha256']==b['sha256'] for a,b in zip(matches[::2],matches[1::2]))


def compare(args):
    if args.prefix:
        return compare_prefix(args.first,args.second,args.output,args.prefix)
    a,b = args.first/'run',args.second/'run'
    x,y = read(a/'summary.json'),read(b/'summary.json')
    for key in ('tick','stateHash','controllerStateHash'):
        assert x[key]==y[key],key
    files = ['commands.jsonl','events.jsonl','ledger.jsonl','final-state.json','controllers.json',
             'scenario.json','economy-diagnostics.json','decisions.dag.zip']
    if not args.no_journal:
        files += ['decision-journal.jsonl','decision-journal.meta.json']
    matches = []
    for name in files:
        left,right = digest(a/name),digest(b/name)
        equal = left==right
        if name=='decisions.dag.zip':
            compare_archive(a/name,b/name)
        matches.append(dict(world=args.first.name, replica=args.second.name, name=name,
                            sha=left,copySha=right,equal=equal))
    write(args.output,matches)
    assert all(r['equal'] or r['name']=='decisions.dag.zip' for r in matches), [
        r['name'] for r in matches if not r['equal']]


if __name__=='__main__':
    p = argparse.ArgumentParser()
    p.add_argument('first',type=Path)
    p.add_argument('second',type=Path)
    p.add_argument('output',type=Path)
    p.add_argument('--no-journal',action='store_true',help='Режимы или версии дневника различаются')
    p.add_argument('--prefix',type=int,help='Сравнить команды, книгу и события до указанного снимка движения')
    compare(p.parse_args())

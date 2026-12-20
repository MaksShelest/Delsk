"""Проверка логического журнала без файла развёрнутых наблюдений. Метрики RSS в Linux."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path
import time
import sys

from e61_results import read, write
from research_decision_archive import Archive, NAME


def expand(folder, table):
    with Archive(folder/NAME) as archive:
        fields = archive.index['fields']
        stats = [dict(field=name,rows=0,totalBytes=0,maxBytes=0,distinctRoots=0) for name in fields]
        roots = [set() for _ in fields]
        def observe(i,root,length):
            row = stats[i]
            row['rows'] += 1
            row['totalBytes'] += length
            row['maxBytes'] = max(length,row['maxBytes'])
            roots[i].add(root)
        digest = hashlib.sha256()
        size = 0
        for i in range(len(archive.rows)):
            if i and i % 2000 == 0:
                print(i, "из", len(archive.rows), file=sys.stderr, flush=True)
            for part in archive.chunks(i,measure=observe):
                digest.update(part)
                size += len(part)
        for i,row in enumerate(stats):
            row['distinctRoots'] = len(roots[i])
        if table:
            write(table,stats)
        return dict(turns=len(archive.rows),sha256=digest.hexdigest(),uncompressedBytes=size)


def seek(folder,first,last,actor):
    digest = hashlib.sha256()
    count = n = 0
    if (folder/NAME).exists():
        with Archive(folder/NAME) as archive:
            for i in archive.find(actor,first,last):
                raw = archive.line(i)
                digest.update(raw)
                n += len(raw)
                count += 1
    else:
        with gzip.open(folder/'decisions.jsonl.gz','rb') as lines:
            for raw in lines:
                # Поля tick и actor предшествуют observation в журнале E6.1.
                head, sep, _ = raw.partition(b',"observation":')
                row = json.loads(head+b'}' if sep else raw)
                if row['tick']>last:
                    break
                if row['tick'] >= first and row['actor']['value']==actor:
                    digest.update(raw)
                    n += len(raw)
                    count += 1
    return dict(turns=count,sha256=digest.hexdigest(),uncompressedBytes=n)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder',type=Path)
    parser.add_argument('--compare',type=Path,help='Каталог с исходным decisions-storage.json версии 1')
    parser.add_argument('--fields',type=Path)
    parser.add_argument('--range',type=int,nargs=3,metavar=('ACTOR','FIRST','LAST'))
    args = parser.parse_args()
    clock = time.perf_counter()
    if args.range:
        actor, first, last = args.range
        result = seek(args.folder,first,last,actor) | dict(actor=actor,first=first,last=last)
    else:
        result = expand(args.folder,args.fields)
    result['seconds'] = round(time.perf_counter()-clock,6)
    if Path('/proc/self/status').exists():
        result['peakKiB'] = int(next(line.split()[1] for line in Path('/proc/self/status').read_text().splitlines()
                                    if line.startswith('VmHWM:')))
    if args.compare:
        baseline = read(args.compare/'decisions-storage.json')
        assert baseline['version']==1 and all(result[k]==baseline[k] for k in ('sha256','uncompressedBytes'))
    print(json.dumps(result))

"""Размеры секций в проверенном compact JSON версии 3 без пересериализации."""
import argparse
import base64
from collections import Counter
import gzip
import io
import json
from pathlib import Path

from e61_results import read, write


def sections(path,tick):
    # Только локальные контрольные файлы E6.1 после проверки штатным загрузчиком.
    old = read(path)
    assert old['formatVersion']==3
    with gzip.GzipFile(fileobj=io.BytesIO(base64.b64decode(old['payloadJson'],validate=True))) as stream:
        raw = stream.read(512*1024**2+1)
    assert len(raw) <= 512*1024**2
    source = raw.decode()
    decoder = json.JSONDecoder()
    def descend(i,context):
        assert source[i]=='{'
        while source[i]!='}':
            name,i = decoder.raw_decode(source,i+1)
            assert source[i]==':'
            i += 1
            if name in ('world','controllers','laborArchive','observationArchive'):
                i = yield from descend(i,context+name+'.')
            else:
                start = i
                value,i = decoder.raw_decode(source,i)
                data = source[start:i].encode()
                if name=='events':
                    counter = Counter(r[3] if isinstance(r,list) else r['type'] for r in value)
                    print(tick, sorted((k,n) for k,n in counter.items() if k.startswith(
                        ('Import','Election','Ballot','Employment','Equipment','Building','VehicleAssigned',
                         'VoteChoice','WorkshopOutfit','ServiceCrew','Population','RoadCrew','LoadingPlatform'))))
                yield dict(tick=tick,field=context+name,entries=len(value) if isinstance(value,list) else None,
                           utf8=len(data),gzip1=len(gzip.compress(data,compresslevel=1,mtime=0)))
                del value, data
            assert source[i] in ',}'
        return i+1
    print(tick,len(raw))
    yield from descend(0,'')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('old',type=Path)
    parser.add_argument('out',type=Path)
    args = parser.parse_args()
    write(args.out, [*sections(args.old/'recovery.json',49000),
                     *sections(args.old/'run/world-checkpoints/t50000.checkpoint.json',50000)])

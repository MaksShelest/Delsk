"""Сквозной городской остаток. Передача между владельцами не меняет его."""
from collections import Counter
import csv
import gzip
import json
from pathlib import Path
import sys
import zipfile

from branches import save
from coverage16 import DATA


def block(read):
    buf=b''
    marker=b'"flows":'
    for chunk in json.loads(json.loads(read('recovery.json'))['payloadJson']):
        buf+=gzip.decompress(read('recovery.json.parts/'+chunk['sha256']+'.gz'))
        pos=buf.find(marker)
        if pos<0:
            buf=buf[-len(marker):]
            continue
        try:
            return json.JSONDecoder().raw_decode(buf[pos+len(marker):].decode(errors='ignore'))[0]
        except json.JSONDecodeError:
            continue
    raise ValueError('Не найдены движения запасов')


def holdings(world,tick,rows,manufactured):
    stock=Counter()
    for x in rows:
        supply=sum(x.get(k,0) for k in ('initial','imported','provincialSupplied','harvested','produced','constructionRecovered'))
        used=sum(x.get(k,0) for k in ('recipeInput','finalUse','exported','constructionInput','lost'))
        assert supply>=used
        stock[x['itemId']]=supply-used
    goods=Counter({k:q for k,q in stock.items() if k in manufactured})
    raw=stock-goods
    def top(c):
        return ' '.join(f'{item}={n}' for item,n in c.most_common(5) if n)
    return dict(world=world,tick=tick,all=stock.total(),outputs=goods.total(),excludingBoxes=goods.total()-goods['box'],
                boxes=goods['box'],others=raw.total(),outputLeaders=top(goods),otherLeaders=top(raw))


def history(folder):
    run=folder/'run'
    goods={r['outputItem'] for r in json.loads((run/'scenario.json').read_bytes())['recipes']}
    state=json.loads((run/'final-state.json').read_bytes())
    end=state['tick']
    if folder.name.startswith('N'):
        for t in range(10000,end,10000):
            with zipfile.ZipFile(folder.parent/'checkpoints'/f'{folder.name}-{t}.zip') as z:
                yield holdings(folder.name,t,block(z.read),goods)
    elif end==70000 and (folder/'recovery.json').is_file():
        assert (folder/'recovery.json.economy-t60000.json').exists()
        yield holdings(folder.name,60000,block(lambda k:(folder/k).read_bytes()),goods)
    final=holdings(folder.name,end,state['flows'],goods)
    assert final['all']==sum(x['quantity'] for i in state['inventories'] for k in ('stock','overflow') for x in i.get(k,[]))
    yield final


if __name__=='__main__':
    rows=[r for arg in sys.argv[1:] for r in history(Path(arg))]
    if (DATA/'stock.csv').exists():
        refreshed={r['world'] for r in rows}
        with (DATA/'stock.csv').open() as f:
            rows.extend(r for r in csv.DictReader(f) if r['world'] not in refreshed)
    save('stock',sorted(rows,key=lambda r:(r['world'],int(r['tick']))))

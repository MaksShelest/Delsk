"""Пересчитать таблицы из первичных результатов SupplyTests. Денежная арифметика точная."""
import argparse
import csv
from decimal import Decimal
import gzip
import json
from pathlib import Path
import shutil

DATA=Path(__file__).resolve().parent/'data'
CASES=DATA/'scenarios'
UNIT=Decimal(100)
ROAD=Decimal(800*10000*10000)


def read(path):
    return json.loads(path.read_text(encoding='utf-8'))


def raw(name):
    return read(CASES/(name+'.json'))


def save(name,rows):
    with (DATA/(name+'.csv')).open('w',encoding='utf-8',newline='') as f:
        out=csv.DictWriter(f,fieldnames=rows[0],lineterminator='\n')
        out.writeheader()
        out.writerows(rows)


def import_cases(root):
    CASES.mkdir(exist_ok=True,parents=True)
    records=[]
    for path in sorted(root.glob('*.json')):
        if path.name.startswith('replay-'):
            records.append(read(path))
        else:
            shutil.copyfile(path,CASES/path.name)
    assert len(records)==21 and len({r['hash'] for r in records})==len(records)
    text=json.dumps(records,ensure_ascii=False,separators=(',',':'))
    (DATA/'replay.json.gz').write_bytes(gzip.compress(text.encode('utf-8'),mtime=0))


def calculate():
    tapes=json.loads(gzip.decompress((DATA/'replay.json.gz').read_bytes()))
    save('replay',[dict(test=r['test'],tick=r['tick'],hash=r['hash'],commands=len(r['commands'])) for r in tapes])
    bread=[raw('bread-'+str(q)) for q in (1,50,51,83,84,100,101)]
    assert all(r['volume']==(r['n']*3+4)//5 and r['boxes']==(r['n']+49)//50 for r in bread)
    save('bread',bread)
    rows=[]
    for case,base,alternative in [('backhaul','separate','combined'),('travel-50','plain','boxed'),('travel-101','plain','boxed')]:
        data=raw(case)
        assert data[base]['units']==data[alternative]['units'] and data[base]['start']==data[alternative]['start']
        for arm in (base,alternative):
            x=data[arm]
            road=Decimal(x['road'])/ROAD/UNIT
            wage=x['wage']/UNIT
            boxes=(data.get('boxCost',0) if arm=='boxed' else 0)/UNIT
            rows.append(dict(case=case,arm=arm,**x,cells=x['distance']/Decimal(800),
                             driverCoins=wage,roadCoins=road,boxesCoins=boxes,totalCoins=wage+road+boxes))
    save('trips',rows)
    for a,b in zip(rows[::2],rows[1::2]):
        print(a['case'],a['totalCoins'],b['totalCoins'],
              {k:round(100*(1-Decimal(b[k])/Decimal(a[k])),3) for k in ('ticks','distance','totalCoins')})
    wear=raw('wear')
    timeline=[]
    for r in wear['rows']:
        row={k:v for k,v in r.items() if k!='parts'}
        for part in r['parts']:
            for key in ('stock','used','due','ticks'):
                row[part['item']+'_'+key]=part[key]
        timeline.append(row)
    assert timeline[6]['tick']-wear['due']+1==4000 and timeline[9]['tick']-wear['settled']+1==1200
    save('wear',timeline)
    assert raw('mixed')['cargo']['occupiedVolume']==100
    assert raw('expired')['travel']>0 and not raw('expired')['result']['history']
    assert raw('orders')['totalPay']==0 and raw('idle')['plant']['parts'][0]['ticks']==99500
    assert raw('queue')['cargo']['occupiedVolume']==61


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('source',type=Path,nargs='?')
    options=parser.parse_args()
    if options.source:
        import_cases(options.source)
    calculate()

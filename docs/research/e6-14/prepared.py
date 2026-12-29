"""Сводка маленьких заданных сценариев из DELSK_E6711."""
import json
from pathlib import Path
import sys
import csv


def tables(source,prefix="p5-",wood=6):
    def get(name):
        return json.loads((source/(prefix+name+'.json')).read_bytes())
    for name in ('sputnik20-single','sputnik_mini','sputnik20'):
        r=get(name)
        yield dict(test='flour',case=name,tick=r['tick'],target=r['goal'],purchaseCount=len(r['purchases']),
                   units=sum(r['purchases']),first=r['first'],starved=r['starved'],paid=r['paid']/100,
                   wages=r['wages']/100)
    r=get('shortfall')
    yield dict(test='flour',case='shortfall',target=20,local=r['local'],used=r['used'],
               imported=r['imported'],paid=r['paid']/100)
    for name,r in get('backhaul').items():
        yield dict(test='bread-steel',case=name,units=r['units'],volume=r['volume'],duration=r['ticks'],
                   trips=r['trips'],wages=r['wage']/100,distance=r['distance'])
    route=get('tours')
    for key,n in (('single',6),('combined',3)):
        r=route[key]
        units=sum(e['quantity'] for e in route['operations'] if e['type']=='RouteUnloaded')
        yield dict(test='wood',case=key,units=units,volume=wood*units,duration=r['ticks'],
                   trips=n,wages=r['driverMinor']/100,distance=r['distance'])
    refill=get('refill')
    yield dict(test='lubricant',case='target',target=10,volume=refill['deliveredVolume'],
               trips=refill['cycles'],wages=refill['totalPay']/100)
    for name in ('machinery','electronics'):
        r=get(name)
        for stage in r['stages']:
            yield dict(test=name,case=stage['step'],tick=stage['tick'],xp=stage['experience'],level=stage['level'],
                       cash=stage['cash']/100,delta=(stage['cash']-r['first'])/100,
                       gross=sum(s['amountMinor']for s in r['sales']if s['tick']<=stage['tick'])/100)
    r=get('kit')
    for i,name in enumerate(('electronics','machinery')):
        yield dict(test='kit',case=name,tick=r['tick'],ready=r['ready'],cash=r['end'][i]/100,
                   delta=(r['end'][i]-r['first'][i])/100,paymentNet=(r['end'][i]-r['before'][i])/100)


if __name__=='__main__':
    rows=list(tables(Path(sys.argv[1])))
    with (Path(__file__).parent/'data/prepared.csv').open('w',newline='')as f:
        w=csv.DictWriter(f,fieldnames=list(dict.fromkeys(k for row in rows for k in row)),lineterminator='\n')
        w.writeheader()
        w.writerows(rows)

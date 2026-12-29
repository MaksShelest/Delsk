"""Сверка состава выпуска и продаж жителям в двух длинных мирах."""
import argparse
from collections import Counter, defaultdict
from pathlib import Path
import csv
from portfolio import rows,window
from proof import save


def periods(source,world):
    data=defaultdict(Counter)
    actions={'ResidentPurchase':'resident','DurablePurchase':'resident','ConsumerImport':'households',
             'DurableImport':'households','ProductionCompleted':'units','ImportPurchased':'business',
             'MunicipalFood':'municipal','InstitutionPurchase':'municipal','InstitutionImport':'public',
             'CapitalSaleSettled':'export','ProvincialOutputPurchased':'export','KitSale':'tech'}
    for e in rows(source/'run/events.jsonl'):
        if e['type']=='ShelfChanged' and e['itemId']:
            data[window(e['tick']),e['itemId']]['shelfChanges']+=1
        channel=actions.get(e['type'])
        if channel is None:
            continue
        key=window(e['tick']),e['itemId']
        data[key][channel]+=e['quantity']
        if channel!='units':
            data[key][channel+'Minor']+=e['amountMinor']
    for (start,item),box in sorted(data.items()):
        yield dict(world=world,start=start,end=start+10000,item=item,**{k:box[k] for k in (
            'units','shelfChanges','resident','residentMinor','municipal','municipalMinor','export','exportMinor',
            'tech','techMinor','households','householdsMinor','public','publicMinor','business','businessMinor')})


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('out',type=Path)
    p.add_argument('sources',nargs='+')
    a=p.parse_args()
    control=defaultdict(dict)
    with (a.out/'periods.csv').open() as f:
        for r in csv.DictReader(f):
            control[r['world']][int(r['start'])]=r
    files=[]
    for spec in a.sources:
        key,_,folder=spec.rpartition('=')
        path=Path(folder)
        name=key or path.name
        values=list(periods(path,name))
        assert {v['start'] for v in values}==set(control[name])
        for start,row in control[name].items():
            for field in ('units','resident','municipal','export','tech','households','public','business'):
                expected=round(float(row[field])*(1 if field=='units' else 100))
                actual=sum(v[field if field=='units' else field+'Minor'] for v in values if v['start']==start)
                assert actual==expected,(name,start,field,expected,actual)
        files.extend(values)
    save(a.out/'products.csv',files)

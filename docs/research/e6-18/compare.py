"""Сравнение одинаковых отрезков. Периоды продаж (начало, конец], состояния на конец."""
import argparse
from collections import defaultdict
from pathlib import Path
from decimal import Decimal as D
from check import read,key,plus
from measure import dump

WINDOW='paid internal share resident municipal b2b export tech op capex net median top3 perMinute perActiveMinute positive producers pairs repeat payments units output load starved travel idle trips freight demand local cover otherCover pop savings treasury other otherLocal otherImported work line paused missing households business public kits bulkPaid bulkOffered jobs unemployed'.split()
RECEIPTS='sold imported residents municipality ordinary technology residentImports municipalImports ownerImports regular durable regularImport durableImport durablePaid durableAbroad needs covered'.split()
DEMO='nonfood local imports stockout dear noMoney'.split()


def read_table():
    tables={t:{key(x):x for x in read(t)} for t in ('windows','receipts','demography','availability')}
    goods=defaultdict(set)
    for x in read('consumers'):
        if int(x['localUnits'])>0:
            goods[key(x)].add(x['item'])
    timings={x['world']:x for x in read('runs')}
    def get(world,start,end):
        k=world,start,end
        data=tables['windows'][k]
        result={f:D(data[f]) for f in WINDOW}
        result['imports']=sum(D(data[c]) for c in ('households','business','public'))
        result['exports']=result['export']+result['tech']
        parts=[(world,n,min(n+10000,end)) for n in range(start,end,10000)]
        for t,fields,prefix in [('receipts',RECEIPTS+['internal'],''),
                                ('demography',DEMO,'nf_'),('availability','ordered work payroll energy enabled manual machine sole competed empty soldOut'.split(),'open_')]:
            rows=[tables[t][i] for i in parts]
            for f in fields:
                name='internalUnits' if f=='internal' else prefix+f
                assert name not in result
                result[name]=plus(rows,f)
        result['regularTypes']=D(len(set().union(*(goods[i] for i in parts))))
        domestic=result['imported']+result['internalUnits']
        if domestic:
            result['importShare']=round(100*result['imported']/domestic,3)
        result['meanPop']=round(sum(D(tables['demography'][i]['meanPop'])*(i[2]-i[1]) for i in parts)/(end-start),4)
        result['localPerResident']=round(result['local']*10000/(result['meanPop']*(end-start)),4)
        result['paidPerResident']=round(result['paid']*10000/(result['meanPop']*(end-start)),4)
        if result['line']:
            result['outputPerLine']=round(result['output']*10000/result['line'],3)
        for f,a,b in [('enabledLoad','work','open_enabled'),('starvedShare','starved','line'),
                      ('exportShare','exports','paid'),('pausedShare','paused','line'),('coverage','covered','needs'),('openLoad','open_work','open_ordered'),
                      ('nonfoodCoverage','nf_local','nf_nonfood'),('durableLocal','durable','durableImport')]:
            den=result[b]+(result[a] if f=='durableLocal' else 0)
            if den:result[f]=round(result[a]*100/den,3)
        if not start and end==int(timings[world]['ticks']):
            for f in ('cpu','seconds','peakMiB','plants','electronics','machinery','shopsUp'):
                result[f]=D(timings[world][f])
        return result
    return get


def compare(get,baseline,others,start,end):
    control=get(baseline,start,end)
    for world in others:
        values=get(world,start,end)
        for field,x in control.items():
            if field not in values:
                continue
            y=values[field]
            yield dict(control=baseline,world=world,start=start,end=end,metric=field,
                       before=x,after=y,change=y-x,percent=round((y-x)*100/abs(x),3) if x else None)


if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('out',type=Path)
    p.add_argument('series',nargs='+',help='начало-конец,контроль,вариант[,вариант]')
    a=p.parse_args()
    get=read_table()
    rows=[]
    for case in a.series:
        time,base,*others=case.split(',')
        start,end=map(int,time.split('-'))
        if not others or end<=start or start%10000:
            p.error(case)
        rows.extend(compare(get,base,others,start,end))
    dump(a.out,rows)

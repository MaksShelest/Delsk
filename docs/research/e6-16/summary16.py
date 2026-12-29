"""Итог из компактных таблиц без повторной симуляции."""
from collections import Counter
import csv
from pathlib import Path
from statistics import median

DATA=Path(__file__).parent/'data'
VERSIONS={'H42':'V14','G42':'V15','K42':'V15.1','L42':'V16','M42':'V17','N42':'V18'}


def rows(name):
    with (DATA/(name+'.csv')).open() as f:
        return list(csv.DictReader(f))


def comparison():
    windows=rows('windows')
    products=rows('productivity')
    owners=rows('owners')
    city=rows('coverage')
    for start in (0,60000):
        for world,gen in VERSIONS.items():
            def at(records):
                return [x for x in records if x['world']==world and int(x['start'])==start and int(x['end'])==70000]
            w,=at(windows)
            p,=at(products)
            a=at(owners)
            assert len(a)==11 and all(abs(sum(float(x[k]) for x in a)-float(w[k]))<.01
                                      for k in ('paid','operating','after','b2b','investment'))
            assert abs(sum(float(w[k]) for k in ('resident','municipal','b2b','export'))+float(p['tech'])-float(w['paid']))<.01
            ordered=sorted(float(x['operating']) for x in a)
            rest=sorted(a,key=lambda x:float(x['load']))[1:]
            coverage={x['bread']:x['pct'] for x in at(city)}
            if coverage:
                assert abs(float(coverage['1'])-float(w['localPct']))<.002
            yield dict(generation=gen,world=world,start=start,end=70000,
                       **{k:w[k] for k in ('paid','internal','share','resident','municipal','b2b','business','export',
                                          'operating','investment','after','perMinute','units','plants','load','noInputs',
                                          'travelPct','automaticPct','residents','localPct','b2bUnits','trades')},
                       **{k:p[k] for k in ('tech','pairs','sold')},withoutBread=coverage.get('0',''),
                       median=median(ordered),positive=sum(x>0 for x in ordered),negative=sum(x<0 for x in ordered),
                       afterPositive=sum(float(x['after'])>0 for x in a),top2Pct=round(sum(ordered[-2:])*100/sum(ordered),3),
                       idlePct=round(float(w['idle'])*100/11/(70000-start),3),
                       omitLeastLoaded=next(x['actor'] for x in a if x not in rest),
                       travelOther10=round(sum(float(x['travel']) for x in rest)/10,3),
                       travelWithout2=round(sum(float(x['travel']) for x in a if x['actor']!='2')/10,3))


def reconcile():
    for world in ('N42','N100','N101'):
        def select(name):
            return [x for x in rows(name) if x['world']==world]
        flows=select('flows')
        periods=select('periods')
        kits=select('kits')
        def total(group,k):
            return sum(int(x[k]) for x in group)
        assert total(flows,'made')==total(periods,'units')
        assert total(flows,'residentMinor')==sum(round(float(x['resident'])*100) for x in periods)
        assert total(flows,'lateResidentMinor')==round(float(periods[-1]['resident'])*100)
        assert total(flows,'sold')==total(flows,'bought')==total(periods,'b2bUnits')
        assert total(flows,'kit')==total(kits,'units')
        assert sum(float(x['gross']) for x in kits)==sum(float(x['tech']) for x in periods)
        for start in (0,60000) if world=='N42' else (0,):
            pairs=Counter()
            for x in select('b2b-by-pair'):
                assert x['seller']!=x['buyer']
                if int(x['start'])>=start:
                    pairs[x['seller'],x['buyer']]+=int(x['minor'])
            assert pairs.total()==sum(round(float(x['b2b'])*100) for x in periods if int(x['start'])>=start)
            print(world,start,len(pairs),pairs.total()/100)
        print(world,'комплектов',len(kits),'единиц',total(kits,'units'))


if __name__=='__main__':
    reconcile()
    data=list(comparison())
    with (DATA/'comparison.csv').open('w',newline='') as f:
        writer=csv.DictWriter(f,list(data[0]),lineterminator='\n')
        writer.writeheader()
        writer.writerows(data)

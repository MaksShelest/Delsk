"""Проверки временных рядов и независимый подсчёт дополнительного выпуска."""
from collections import Counter, defaultdict
from pathlib import Path
import sys
from compare import DOC, OLD, rows, write


def enrich(out):
    def data(table):return rows(out/(table+'.csv'))
    def by(field,rows):
        result=defaultdict(list)
        for r in rows:result[(r['series'],r['world'],r[field])].append(r)
        return result
    series=data('worlds')
    active=by('end',data('activity'))
    buildings=by('actor',data('development'))
    parent={(r['series'],r['world'],r['line']):r['plant'] for r in data('workshops')}
    output=by('actor',data('production'))
    checkpoints=by('tick',data('expansion'))
    positions=by('tick',data('owner_periods'))
    aggregate=by('end',data('periods'))
    cycles=by('end',data('operations'))
    owners=by('actor',data('owners'))
    tall=[]
    people=[]
    additional=[]
    for r in series:
        s,w,end=r['series'],r['world'],int(r['ticks'])
        if end<6000:continue
        opened=defaultdict(list)
        for actor in map(str,range(1,11)):
            cohort=owners[s,w,actor][0]['sector']
            for record in buildings[s,w,actor]:
                if record['event']=='BuildingConstructed' and record['kind'] not in ('shop','warehouse'):
                    opened[actor].append(record)
            for i,b in enumerate(opened[actor]):
                done=[p for p in output[s,w,actor] if parent[s,w,p['line']]==b['id']]
                additional.append(dict(series=s,world=w,actor=actor,sector=cohort,number=i+1,
                    tick=b['tick'],type=b['kind'],building=b['id'],elapsed=end-int(b['tick']),
                    products=sorted({p['item'] for p in done}),units=sum(int(p['units']) for p in done),
                    batches=sum(int(p['batches']) for p in done)))
        assert sum(int(x['units']) for x in additional if x['series']==s and x['world']==w)==int(r['output']),w
        previous=Counter()
        total=Counter()
        for tick in range(6000,end+1,6000):
            key=(s,w,str(tick))
            current=aggregate[key][0]
            for k in ('npc','internal','exports','b2b','operating','after','recurring','units'):
                total[k]+=float(current[k])
            stocks={p['actor']:p for p in checkpoints[key]}
            assert len(stocks)==10
            a=active[key][0]
            assert int(a['plants'])==sum(int(p['plants']) for p in stocks.values())
            assert int(a['multi'])==sum(int(p['plants'])>1 for p in stocks.values())
            ops={o['actor']:o for o in cycles[key]}
            total_window=Counter()
            for p in positions[key]:
                actor=p['actor']
                flow=ops[actor]
                def change(k):
                    value=round(float(p[k])-previous[actor,k],2)
                    previous[actor,k]=float(p[k])
                    total_window[k]+=value
                    return value
                people.append(dict(series=s,world=w,end=tick,actor=actor,
                    plants=stocks[actor]['plants'],sectors=stocks[actor]['sectors'],
                    output=flow['outputUnits'],personal=int(current['span'])-int(flow['ownerIdleTicks']),
                    localMinor=flow['internalSalesMinor'],exportMinor=flow['externalSalesMinor'],
                    operating=change('operating'),invested=change('invested'),after=change('after'),
                    accumulated=p['after']))
            for k in ('operating','after'):assert abs(total_window[k]-float(current[k]))<0.01
            tall.append(dict(current,plants=a['plants'],multi=a['multi'],activeLast1000=a['active'],
                noSaleLast1000=a['noSale'],typesLast1000=a['produced'],localLast1000=a['local'],
                third=sum(int(p['plants'])>2 for p in stocks.values()),
                moves=sum(int(i['trips']) for i in ops.values())))
        for k,ref in [('npc','npc'),('internal','internal'),('exports','exports'),('b2b','b2b'),
                      ('operating','beforeInvestment'),('after','afterInvestment'),('recurring','recurring'),('units','output')]:
            assert abs(float(r[ref])-total[k])<0.01,(w,k,r[ref],total[k])
    write(out/'plant_output.csv',additional)
    write(out/'progress.csv',tall)
    write(out/'paths.csv',people)


if __name__=='__main__':enrich(Path(sys.argv[1]) if len(sys.argv)>1 else DOC/'data')

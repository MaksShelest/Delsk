"""Итоги по опубликованным CSV. Не читает большие журналы и не запускает симуляцию."""
from collections import Counter, defaultdict
from statistics import median, mean
import csv
import json
from measure_series import DATA, table, run


def value(cell):
    if not cell:
        return None
    try:
        return json.loads(cell)
    except ValueError:
        return cell


def rows(name):
    with (DATA/(name+'.csv')).open() as f:
        return [{k:value(x) for k,x in row.items()} for row in csv.DictReader(f)]


def ratio(a,b,scale=1):
    return round(scale*a/b,4) if b else None


def total(records):
    out=Counter()
    for r in records:
        out.update({k:v for k,v in r.items() if isinstance(v,(int,float))})
    return out


def logistics(h):
    fields={'emptyPct':('empty','distance',100),'loadPct':('work','potential',100),
            'startPct':('volume','capacity',100),'lot':('units','loadedLegs',1),
            'tasksPerTrip':('tasks','trips',1),'smallPct':('small','loadedLegs',100),
            'multiPct':('combined','trips',100),'returnsPct':('emptyReturns','trips',100)}
    return {k:ratio(h[x],h[y],s) for k,(x,y,s) in fields.items()}


def build():
    raw={name:rows(name) for name in ('worlds','commerce','logistics','performance','adaptive','sectors','pairs')}
    at={name:{r['run']:r for r in raw[name]} for name in raw if name not in ('sectors','pairs')}
    seeds=run.PLAN['seeds']
    keys=[x+str(seed) for x in 'ABCDEF' for seed in seeds]+['G73129']
    assert set(keys)==set(at['worlds'])==set(at['commerce'])
    output=defaultdict(list)
    for k in keys:
        w,c=at['worlds'][k],at['commerce'][k]
        pairs=[p for p in raw['pairs'] if p['run']==k]
        inter=[p for p in pairs if p['source']!=p['destination']]
        for links,u,m in [(pairs,'units','local'),(inter,'interUnits','interMinor')]:
            assert sum(p['shelfHanded']+p['delivered'] for p in links)==w[u],(k,u)
            assert sum(p['shopMinor']+p['deliveryMinor'] for p in links)==w[m],(k,m)
        assert c['fulfilled']+c['breached']<=c['contracts']<=c['fulfilled']+c['active']+c['breached']
        c['openOrders']=c['contracts']-c['fulfilled']-c['breached']
        w['otherUnits']=sum(p['shelfHanded']+p['delivered'] for p in inter if p['item']!='stone')
        w['inputPct']=ratio(w['noInput'],w['lineTicks'],100)
        if k in at['logistics']:
            h=at['logistics'][k]
            assert h['combined']<=h['trips'] and h['empty']<=h['distance']
            w.update(logistics(h),tickMs=at['performance'][k]['tickMs'])
    assert at['adaptive']['G73129']['combined']==0
    assert sum(at['commerce'][k]['fulfilled'] for k in keys if k[0] in 'BE')==186
    for letters in ['A','B','C','D','E','F','AD','BE','CF','G']:
        def select(name):
            return [x for x in raw[name] if x['run'][0] in letters]
        worlds=select('worlds')
        w,c,h,a=map(lambda n:total(select(n)),('worlds','commerce','logistics','adaptive'))
        records=[x for x in select('performance') if x['run'] in at['logistics']]
        group=dict(group=letters,n=len(worlds))
        for key in ('production','paid','operating','investment','after','capital','bottom8','importUnits','imports',
                    'travel','noInput','lineTicks','advanced','machines','machineUnits','local','sourcing','units',
                    'shelfUnits','interUnits','interMinor','otherUnits','interPairs','repeated','exportUnits','exports'):
            group[key]=w[key]
        group.update(median=median(x['median'] for x in worlds),inputPct=ratio(w['noInput'],w['lineTicks'],100))
        for key in ('requests','responses','counters','contracts','fulfilled','breached','openOrders','repeats','shopOrders',
                    'shopPaidMinor','delivered','paidMinor','later','onTime'):
            group[key]=c[key]
        group.update(withoutRequest=c['shopOrders'] if letters in ('A','D','AD') else c['withoutRequest'],
                     shelfTurns=ratio(a['shelfSold'],a['shelfUnitTicks'],6000),
                     fulfillmentPct=ratio(c['fulfilled'],c['contracts'],100))
        output['groups'].append(group)
        output['haul-groups'].append(dict(group=letters,n=len(records),**h,**logistics(h)))
        output['timing'].append(dict(group=letters,n=len(records),**{key:mean(p[key] for p in records)
            for key in records[0] if key!='run'}))
        if letters not in ('AD','BE','CF'):
            continue
        for sector in sorted({s['id'] for s in select('sectors')}):
            output['industries'].append(dict(group=letters,sector=sector,
                **total(x for x in select('sectors') if x['id']==sector)))
        for dim in ('item','source','destination'):
            for label in sorted({r[dim] for r in select('pairs')}):
                all_links=[x for x in select('pairs') if x[dim]==label]
                inter=[x for x in all_links if x['source']!=x['destination']]
                def summarize(links):
                    t=total(links)
                    return t['shelfHanded']+t['delivered'],t['shopMinor']+t['deliveryMinor']
                v,m=summarize(all_links)
                u,z=summarize(inter)
                if v or m:
                    output['trade'].append(dict(group=letters,by=dim,label=label,units=v,paid=m,inter=u,interMinor=z,
                        shelf=total(inter)['shelfHanded'],contracts=total(inter)['delivered']))
    indicators=('production','paid','operating','after','capital','median','bottom8','imports','interUnits',
                'otherUnits','interMinor','inputPct','tickMs','emptyPct','loadPct','multiPct','tasksPerTrip','lot')
    for before,after in [('A','B'),('D','E'),('A','C'),('D','F'),('B','C'),('E','F'),('BE','CF'),('AD','CF')]:
        pairs=[(at['worlds'][x+str(s)],at['worlds'][y+str(s)]) for x,y in zip(before,after) for s in seeds]
        for field in indicators:
            series=[(a[field],b[field]) for a,b in pairs if a.get(field) is not None and b.get(field) is not None]
            first,last=zip(*series)
            direction=-1 if field in ('imports','inputPct','tickMs','emptyPct') else 1
            delta=[(v-u)*direction for u,v in series]
            output['paired'].append(dict(base=before,policy=after,metric=field,n=len(series),
                meanBefore=mean(first),meanAfter=mean(last),medianBefore=median(first),medianAfter=median(last),
                deltaPct=ratio(sum(last)-sum(first),abs(sum(first)),100),
                better=sum(x>0 for x in delta),tied=delta.count(0),worse=sum(x<0 for x in delta)))
    for name,records in output.items():
        table(DATA/(name+'.csv'),records)


if __name__=='__main__':
    build()

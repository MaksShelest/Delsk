"""Парные контроли, группировка и проверка воспроизводимости контролей E6.6."""
from collections import Counter
from statistics import median, mean
from measure import DOC, read, table
import csv
import json

root=DOC/'data'


def value(text):
    if not text:
        return None
    try:
        return json.loads(text)
    except ValueError:
        return text


def rows(name):
    with (root/(name+'.csv')).open() as f:
        return [{k:value(x) for k,x in row.items()} for row in csv.DictReader(f)]


worlds,performance,talks=[{r['run']:r for r in rows(name)} for name in ('worlds','performance','commerce')]
individual=rows('talks')
sectors=rows('sectors')
runs=read(root/'runs.json')['worlds']
past=read(DOC.parent/'e6-6/data/runs.json')
legacy=read(DOC.parent/'e6-5/data/final/runs.json')
for k in worlds:
    if k[0] in 'AB':
        v=past[k.replace('B','G')]
        sources=[v]
        if k in ('A42','A41719'):
            sources.append(legacy['D'+k[1:]])
        for source in sources:
            assert all(runs[k][f]==source[f] for f in ('state','controller','roster'))
            for file in ('commands.jsonl','ledger.jsonl','events.jsonl','scenario.json','economy-profile.json','opening.json'):
                assert runs[k]['hashes'][file]==source['hashes'][file],(k,file)


def pooled(rows):
    z={}
    for k in rows[0]:
        items=[x[k] for x in rows if x.get(k) is not None]
        if not items:
            continue
        if isinstance(items[0],dict):
            c=Counter()
            for item in items:
                c.update(item)
            z[k]=dict(c)
        elif isinstance(items[0],list):
            z[k]=sorted(set().union(*items))
        elif isinstance(items[0],(float,int)):
            z[k]=sum(items)
    return z


def aggregate(label,keys):
    m=[worlds[k] for k in keys]
    g=pooled(m)
    c=pooled([talks[k] for k in keys])
    p=[performance[k] for k in keys]
    measures={k:mean(r[k] for r in p) for k in p[0] if k!='run'}
    data=[t for t in individual if t['run'] in keys]
    for k in ('meanDelivery','meanResponse','preorderPct','shelfPct','withoutInputs'):
        c.pop(k,None)
    responses=[t['response'] for t in data if t['response'] is not None]
    c['meanResponse']=mean(responses) if responses else None
    periods=[t['end']-t['accepted'] for t in data if t['status']=='Fulfilled']
    c['meanDelivery']=mean(periods) if periods else None
    c['preorderPct']=100*c['delivered']/g['units'] if g['units'] else 0
    g.update(median=median(x['median'] for x in m),workPct=100*g['advanced']/g['lineTicks'],
             idlePct=100*g['noInput']/g['lineTicks'],foodPct=100*g['food']/g['requested'],
             emptyPct=mean(x['emptyPct'] for x in m))
    return dict(group=label,n=len(keys),**g,**c,**measures)


groups=[]
industry=[]
for arm in ('A','B','C','D','E','B2','D2'):
    keys=[k for k in worlds if k[0]==arm[0] and (len(arm)==1 or k[1:] in ('42','41719'))]
    g=aggregate(arm,keys)
    groups.append(g)
    if len(arm)==1:
        for i in sorted({s['id'] for s in sectors}):
            entries=[r for r in sectors if r['run'] in keys and r['id']==i]
            industry.append(dict(group=arm,industry=i,**pooled(entries)))
table(root/'groups.csv',groups)
table(root/'industries.csv',industry)
delta=[]
for k in worlds:
    ref={'C':'A','D':'B','E':'B'}.get(k[0])
    if not ref:
        continue
    base=ref+k[1:]
    z,x=worlds[k],worlds[base]
    delta.append(dict(run=k,control=base,**{f:z[f]-x[f] for f in ('imports','importUnits','noInput','lineTicks',
        'sourcing','production','paid','operating','operating8','capital','interUnits','interMinor','food','treasury')},
        idlePoints=100*(z['noInput']/z['lineTicks']-x['noInput']/x['lineTicks'])))
table(root/'changes.csv',delta)
for k in ('operating','capital','imports','interUnits','idlePct','foodPct','requests','fulfilled','breached','delivered'):
    print(k,[round(g[k],2) for g in groups])

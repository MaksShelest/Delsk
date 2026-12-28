"""Сопоставимые показатели на жителя, структура импорта и сравнение скорости."""
from argparse import ArgumentParser
from collections import Counter
import csv
from pathlib import Path
from statistics import median

DATA=Path(__file__).parent/'data'
REF=DATA.parent.parent/'e6-14/data'
CATEGORIES={
    'resources':'wood grain stone iron_ore copper_ore sand beet milk limestone oil coal quartz bauxite',
    'materials':'coke soda cement bitumen plank steel copper gravel wire beam steel_sheet glass concrete asphalt plastic aluminum',
    'food':'flour sugar bread cheese curd cream pastry',
    'repairs':'spare lubricant',
    'industry':'motor conveyor chip board controller electronics prochip drive',
    'other':'box furniture window'}
GROUP={item:name for name,items in CATEGORIES.items() for item in items.split()}


def load(root,name):
    with (root/(name+'.csv')).open() as f:
        return list(csv.DictReader(f))


def write(name,rows):
    with (DATA/(name+'.csv')).open('w',newline='') as f:
        writer=csv.DictWriter(f,list(rows[0]),lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def supplement(world,folder):
    def get(name,start=0):
        return [r for r in load(folder,name) if r['world']==world and int(r['start'])>=start]
    result=[]
    speed=get('speed')
    assert len(speed)==7
    for t in (0,60000):
        p,c=get('periods',t),get('city',t)
        assert len(p)==len(c)==(70000-t)//10000
        mean=sum(int(r['populationTicks']) for r in c)/(70000-t)
        def total(key):
            return sum(round(100*float(r[key])) for r in p)/100
        assert abs(total('imports')-sum(total(k) for k in ('households','business','public')))<.01
        result.append(dict(world=world,start=t,meanPopulation=round(mean,3),
            households=total('households'),municipal=total('public'),business=total('business'),
            allImports=total('imports'),**{k+'PerResident':round(total(k)/mean,3)
            for k in ('paid','operating','resident','b2b','units','business')},
            incomeMinute=round(total('operating')*60/(70000-t),3),
            treasury=c[-1]['treasury'],jobless=c[-1]['jobless']))
    return result,speed


def verify(cash,owners,windows):
    def key(r):
        return r['world'],r['start'],r['actor']
    by={key(r):r for r in cash}
    assert len(by)==len(cash)==len(owners)==110
    for m in owners:
        r=by[key(m)]
        for a,b in [('b2b','b2b'),('operating','operating'),('investment','investment'),
                    ('purchases','bought'),('links','customers'),('units','output')]:
            assert float(m[b])==float(r[a]),(m,r)
        assert abs(sum(float(r[k])for k in ('resident','municipal','export','tech','b2b'))-float(m['paid']))<.01
    for w in windows:
        if w['end']!='70000':
            continue
        rows=[r for r in cash if r['world']==w['world'] and w['start']==r['start']]
        for metric,field in [('imports','business'),('resident','resident'),('municipal','municipal'),('export','export'),
                             ('noSpace','noSpaceTicks'),('noInputs','noInputsTicks'),('units','units')]:
            assert abs(sum(float(x[metric])for x in rows)-float(w[field]))<.01,(metric,w)
    for w in load(DATA,'structure'):
        rows=[r for r in cash if r['world']==w['world'] and w['start']==r['start']]
        for category in CATEGORIES:
            assert sum(round(float(r[category])*100) for r in rows)==round(float(w[category])*100), (w,category)
    print('Проверены 110 строк по собственникам и 60 сумм по категориям импорта')


def imports(data):
    grouped=Counter()
    for r in load(data,'supply'):
        n=round(float(r['cost'])*100)
        if n:
            grouped[r['world'],r['start'],GROUP[r['item']]]+=n
    for w in load(data,'windows'):
        if w['end']!='70000':
            continue
        n=round(100*float(w['business']))
        parts={g:grouped[w['world'],w['start'],g]/100 for g in CATEGORIES}
        assert round(100*sum(parts.values()))==n
        x=[r for r in load(data,'owners') if (r['world'],r['start'])==(w['world'],w['start'])]
        op=[float(r['operating']) for r in x]
        after=[float(r['after']) for r in x]
        assert len(x)==11
        yield dict(world=w['world'],start=w['start'],**parts,business=n/100,medianIncome=median(op),
            medianAfter=median(after),negative=sum(v<0 for v in after),minIncome=min(op),
            top3Pct=round(sum(sorted(op)[-3:])*100/sum(op),3))


if __name__=='__main__':
    cli=ArgumentParser()
    cli.add_argument('--k',type=Path)
    cli.add_argument('--l',type=Path)
    cli.add_argument('--m',type=Path)
    a=cli.parse_args()
    roots={'H42':REF.parent.parent/'e6-12/data','G42':REF.parent.parent/'e6-13/data',
           'K42':a.k,'L42':a.l,'M42':a.m}
    output=[]
    speed=[]
    for world,folder in roots.items():
        if world=='M42' and not folder:
            continue
        if folder:
            personal,cpu=supplement(world,folder)
            output+=personal
            speed+=cpu
        else:
            output.extend(r for r in load(DATA,'population') if r['world']==world)
            speed.extend(r for r in load(DATA,'performance') if r['world']==world)
    write('population',output)
    write('performance',speed)
    write('structure',list(imports(DATA if a.m else REF)))
    if a.m:
        verify(load(DATA,'accounting'),load(DATA,'owners'),load(DATA,'windows'))

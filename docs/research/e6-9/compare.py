"""Объединение выгрузок analyze.py и контрольных строк E6.8.1. Запускать после завершения всех миров."""
import csv
from collections import defaultdict, Counter
import json
from pathlib import Path
import statistics
import sys

DOC=Path(__file__).resolve().parent
OLD=DOC.parent/'e6-8-1'/'data'
sys.path.insert(0,str(DOC.parent/'e6-7-12'))
from evidence import write


def rows(p):
    with p.open(encoding='utf-8-sig') as stream:
        return list(csv.DictReader(stream))


def merge(root,out):
    out.mkdir(exist_ok=True,parents=True)
    data=defaultdict(list)
    manifest=[]
    for path in sorted(root.glob('trial*/*/protocol.json')):
        batch=path.parent.parent.name
        for record in json.loads(path.read_text()):
            manifest.append(dict(series=batch,**record))
        for table in sorted(path.parent.glob('*.csv')):
            data[table.stem].extend(dict(series=batch,**r) for r in rows(table))
    for name,table in data.items():
        write(out/(name+'.csv'),table)
    (out/'protocol.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n')
    assert all('failed' not in case for case in manifest)
    assert len({(r['series'],r['world']) for r in data['worlds']})==len(manifest)
    assert all(int(r['error'])==0 for r in data['goods'])
    assert all(not float(r['moneyError']) for r in data['worlds'])
    return data


def comparison(data,out):
    personal=Counter()
    for r in rows(OLD/'owners.csv'):
        personal[r['world']]+=int(r['personalTicks'])
    control=[]
    for r in rows(OLD/'worlds.csv'):
        if r['arm'] not in ('A','C') or r['ticks']!='6000':continue
        name='V9E' if r['arm']=='A' else 'V10'
        control.append(dict(r,series='e6-8-1',variant=name,busy=personal[r['world']],
            positions=0,activePorters=0,porterTrips=0,delegated=0,regional=0,beforeRegion=r['recurring']))
    experiments=[]
    for r in data['worlds']:
        if r['ticks']!='6000':continue
        name='pilot' if r['series']=='trial1' and r['arm']=='D' else ('holdout' if r['seed']=='307' else r['arm'])
        experiments.append(dict(r,variant=name))
    all_rows=control+experiments
    write(out/'paired.csv',all_rows)
    averages=[]
    for v in ['V9E','V10','W','B','K','C','pilot','D','E','F','G','S','H','R','T','I','N','J']:
        cases=[r for r in all_rows if r['variant']==v]
        if not cases:continue
        seeds=sorted(int(r['seed']) for r in cases)
        assert len(set(seeds))==len(seeds)
        paired=[r for r in control if r['variant']=='V10' and int(r['seed']) in seeds]
        assert len(paired)==len(cases)
        def mean(group,k):return statistics.mean(float(r[k]) for r in group)
        aggregate=dict(variant=v,n=len(seeds),seeds=seeds)
        for k in cases[0]:
            if k in ('world','series','arm','seed','mode','map','variant'):continue
            if all(str(c.get(k,'')) for c in cases):
                aggregate[k]=round(mean(cases,k),4)
        for k in ('npc','fixed','internal','exports','b2b','coverage','local','load','output','busy',
                  'afterInvestment','recurring','cpu','net','private','plants','second'):
            aggregate['vsV10_'+k]=round(mean(cases,k)-mean(paired,k),4)
        averages.append(aggregate)
    write(out/'averages.csv',averages)
    sectors=[]
    historical=rows(OLD/'owners.csv')
    for avg in averages:
        v=avg['variant']
        if v not in ('V9E','V10','I','D','J','N'): continue
        selected=[c for c in all_rows if c['variant']==v]
        ids={(c['series'],c['world']) for c in selected}
        groups=defaultdict(list)
        for r in historical+data['owners']:
            if (r.get('series','e6-8-1'),r['world']) in ids:
                groups[r['sector']].append(r)
        for key,group in sorted(groups.items()):
            sectors.append(dict(variant=v,sector=key,n=len(group),
                **{k:round(mean(group,k)/100,3) for k in ('beforeInvestment','investment','afterInvestment')},
                personalTicks=round(mean(group,'personalTicks'),2),positive=sum(float(r['afterInvestment'])>0 for r in group)))
    write(out/'cohorts.csv',sectors)
    for row in averages:
        print(row['variant'],row['n'],*[round(row[k],2) for k in ('npc','internal','b2b','coverage','local','load','second','afterInvestment','busy')])


if __name__=='__main__':
    out=Path(sys.argv[2]) if len(sys.argv)>2 else DOC/'data'
    comparison(merge(Path(sys.argv[1]),out),out)

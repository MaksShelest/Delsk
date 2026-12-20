"""Сверка экономических ZIP на общем срезе. Не достраивает отсутствующие строки."""
import argparse
import csv
import hashlib
import io
import json
from collections import Counter
from pathlib import Path
from statistics import median
import zipfile


def extract(path):
    with zipfile.ZipFile(path) as archive:
        assert archive.testzip() is None
        def rows(name):
            with io.TextIOWrapper(archive.open(name+'.csv'),encoding='utf-8-sig') as source:
                yield from csv.DictReader(source)
        m = json.loads(archive.read('manifest.json'))
        cfg = json.loads(archive.read('settings.json'))
        values = {int(r['tick']):json.loads(r['values']) for r in rows('economy')}
        summary = {k:m[k] for k in ('status','tick','target','configHash','commitVerified','industryState')}
        summary.update(sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                       start=next(s for s in archive.read('report.md').decode().splitlines() if 'tract' in s),
                       lastSample=max(values),samples=len(values),design=cfg['design'],
                       controllers=[c['kind'] for c in cfg['controllers']])
        if 'agents.csv' in archive.namelist() and m['industryState']=='ready':
            reasons = Counter()
            ticks = 0
            for actor in rows('agents'):
                reasons.update(json.loads(actor['idleTicksByReason']))
                ticks += int(actor['workshopTicks'])
            causes = Counter()
            for row in rows('production'):
                causes.update(json.loads(row['idleCauses']))
            boxes = {}
            for x in rows('availability'):
                if x['item']=='box' and int(x['tick'])>=5500 and x['actor'] in ('1','4'):
                    assert boxes.setdefault(x['tick'],int(x['importUnits']))==int(x['importUnits'])
            summary.update(lineTicks=ticks,idle=reasons,causes=causes,boxSamples=len(boxes),
                           boxesAvailable=sum(q>0 for q in boxes.values()))
        return cfg, values, summary


def main(files,root):
    worlds = [extract(Path(p)) for p in files]
    worlds.sort(key=lambda t:t[2]['lastSample'],reverse=True)
    (a,x,first),(b,y,second) = worlds
    end = max(x.keys() & y.keys())
    checks = {k:a[k]==b[k] for k in a}
    checks['controllerSettings'] = [c['settings'] for c in a['controllers']]==[c['settings'] for c in b['controllers']]
    checks['t0'] = x[0]==y[0]
    for _,data,info in worlds:
        s = data[end]
        capital = [p['capitalMinor'] for p in s['participants']]
        info.update({k:s[k] for k in ('cityCapitalMinor','treasuryBalanceMinor','produced','harvested',
                                     'population','employed','unemployed','potentialCapacity','fundedVacancies')})
        info.update(capital=capital,owners=sum(capital),median=median(capital),
                    cash=[p['cashMinor'] for p in s['participants']],
                    populationRange=[min(row['population'] for row in data.values()),max(row['population'] for row in data.values())],
                    levels=[p['maximumProductionLevel'] for p in s['participants']],
                    lateReasons=[Counter(row['participants'][i]['reason'] for t,row in data.items() if 27000<=t<=end)
                                 for i in range(len(capital))])
    if root:
        fields = ('produced','harvested','cityCapitalMinor','treasuryBalanceMinor','population',
                  'employed','participants','potentialCapacity','fundedVacancies')
        for key,(_,data,info) in zip(('R1','R2'),worlds):
            path = root/key/'run'/'economy-samples.jsonl'
            common = [s for s in map(json.loads,path.read_text().splitlines()) if s['tick'] in data]
            count = sum(all(data[s['tick']][k]==s[k] for k in fields) for s in common)
            info['control'] = dict(run=key,shared=len(common),matched=count,fields=fields)
    print(json.dumps(dict(commonTick=end,equal=checks,labor=a['labor'],
                          sectors=[p['industryId'] for p in a['startingSpecializationRoster']],
                          V1=first,V2=second),indent=2,ensure_ascii=False))


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('files',nargs=2,type=Path)
    parser.add_argument('--root',type=Path)
    args=parser.parse_args()
    main(args.files,args.root)

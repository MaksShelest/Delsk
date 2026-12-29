"""Сводки смет Runner и фактические результаты направленных проверок."""
import argparse, csv, gzip, hashlib, json, os, subprocess, tempfile
from pathlib import Path
from statistics import mean
from measure import DOC, read, rows, write

DATA=DOC/'data'
VARIANTS={'before':'real-v1-16','P1':'real-v1-17-p1','P2':'real-v1-17-p2',
          'P3':'real-v1-17-p3','after':'real-v1-17','H':'real-v1-17-h'}


def programs():
    # Только выборка из смет движка. При отсутствии сбыта оставляем пустую ячейку.
    result=[]
    for label in ('before','after'):
        with gzip.open(DATA/f'recipes_{label}.csv.gz','rt') as stream:
            options=list(csv.DictReader(stream))
        offers={}
        for r in options:
            key=r['sector'],int(r['level']),r['source']
            trials=offers.setdefault(key,[])
            if r['item'] not in ('drive','prochip','box') and int(r['saleable'])>0:
                trials.append(r)
        for (industry,level,source),trials in sorted(offers.items()):
            best=max(trials,key=lambda r:float(r['limitedMinute']),default={})
            result.append(dict(profile=label,sector=industry,level=level,source=source,options=len(trials),
                **{f:best.get(f) for f in ('recipe','item','load','supplied','saleable','limitedMinute')}))
    assert len(result)==400
    write(DATA/'programs.csv',result)


def audit(work,profiles,runner):
    sector=[]
    summary=[]
    changes=[]
    for label,filename in VARIANTS.items():
        f=work/(label+'.csv')
        profile=profiles/(filename+'.json')
        subprocess.run(['dotnet',runner,'--recipe-audit',profile,DATA/'samples.csv',f],check=True)
        data=rows(f)
        assert len(data)==8890 and len({r['recipe'] for r in data})==110
        assert len({(r['sector'],r['recipe'],r['level'],r['source'],r['load']) for r in data})==len(data)
        assert all(float(r['technical'])>=float(r['supplied'])>=float(r['saleable']) for r in data)
        if label in ('before','after'):
            (DATA/f'recipes_{label}.csv.gz').write_bytes(gzip.compress(f.read_bytes(),compresslevel=7,mtime=0))
        pick=[r for r in data if r['load']=='55']
        for r in pick:
            summary.append(dict(profile=label,**r))
        for source in 'ABCDE':
            subset=[r for r in pick if r['source']==source]
            for industry in sorted({r['sector'] for r in subset}):
                prev=None
                for level in '12345':
                    group=[r for r in subset if r['sector']==industry and r['level']==level]
                    # Экспорт единичных компонентов и упаковка имеют иной рынок.
                    ordinary=[r for r in group if r['item'] not in ('drive','prochip','box')]
                    full=max(group,key=lambda r:float(r['minute']))
                    best=max(ordinary,key=lambda r:float(r['minute']))
                    real=max(group,key=lambda r:float(r['limitedMinute']))
                    supplied=max(ordinary,key=lambda r:float(r['minute'])*int(r['supplied'])/max(1,int(r['units'])*(3300//int(r['ticks']))))
                    sector.append(dict(profile=label,sector=industry,level=level,source=source,
                        allTop=full['recipe'],allMinute=full['minute'],program=best['recipe'],minute=best['minute'],
                        capacityAt55=int(best['units'])*(3300//int(best['ticks'])),supplied=best['supplied'],
                        saleable=best['saleable'],paidCity=best['paidCity'],limitedProgram=real['recipe'],
                        limitedMinute=real['limitedMinute'],supplyLeader=supplied['recipe'],
                        capex=best['capex'],payback=best['paybackTicks']))
                    if prev:
                        byid={r['recipe']:r for r in prev}
                        old=max((r for r in prev if r['item'] not in ('drive','prochip','box')),key=lambda r:float(r['minute']))
                        for r in group:
                            if r['item'] in ('drive','prochip','box'):continue
                            oldcase=byid.get(r['recipe'],old)
                            marginal=float(r['minute'])-float(oldcase['minute'])
                            outlay=float(r['upgrade'])+max(0,float(r['modernize'])-float(oldcase['modernize']))+max(0,float(r['automationCapex'])-float(oldcase['automationCapex']))
                            changes.append(dict(profile=label,sector=industry,source=source,level=level,
                                prior=oldcase['recipe'],program=r['recipe'],same=r['recipe'] in byid,delta=round(marginal,5),
                                cost=round(outlay,2),returnTicks=round(outlay*60/marginal,1) if marginal>0 else None,
                                changeLimited=round(float(r['limitedMinute'])-float(oldcase['limitedMinute']),5)))
                    prev=group
    write(DATA/'sectors.csv',sector)
    programs()
    write(DATA/'payback.csv',changes)
    write(DATA/'cycles.csv',summary)
    old=rows(DOC.parent/'e6-8-1/data/recipe_cost.csv')
    compare=[]
    for label in ('before','after'):
        for r in rows(work/(label+'.csv')):
            if r['source']!='B' or r['load']!='100':continue
            base=next((x for x in old if x['arm']=='C' and x['recipe']==r['recipe'] and x['level']==r['level']),{})
            compare.append(dict(profile=label,**r,oldFull=base.get('perMinute')))
    write(DATA/'technical.csv',compare)


def plants(root):
    results=[]
    for f in sorted(root.glob('plant-*.json')):
        d=read(f)
        series=[r for r in d['stages'] if 'id' in r]
        rev=sum(e['amountMinor'] for e in d['paidEvents'])
        last=series[-1]
        sold=sum(e['quantity'] for e in d['paidEvents'])
        assert sold<=last['outputQuantity']
        results.append(dict(case=d['mode'],initial=d['initial'],setup=d['setupCost']/100,commissioned=d['stagesStart'],
            materials=sum(x['raw'] for x in series)/100,operation=d['operation']/100,supply=sum(x['ready']-x['time'] for x in series),
            processing=sum(x['finish']-x['ready'] for x in series),full=sum(x['full'] for x in series),
            item=last['outputItem'],made=last['outputQuantity'],placed=d.get('placed',last['outputQuantity']),
            paid=sold,receipts=rev/100,firstSale=d['paidEvents'][0]['tick'] if sold else None,
            operating=(rev-d['operation'])/100,delta=(d['end']-d['start'])/100,end=d['tick'],hash=d['hash']))
    write(DATA/'prepared.csv',results)
    pairs=[]
    for f in sorted(root.glob('scenario-17-*.json')):
        d=read(f)
        for a in d['accounts']:
            payments={x['key']:x['net']/100 for x in a['payments']}
            pairs.append(dict(case=f.stem[12:],actor=a['actor'],start=d['start'],end=d['end'],net=a['net']/100,
                minute=round(a['net']*.6/(d['end']-d['start']),3),floor=a['minimum']/100,
                assets=sum(x['price']+x['material'] for x in a['assets'])/100,
                runs=sum(x['completedTrips'] for x in a['trips']),batches=a['lines'],**payments))
    write(DATA/'pair.csv',pairs)


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('--profiles',type=Path)
    p.add_argument('--runner',default=os.getenv('DELSK_RUNNER','src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'))
    p.add_argument('--plants',type=Path)
    args=p.parse_args()
    if args.profiles:
        with tempfile.TemporaryDirectory() as work:audit(Path(work),args.profiles,args.runner)
    if args.plants:plants(args.plants)

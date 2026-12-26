"""Сборка итоговых CSV из независимых миров. Кэш привязан к коду и входным журналам."""
import argparse
from collections import defaultdict
from pathlib import Path
from statistics import mean
import json
from evidence import DATA,DOC,read,sha,write,measure,pct,SECTORS

def one(folder,base,cache):
    target=cache/(folder.name+'.json')
    files=['cost.json','controllers.json','game.json','run/summary.json','run/run-progress.json',
           'run/performance.jsonl','run/ledger.jsonl','run/commands.jsonl','run/events.jsonl',
           'run/economy-diagnostics.json','run/resolved-settings.json','run/manifest.json']
    if source:=read(folder/'cost.json').get('source'):
        parent=folder.parent.parent/'additional'/source
        files.remove('run/resolved-settings.json')
        files.extend(parent/name for name in ('run/resolved-settings.json','run/manifest.json','cost.json','recovery.json'))
    stamp=[sha(DOC/'evidence.py'),sorted(base.items()),*[sha(folder/p) for p in files]]
    stamp[1]=dict(stamp[1])
    if target.is_file() and (cached:=read(target))['stamp']==stamp:return cached
    tables=defaultdict(list)
    meta=measure(folder,base,tables)
    result=dict(stamp=stamp,meta=meta,tables=tables)
    target.write_text(json.dumps(result,ensure_ascii=False),encoding='utf-8')
    return result

def average(rows,field):
    values=[r[field] for r in rows if r[field] is not None]
    return round(mean(values),4) if values else None

def analyze(tables,capital):
    cohorts=defaultdict(list)
    for r in tables['worlds']:
        if r['mode']!='fast' or r['map']!='long_tract_v3' or r['ticks']<6000:continue
        cohorts[f"{r['arm']}{r['ticks']}"].append(r)
        if r['seed'] in (42,100,101) and r['ticks']==6000:
            cohorts['matched'+r['arm']].append(r)
    for group,worlds in sorted(cohorts.items()):
        keys={w['world'] for w in worlds}
        exemplar=worlds[0]
        start='P' if exemplar['arm']=='P' else 'R' if exemplar['arm']=='R' else 'E'
        fields=[k for k in exemplar if k not in ('world','seed','arm','map','mode','ticks')]
        row={k:average(worlds,k) for k in fields}
        row['initialCapital']=round(sum(capital[start].values())/100,2)
        row['capitalDelta']=round(row['comparableCapital']-row['initialCapital'],2)
        row['cashReturn']=pct(row['afterInvestment'],row['initialCapital'])
        tables['means'].append(dict(group=group,count=len(keys),**row))
        for k in ('residents','municipality','b2b','ordinary','technology','exports','internal','npc',
                  'residentImports','municipalImports','ownerImports'):
            sales=[r for r in tables['turnover'] if r['world'] in keys and r['channel']==k]
            tables['channels'].append(dict(group=group,channel=k,coins=average(sales,'coins'),
                units=average(sales,'units'),fixedCoins=round(average(sales,'fixedMinor')/100,3)))
        for sector in dict.fromkeys(SECTORS):
            rows=[r for r in tables['owners'] if r['world'] in keys and r['sector']==sector]
            if not rows:continue
            def total(key):return sum(r[key] or 0 for r in rows)
            n=len(rows)
            before=total('beforeInvestment')
            after=total('afterInvestment')
            minutes=exemplar['ticks']*n/60
            initial=sum(capital[start][r['actor']] for r in rows)
            tables['industries'].append(dict(group=group,sector=sector,count=n,
                operating=round(before/100/minutes,3),after=round(after/100/minutes,3),
                personal=round(after*.6/total('personalTicks'),3) if total('personalTicks') else None,
                working=pct(total('working'),total('observed')),noInputs=pct(total('noInputs'),total('observed')),
                personalTicks=total('personalTicks'),investment=round(total('investment')/100/n,2),
                returnPct=pct(after,initial),initialCapital=round(initial/100/n,2),
                capitalGrowth=round((total('comparableCapital')-initial)/100/n,2),
                grants=round(total('cashGrants')/100/n,2),negativeBefore=sum(r['beforeInvestment']<0 for r in rows),
                negativeAfter=sum(r['afterInvestment']<0 for r in rows),broke=sum(r['cash']==0 for r in rows)))
        names='published WholesaleOffered WholesaleAccepted WholesaleSale ShopPurchase GoodsCollected pickup combined backhauls multiLoad repeatCycles repeatBuying truckBuys ShelfReplenished GoodsPacked timelyIssues MaintenanceDue InstitutionPurchase KitAccepted KitDeposited contractsEnded kits joint MunicipalShiftCompleted transfers second returns limited noPath'
        tables['actions'].append(dict(group=group,count=len(keys),**{k:sum(r[k] for r in worlds) for k in names.split()}))
    means={r['group']:r for r in tables['means']}
    for control,test in [('R6000','A6000'),('A6000','E6000'),('E6000','P6000'),*[
        ('matched'+x,'matched'+y) for x,y in zip('ABCD','BCDE')]]:
        if test not in means or control not in means or means[test]['count']!=means[control]['count']:continue
        for k in ('npc','internal','exports','b2b','residents','municipality','fixed','coverage','local',
                  'load','domesticShare','recurring','afterInvestment'):
            a,b=means[control][k],means[test][k]
            tables['changes'].append(dict(control=control,test=test,field=k,before=a,after=b,
                difference=round(b-a,4),relative=pct(b-a,a) if a>0 else None))

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    parser.add_argument('--dest',type=Path,default=DATA)
    parser.add_argument('--preliminary',action='store_true')
    parser.add_argument('--terminal',action='store_true')
    parser.add_argument('--strict',action='store_true')
    args=parser.parse_args()
    root=args.root.resolve()
    dest=args.dest
    dest.mkdir(parents=True,exist_ok=True)
    cache=root/('pilot-cache' if args.preliminary else 'terminal-cache' if args.terminal else 'primary-cache')
    cache.mkdir(exist_ok=True)
    base={i['id']:i['basePriceMinor'] for i in read(root/'worlds/profiles/real-v1-15-supply.json')['world']['items']}
    capital={}
    tables=defaultdict(list)
    for arm in 'REP':
        rows=read(root/f'assets/{arm}-42-1-fast/run/economy-diagnostics.json')
        capital[arm]={r['actor']:r['comparableCapital'] for r in rows['experiment']['owners']}
        for p in rows['participants']:
            tables['initial'].append(dict(arm=arm,actor=p['actor'],**p['capital'],fixed=capital[arm][p['actor']]))
    runs=[]
    groups=[('worlds','RABCD'),('final','EP'),('additional','EP'),('extension','E'),('replica','L'),('switches','TU')]
    if args.preliminary: groups=[('worlds','EP')]
    if args.terminal: groups=[('next','EP')]
    assert not (args.preliminary and args.terminal)
    assert not (args.preliminary or args.terminal) or dest!=DATA
    for path,arms in groups:
        for folder in sorted((root/path).glob('*-*-*-*')):
            if (folder.name[0] not in arms or not (folder/'run/summary.json').exists() or
                not (folder/'cost.json').exists() or read(folder/'cost.json').get('exit')!=0):continue
            parsed=one(folder,base,cache)
            runs.append(parsed['meta'])
            for k,rows in parsed['tables'].items():tables[k].extend(rows)
    analyze(tables,capital)
    if args.strict:
        cases={r['case']:r for r in runs}
        for seed in (42,100,101,137,211):
            for arm in ('EP' if args.preliminary or args.terminal else 'RAEP'+('BCD' if seed in (42,100,101) else '')):
                if args.preliminary and arm=='P' and seed==211:continue
                assert f'{arm}-{seed}-6000-fast' in cases
        if not args.preliminary and not args.terminal:
            assert len(cases)==len(runs)
            for name in ('E-42-24000-fast','E-100-24000-fast','P-42-24000-fast','E-42-50000-fast',
                         'L-42-6000-fast','T-42-1200-fast','U-42-1200-fast','E-42-1200-fast-compact-valley-i6c8c'):
                assert name in cases
            for field in ('stateHash','controllerStateHash','configHash'):
                assert cases['E-42-420-fast'][field]==cases['E-42-420-scientific'][field]
    for name,rows in tables.items():
        write(dest/(name+'.csv'),rows)
    (dest/'protocol.json').write_text(json.dumps(runs,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    for r in tables['means']:print(r['group'],r['count'],r['npc'],r['coverage'])

if __name__=='__main__':main()

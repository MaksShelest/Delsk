"""Проверка прогонов и агрегация исходных таблиц без ручной правки результатов."""
from collections import Counter,defaultdict
from pathlib import Path
import csv
import shutil
import statistics
import sys
from run_matrix import ARMS,SEEDS,DOC,BASE
import report as old

DATA=DOC/'data'
load=old.load


def read(name):
    with (DATA/(name+'.csv')).open(encoding='utf-8') as f:
        return list(csv.DictReader(f))


def summarize():
    rows=read('worlds')
    totals=read('turnover')
    means=[]
    for arm in ARMS:
        worlds=[w for w in rows if w['arm']==arm]
        assert [int(r['seed']) for r in worlds]==list(SEEDS)
        def mean(k):
            return round(statistics.mean(float(r[k]) for r in worlds),4)
        channels=[r for r in totals if r['arm']==arm]
        def amount(k,field='minor'):
            return sum(int(r[field]) for r in channels if r['channel']==k)
        def ratio(k,d):
            return round(100*amount(k)/amount(d),3) if amount(d) else None
        values=dict(arm=arm,**{k:round(amount(k)/300,2) for k in dict.fromkeys(r['channel'] for r in channels)},
            share=ratio('internal','npc'),relative=ratio('internal','exports'),
            householdImportPct=round(100*amount('residentImports')/(amount('residents')+amount('residentImports')),3),
            coverage=mean('coverage'),load=mean('load'),available=round(mean('available')/100,2),
            treasury=round(mean('treasury')/100,2),grant=round(mean('grant')/100,2),own=round(mean('own')/100,2))
        means.append(values)
        print(arm,' '.join(str(v) for v in values.values()))
    old.write('means.csv',means)


def worlds(root):
    prior={r['case']:r for r in load(old.DOC/'data/protocol.json')['runs']}
    profiles=[root/a/'profiles'/BASE for a in ARMS]
    assert profiles[0].read_bytes()==(old.DOC/'data/profile-1.15.json').read_bytes()
    shutil.copyfile(profiles[-1],DATA/'profile-trade.json')
    cases=[]
    builds={}
    tables=defaultdict(list)
    for arm in ARMS:
        for seed in SEEDS:
            label=f'{arm}{seed}'
            def add(name,**r):
                tables[name].append(dict(arm=arm,seed=seed,**r))
            folder=root/arm/f'C-{seed}-6000-fast'
            temp=defaultdict(list)
            world,info=old.collect(folder,temp)
            world.pop('case')
            if arm=='A':
                control=prior[folder.name]
                for field in ('profileSha256','projection','stateHash','controllerStateHash','configHash'):
                    assert info[field]==control[field],(label,field)
            for name in ('production','lines','regular','durables','owners','goods'):
                for r in temp[name]:
                    r.pop('case')
                    add(name,**r)
            meta=load(folder/'cost.json')
            dlls=builds.setdefault(info['commit'],meta['dlls'])
            assert dlls==meta['dlls']
            cases.append(dict(arm=arm,**info))
            d=load(folder/'run/economy-diagnostics.json')
            t=d['experiment']['commerce']
            city=d['community'][-1]['city']
            f=t.get('facilities') or []
            paid=sum(x['paid'] for x in f)
            grant=sum(x['reimbursed'] for x in f)
            assert paid==sum(o['paid'] for o in t['institutions'])
            assert grant==info['payments'].get('InstitutionGrant',0)
            assert paid==sum(info['payments'].get(k,0) for k in ('InstitutionPurchase','InstitutionImport'))
            assert all(x['reimbursed']==x['paid']*(0 if arm=='N' else 50 if x['buyer']=='Utilities' else 70)//100 for x in f)
            assert all(x['city']['available']>=0 and x['city']['error']==0 for x in d['community'])
            add('worlds',**world,available=city['available'],minAvailable=min(x['city']['available'] for x in d['community']),
                paid=paid,grant=grant,own=paid-grant,internalShare=t['internalShare'],relative=t['internalToExports'],
                highTechShare=t['highTechShare'],highTech=t['highTech']['minor'])
            for channel,amount in t['turnover'].items():
                add('turnover',channel=channel,**amount)
            for r in t['byItem']:
                add('trades',channel=r['channel'],item=r['item'],first=r['first'],**r['sales'])
            for key in ('facilities','institutions','gaps','kits','windows'):
                for r in t.get(key) or []:
                    if r.get('opened',r.get('starts',0))<6000:
                        add(key,**r)
            groups=defaultdict(list)
            for order in t['orders']:
                if order['createdTick']<6000:
                    groups[order['itemId']].append(order)
            for item,orders in sorted(groups.items()):
                counts=Counter(r['status'] for r in orders)
                add('orders',item=item,count=len(orders),filled=counts['Filled'],partial=counts['Partial'],
                    expired=counts['Expired'],open=counts['Open'],units=sum(r['quantity'] for r in orders),
                    posted=sum(r['quantity']*r['unitPriceMinor'] for r in orders),sold=sum(r['sold'] for r in orders),
                    paid=sum(r['paid'] for r in orders),first=min((r['firstSale'] for r in orders if r['sold']),default=None))
            if arm in 'CKDXYZ':
                windows=[w for w in t['windows'] if w['starts']<6000]
                assert len(windows)==6 and all(w['ordinary']+w['kit']<=w['limit']==440000 for w in windows)
                assert sum(w['paid'] for w in windows)==t['turnover']['exports']['minor']
                assert len([k for k in t['kits'] if k['opened']<6000])==(0 if arm in 'KZ' else 6)
    for name,rows in tables.items():
        old.write(name+'.csv',rows)
    def digest(path):
        s=load(path/'summary.json')
        return {k:s[k] for k in ('stateHash','controllerStateHash','tick')}
    modes={mode:digest(root/'D'/('C-42-300-'+mode)/'run') for mode in ('fast','scientific')}
    modes['restored']=digest(root/'D/restored')
    assert modes['fast']==modes['scientific'] and modes['restored']==digest(root/'D/C-42-6000-fast/run')
    old.save('protocol.json',dict(assemblies=builds,controllers=load(root/'D/C-42-6000-fast/controllers.json'),
        runs=cases,modes=modes))


def prepared(source):
    raw=[]
    rows=[]
    for seed in SEEDS:
        for kind in ('kit','sectors'):
            case=load(source/f'{kind}-{seed}.json')
            raw.append(case)
            for line,account in zip(case['lines'],case['actors'],strict=True):
                costs=account['expenses']
                cash=account['final']-800000
                assert cash==sum(account['income'].values())-sum(costs.values())
                before=sum(costs.values())-costs.get('EnterpriseIncomeTax',0)
                assert costs['Energy']==line['energyPaidMinor']
                rows.append(dict(seed=seed,**line,materials=costs['ImportPurchase'],wages=costs['Wages'],
                    unitCost=before/line['output']/100,firstSale=account.get('first',case['tick']),
                    orders=account.get('orders',1),sold=account.get('sold',line['output']),revenue=sum(account['income'].values()),
                    tax=costs.get('EnterpriseIncomeTax',0),net=cash,perMinute=round(cash*.6/case['tick'],4),
                    partial=account.get('partial',800000)-800000 if kind=='kit' else None,
                    workPct=round(100*line['ticks'].get('Working',0)/(line['end']-line['ready']),3),
                    ticksToTerminal=line['arrival']-line['end'],duration=case['tick']))
    old.write('prepared.csv',rows)
    old.save('fixtures.json',raw)
    old.save('unlock.json',load(source/'unlock.json'))


def diagnostics():
    # Справочные котировки и себестоимость без учёта запасов. Никаких изменений мира.
    w=load(DATA/'profile-trade.json')['world']
    rules=w['rules']
    catalog=rules['industry']['city']['policy']['exchange']
    historic=Counter()
    with (DOC.parent/'e6-7-7/data/market.csv').open(encoding='utf-8') as f:
        for x in csv.DictReader(f):
            if x['run'].startswith('D-'):
                historic[x['item']]+=int(x['offered'])
    baseline={x['id']:x['basePriceMinor'] for x in w['items']}
    limits=dict(motor=7,electronics=3,controller=1,conveyor=2,plastic=36,bitumen=40,glass=15,
        concrete=12,cheese=15,bread=10,pastry=10,flour=10,sugar=10,chip=0,board=0,prochip=0,drive=0)
    lines=[]
    for x in catalog['lines']:
        item=x['item']
        raw=(historic[item]*80+900)//1800
        assert x['limit']==limits.get(item,raw)
        lines.append(dict(**x,historical=historic[item],depth80=raw,base=baseline[item],
            terminal=next(q['unitPriceMinor'] for q in rules['productionContent']['imports'] if q['itemId']==item)))
    old.write('limits.csv',lines)
    totals=[]
    prep=read('prepared')
    for item in dict.fromkeys(r['item'] for r in prep):
        rows=[r for r in prep if r['item']==item]
        def avg(field,ratio=1):
            values=[int(r[field]) if r[field].isdigit() else float(r[field]) for r in rows if r[field]]
            return round(statistics.mean(values)/ratio,4) if values else None
        totals.append(dict(item=item,sector=rows[0]['sector'],units=avg('output'),sold=avg('sold'),
            unitCost=avg('unitCost'),firstSale=avg('firstSale'),orders=avg('orders'),perMinute=avg('perMinute'),
            gross=avg('revenue',100),tax=avg('tax',100),net=avg('net',100),partial=avg('partial',100),
            workPct=avg('workPct'),maxCrew=avg('maxCrew'),required=avg('requiredStaff'),duration=avg('duration'),
            materials=avg('materials',100),wages=avg('wages',100),energy=avg('energyPaidMinor',100),
            tripsAndWait=round(avg('ready')-avg('start')+avg('ticksToTerminal'),3),waiting=avg('waiting')))
    old.write('prepared-means.csv',totals)
    residual=[]
    for arm in ARMS:
        def sumcol(rows,key):
            return sum(int(x[key] or 0) for x in rows if x['arm']==arm)
        for group in ('regular','durables'):
            goods=read(group)
            for item in dict.fromkeys(r['item'] for r in goods):
                sub=[r for r in goods if r['item']==item]
                values={k:sumcol(sub,k) for k in ('demand','localUnits','importUnits','noMoney','tooDear','noStock')}
                pending=sumcol(sub,'pending') if 'pending' in sub[0] else 0
                assert values['demand']==sum(list(values.values())[1:])+pending
                residual.append(dict(arm=arm,group=group,item=item,pending=pending,**values))
    old.write('access.csv',residual)
    market=read('orders')
    sector={p['itemId']:i['id'] for i in rules['development']['industries'] for p in i['products']}
    groups=defaultdict(Counter)
    for r in market:
        groups[r['arm'],sector.get(r['item'],'raw')].update({k:int(r[k]) for k in ('count','units','posted','sold','paid')})
    old.write('export-sectors.csv',[dict(arm=a,sector=b,**row) for (a,b),row in sorted(groups.items())])


if __name__=='__main__':
    old.DATA=DATA
    if len(sys.argv)>1:
        worlds(Path(sys.argv[1]))
        prepared(Path(sys.argv[2]))
    diagnostics()
    summarize()

"""Сводка E6.9.1. Единица учёта — пара (group, world), включая исторические источники."""
from collections import defaultdict, Counter
from statistics import mean, median
from pathlib import Path
import argparse, csv, gzip, json, zipfile
from measure import DOC, read, rows, write

DATA=DOC/'data'
OLD=DOC.parent/'e6-9/data'
BASE=DOC.parent/'e6-8-1/data'
SEEDS=(42,100,101,137,211)
GROUPS=['notice','noticemore','noticelong','rotation','focus','focuslong','stock','stockmore','stocklong','control','verifiedE','trial2','screen','main','long','placed','c3','p3','c5','p5','c10','c15','p15']
EXPERIMENTS={'trial2':'pilot','placed':'prepared',**{k:'competition' for k in GROUPS if k[1:].isdigit()}}
CHANNELS=['residents','municipality','b2b','ordinary','technology','ownerImports','residentImports','municipalImports']
SOURCES=['links','stages','commissioning','periods','turnover','actual','operations','decisions','trajectory','investments','plans','assortment',
         'times','tenders','misses','staff','activity','production','development','consumption','deals','owners','goods',
         'signals','sourcing','items','inputs','owner_periods','vehicles','speed']
PUBLIC=['stages','commissioning','periods','turnover','actual','operations','decisions','trajectory','investments','plans','assortment',
        'times','tenders','misses','staff','activity','production','items','consumption','deals','owner_periods','vehicles','speed']
METRICS=('npc internal exports residents municipality b2b ordinary technology ownerImports residentImports municipalImports '
         'coverage local load output wages noInputs noSpace noStaff investment beforeInvestment afterInvestment recurring '
         'treasury grantsExisting regional fixed pairs repeat sellers buyers plants upgraded modern porterTrips fleetTrips '
         'autoImports plants2 owners2 owners3 owners4 owners5 types soldTypes maxShare active activeLoad portfolios '
         'profitOwners topB2B delegations importShare cityUnfilled cpu seconds tps rssMiB').split()

def val(r,key):
    return float(r.get(key) or 0)

def index(path,entries):
    table={key:defaultdict(list) for key in entries}
    for key in SOURCES:
        if path in (BASE,OLD) and key in ('sourcing','assortment','plans','times','signals','trajectory','investments'):continue
        if not (path/(key+'.csv')).exists():continue
        with (path/(key+'.csv')).open() as fp:
            for r in csv.DictReader(fp):
                k=r.get('world','')
                if k in table and r.get('series','')==entries[k].get('series',''):
                    table[k][key].append(r)
    return table


def selected(group,r):
    if r['mode']!='fast' or (r['ticks'] not in ['6000','24000','50000']):return False
    if group=='e681':return r['arm']=='C' and int(r['seed']) in SEEDS and int(r['ticks'])<=24000
    if group=='e69':return ((r['series'],r['arm']) in [('trial5','J'),('trial8','N')]
                              and int(r['seed']) in SEEDS)
    return True


def condense(root,group,w,t,results):
    world=w['world']
    arm=w['arm']
    historic=group in ('e69','e681')
    variant=dict(C='A',J='B',N='C')[arm] if historic or group=='control' else arm
    experiment=EXPERIMENTS.get(group,'held' if int(w['seed'])==419 else 'paired')
    label=dict(group=group,world=world,variant=variant,experiment=experiment)
    def add(key,**values):
        results[key].append({**label,**values})
    # В DAG после выбора проекта идут действия с тем же намерением.
    # Короткая запись последнего клика не должна скрывать более раннюю смету.
    links={'ParcelPurchase':('Vertical','Diversify'),'Construction':('Vertical','Diversify'),
        'BuildingUpgrade':('Expand',),'WorkshopModernization':('Modernize',),
        'VehiclePurchase':('BuyTruck','BuyMachine'),'EquipmentPurchase':('BuyMachine',),
        'HandcartPurchase':('BuyHandcart',),'LogisticsPurchase':('Delegate',)}
    for payment in t['investments']:
        when=int(payment['tick'])
        candidates=[p for p in t['plans'] if p['actor']==payment['actor'] and
            p['kind'] in links.get(payment['reason'],()) and int(p['selected'])<=when<=int(p['last'])+300 and
            (p.get('value') or p.get('utility'))]
        p=max(candidates,key=lambda p:(bool(p.get('value')),int(p['selected'])),default={})
        if p:
            payment.update(at=p['at'],kind=p['kind'],forecastMinor=p.get('value'),horizon=p.get('horizon'),
                criterion=p.get('utility'),planCost=p.get('cost'),payback=p.get('payback'),matches=len(candidates))
        payment['source']='estimate' if payment.get('forecastMinor') else 'score' if payment.get('criterion') else 'unobserved'
    for k in PUBLIC:
        # В E6.8.1 stages означал режимы доставки, без истории открытия площадок.
        if historic and k=='stages':continue
        for r in t[k]:add(k,**r)
    assert float(w['moneyError'])==float(w['goodsError'])==0
    assert abs(float(w['internal'])+float(w['exports'])-float(w['npc']))<.011
    actors={r['actor']:r for r in t['owners']}
    assert len(actors) in (3,5,10,15)
    assert len(actors)==(int(group[1:]) if experiment=='competition' else 10)
    final=defaultdict(dict)
    if historic:
        for r in t['development']:
            if r['event'] in ('BuildingConstructed','BuildingUpgraded') and r['kind'] in SECTORS:
                final[r['actor']][r['id']]=int(r['level'])
            if r['event']=='BuildingDemolished':final[r['actor']].pop(r['id'],None)
    else:
        end=read(root/group/world/'run/final-state.json')
        for r in end['enterprises']:final[str(r['ownerId']['value'])][str(r['id']['value'])]=r['level']
    if w.get('plants'):assert sum(map(len,final.values()))==int(w['plants']),(group,world,final,w['plants'])
    # Только фактически завершённые уровни. У J и N нет в Git исходного журнала опыта,
    # поэтому для старых городов отдельно указываем реконструкцию чистого выпуска.
    grants=defaultdict(list)
    built=defaultdict(list)
    if not historic:
        run=root/group/world/'run'
        if group in ('notice','noticemore','noticelong','rotation','focus','focuslong','main','stock','stockmore','long','stocklong','placed'):
            cache=root/'evidence'/group/(world+'.goals.csv')
            if not cache.exists():
                counts=Counter()
                with zipfile.ZipFile(run/'decisions.dag.zip') as archive:
                    for part in archive.namelist():
                        if not part.startswith('turns/'):continue
                        for turn in json.loads(archive.read(part)):
                            d=json.loads(turn['metadata'])
                            counts[d['actor']['value'],d['decision']['goal']]+=1
                write(cache,[dict(actor=a,goal=goal,turns=n) for (a,goal),n in sorted(counts.items())])
            for intent in rows(cache):add('intents',**intent)
        diag=read(run/'economy-diagnostics.json')
        for r in diag['market']['counts']:
            if r['goal'] in ('Decision.Trial','Decision.StockShelf','Decision.StockAhead','Decision.SelectRecipe'):
                add('selling',**r)
        perf=read(run/'host-profile.json')
        for metric in perf['phases']:
            add('runtime',phase=metric['phase'],calls=metric['calls'],seconds=round(metric['milliseconds']/1000,4),
                allocated=metric['allocatedBytes'])
        assert perf['tick']==int(w['ticks'])
        rules=read(run/'scenario.json')['economy']['development']
        for e in read(run/'development.json')['grants']:
            grants[str(e['owner']),e['industry']].append(e)
    else:
        rules=oldrules
    for r in t['development']:
        if r['event'] in ('BuildingConstructed','BuildingUpgraded') and r['kind'] in SECTORS:
            built[r['actor'],r['kind']].append((int(r['level']),int(r['tick'])))
    if group=='placed':
        for b in read(run/'scenario.json')['buildings']:
            if b['typeId'] in SECTORS:built[str(b['ownerId']),b['typeId']].append((b['level'],0))
    for (a,sector),moves in sorted(built.items()):
        g=grants[a,sector]
        details=[r for r in t['actual'] if r['actor']==a and r['sector']==sector]
        start=3000 if any(tick==0 for n,tick in moves) else 0
        points=Counter()
        if historic:
            for r in details:points['Production']+=int(r['units'])*legacy[r['recipe']]
        else:
            for e in g:points[e['source']]+=e['xp']
        peak=max(n for n,at in moves)
        change={}
        cumulative=start
        for e in sorted(g,key=lambda e:e['tick']):
            cumulative+=e['xp']
            for n,threshold in enumerate(rules['expansionXp'],2):
                if cumulative>=threshold:change.setdefault('eligible'+str(n),e['tick'])
        for n,tick in sorted(moves,key=lambda m:m[1]):change.setdefault('level'+str(n),tick)
        add('progression',actor=a,sector=sector,reconstructed=historic,openingXp=start,
            practice=points['Production'],commercial=points['Paid'],other=sum(points.values())-points['Production']-points['Paid'],
            total=sum(points.values())+start,batches=sum(int(r['batches']) for r in details),highest=peak,**change)
    raw=defaultdict(Counter)
    suppliers=Counter()
    for r in t['deals']:
        suppliers[r['seller']]+=int(r['minor'])
        raw[r['buyer']][r['item']]+=int(r['units'])
    assert abs(sum(suppliers.values())-round(float(w['b2b'])*100))<=1
    sold=defaultdict(Counter)
    for r in t['items']:
        if r['channel'] in CHANNELS:sold[r['item']][r['channel']]+=int(r['units'])
    missing=Counter()
    for r in t['consumption']:
        missing[r['item']]+=max(0,int(r['demand'])-int(r['localUnits'] or 0)-int(r['importUnits'] or 0))
    signal={r['item']:r for r in t['signals']}
    if signal:
        # В Core RecipeInput включает обслуживание, брак и упаковку.
        # Проверяем каждое слагаемое по собственным событиям, включая нулевые.
        events=run/'events.jsonl'
        with events.open('rb') if events.exists() else gzip.open(str(events)+'.gz','rb') as stream:
            for line in stream:
                if b'"DefectMaterial"' not in line and b'"BoxesUsed"' not in line:continue
                event=json.loads(line)
                column={'DefectMaterial':'defects','BoxesUsed':'packing'}.get(event['type'])
                if column:
                    dest=signal[event['itemId']]
                    dest[column]=int(dest.get(column,0))+event['quantity']
    sources=defaultdict(Counter)
    for r in t['sourcing']:
        x=r['item']
        sources[x]['possible']+=max(0,int(r['used'])-int(r['imported'])-raw[r['actor']][x])
    hungry=Counter()
    for r in t['inputs']:hungry[r['item']]+=int(r['missingTicks'] or 0)
    auto=0
    types=set()
    paid=set()
    for r in t['goods']:
        x=r['itemId']
        m=signal.get(x,{})
        if signal:
            used=sum(int(m.get(field) or 0) for field in ('maintenance','startedInputs','defects','packing'))
            assert used==int(r['recipeInput']),(group,world,x,used,r['recipeInput'])
        if int(r['produced'])>0:
            types.add(x)
            if sum(sold[x][c] for c in CHANNELS[:5])>0:paid.add(x)
        auto+=val(m,'delegatedMinor')
        lower=max(0,sources[x]['possible']-sum(max(0,int(r[k])) for k in
            ['initial','provincialSupplied','harvested','constructionRecovered','adjustment']))
        if t['sourcing']:assert lower<=val(m,'ownUpper'),(group,world,x,lower,m)
        add('components',**{**r,**m},**{c:sold[x][c] for c in CHANNELS},
            ownLower=lower if t['sourcing'] else None,missingTicks=hungry[x],unfilledHouseholds=missing[x])
    flows={r['itemId']:r for r in t['goods']}
    for r in t['links']:
        x=r['item']
        external=raw[r['actor']][x]+int(r['imported'])+sum(max(0,int(flows[x][k])) for k in
            ['initial','provincialSupplied','harvested','constructionRecovered','adjustment'])
        lower=max(0,int(r['used'])-int(r['madeHere'])-external)
        assert lower<=int(r['madeElsewhere']),(world,r,lower)
        add('links',**r,externalMax=external,crossLower=lower)
    level=Counter()
    reached=Counter()
    production=Counter()
    working=[]
    for a,r in actors.items():
        plants=final[a]
        peak=max(plants.values(),default=0)
        reached.update(range(1,peak+1))
        level.update(plants.values())
        products=[v for v in t['production'] if v['actor']==a]
        byline=defaultdict(set)
        for v in products:byline[v['line']].add(v['item'])
        # Сочетание выпуска на разных площадках — необходимое, но не достаточное условие внутренней поставки.
        connected=sorted({x for v in products for x in INPUTS[v['recipe']]
                          if any(x in output and line!=v['line'] for line,output in byline.items())})
        category=('none' if not plants else 'one' if len(plants)==1 and peak==1 else
                  'specialist' if len(plants)==1 else 'related' if connected else 'multiple')
        made=sum(int(v['units']) for v in products)
        production[a]=made
        if made and float(r['beforeInvestment'])>0:working.append(float(r['load']))
        add('owners',**r,strategy=category,levels=sorted(plants.values()),highest=peak,plants=len(plants),
            producing=len(byline),links=connected,units=made,types=sorted({v['item'] for v in products}),
            operating=round(float(r['beforeInvestment'])/100,2),net=round(float(r['afterInvestment'])/100,2),
            fixedCost=round(float(r['investment'])/100,2))
    assert sum(production.values())==int(w['output'])
    info=dict(count=len(actors),types=len(types),soldTypes=len(paid),products=sorted(types),paid=sorted(paid),
        portfolios=sum(len(v)>1 for v in final.values()),profitOwners=sum(float(r['afterInvestment'])>0 for r in actors.values()),
        maxShare=round(max(production.values())*100/max(1,sum(production.values())),2),
        topB2B=round(max(suppliers.values(),default=0)*100/max(1,sum(suppliers.values())),2),
        autoImports=round(auto/100,2) if signal else None,
        active=(t['activity'][-1].get('active') if t['activity'] else None),
        activeLoad=round(mean(working),3) if working else None,delegations=w.get('delegated'),
        importShare=round(100*float(w['residentImports'])/max(.01,float(w['residentImports'])+float(w['residents'])),2),
        cityUnfilled=sum(missing.values()),upgraded=sum(r['event']=='BuildingUpgraded' for r in t['development']))
    for i in range(1,6):info.update({f'plants{i}':level[i],f'owners{i}':reached[i]})
    add('worlds',**w,**info)

def summarise(results):
    groups=defaultdict(list)
    for r in results['worlds']:
        group=r['group']
        key=(r['variant'],r['ticks'],r['count'],r['residentsEnd'])
        if r['experiment']=='paired' and r['ticks']=='6000':
            if int(r['seed']) in SEEDS[:3]:groups[('three',*key)].append(r)
            if int(r['seed']) in SEEDS:groups[('five',*key)].append(r)
        else:groups[(r['experiment'],*key)].append(r)
    for (sample,v,t,n,p),data in sorted(groups.items()):
        if sample=='five' and len(data)!=5:continue
        if sample=='three' and len(data)!=3:continue
        row=dict(sample=sample,variant=v,ticks=t,owners=n,residentsCount=p,worlds=len(data),
            seeds=sorted(int(r['seed']) for r in data))
        for k in METRICS:
            if all(r.get(k) not in ('',None) for r in data):row[k]=round(mean(float(r[k]) for r in data),4)
        for k in ('npc','b2b','coverage','afterInvestment'):
            row[k+'Min']=min(float(r[k]) for r in data)
            row[k+'Max']=max(float(r[k]) for r in data)
        results['averages'].append(row)
        if sample=='competition':results['competition'].append(row)
    byowner=defaultdict(list)
    for r in results['owners']:
        key=(r['experiment'],r['variant'],r['world'].split('-')[2],r['strategy'])
        if r['experiment']=='competition':key=(r['group'],*key[1:])
        byowner[key].append(r)
    for (sample,v,t,kind),cases in sorted(byowner.items()):
        info=dict(sample=sample,variant=v,ticks=t,strategy=kind,owners=len(cases),positive=sum(r['net']>0 for r in cases))
        for k in ('operating','net','fixedCost','load','personalTicks','units','plants','producing'):
            vals=[float(r[k]) for r in cases]
            info[k]=round(mean(vals),3)
            info[k+'Median']=round(median(vals),3)
        results['specialization'].append(info)


def combine(root,output,partial):
    output.mkdir(exist_ok=True,parents=True)
    results=defaultdict(list)
    for group in ['e681','e69',*GROUPS]:
        path={'e681':BASE,'e69':OLD}.get(group,root/'evidence'/group)
        if partial and group not in ('e681','e69') and not (path/'signals.csv').exists():continue
        cases={w['world']:w for w in rows(path/'worlds.csv') if selected(group,w)}
        assert cases,group
        print(group,len(cases),flush=True)
        tables=index(path,cases)
        for name,w in sorted(cases.items()):condense(root,group,w,tables[name],results)
        for entry in read(path/'protocol.json'):
            if entry['case'] in cases and entry.get('series')==cases[entry['case']].get('series'):
                results['protocol'].append(dict(group=group,**{k:entry.get(k) for k in (
                    'case','series','commit','dotnet','map','profile','profileSha256','configHash',
                    'dlls','stateHash','controllerStateHash','scenario')}))
    assert len(results['protocol'])==len(results['worlds'])
    summarise(results)
    if not partial:
        assert len(results['competition'])==7
        assert sum(r['sample']=='five' for r in results['averages'])==8
        assert sum(r['sample']=='three' for r in results['averages'])==13
        assert len([r for r in results['worlds'] if r['group']=='long'])==3
        assert {r['group'] for r in results['stages']}==set(GROUPS)
    for k,data in results.items():
        if k=='protocol':
            (output/'protocol.json').write_text(json.dumps(data,ensure_ascii=False,indent=2)+'\n')
        else:
            file=output/(k+'.csv')
            write(file,data)
            if file.stat().st_size>1_000_000:
                file.with_suffix('.csv.gz').write_bytes(gzip.compress(file.read_bytes(),compresslevel=7,mtime=0))
                file.unlink()

if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    parser.add_argument('--out',type=Path,default=DATA)
    parser.add_argument('--partial',action='store_true')
    args=parser.parse_args()
    oldrules=read(args.root/'main/profiles/real-v1-16.json')['world']['rules']['development']
    legacy={p['recipeId']:p['xpPerUnit'] for a in oldrules['industries'] for p in a['products']}
    cycles=rows(DATA/'cycles.csv')
    SECTORS={r['sector'] for r in cycles}
    INPUTS={r['recipe']:{x.split('*')[0] for x in r['inputs'].split('+')} for r in cycles}
    combine(args.root,args.out,args.partial)

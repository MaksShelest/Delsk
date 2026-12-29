"""Сверка E6.10 на границах (start, end]. Вход — каталоги bench.py."""
import argparse
import csv
import gzip
import json
import sys
from pathlib import Path
from collections import Counter, defaultdict

ROOT=Path(__file__).resolve().parents[3]
sys.path.insert(0,str(ROOT/'scripts'))
from research_diary_export import CAPEX, GRANTS

SALES={'ResidentPurchase':'resident','DurablePurchase':'resident','MunicipalFood':'municipal',
       'InstitutionPurchase':'municipal','ShopPurchase':'b2b','WholesalePayment':'b2b',
       'PickupPayment':'b2b','DeliveryPayment':'b2b','CapitalSettlement':'export','KitPayment':'tech',
       'ProvincialOutputPurchase':'export'}
IMPORT={'ConsumerImport':'households','DurableImport':'households','InstitutionImport':'public',
        'ImportPurchase':'business'}
STEP=10000


def open_data(file):
    return file.open('rb') if file.exists() else gzip.open(str(file)+'.gz','rb')


def read(file):
    with open_data(file) as source:
        return json.load(source)


def rows(file):
    with open_data(file) as source:
        for line in source:
            yield json.loads(line)


def write(out, data):
    if not data:
        return
    with out.open('w',encoding='utf-8',newline='') as dest:
        table=csv.DictWriter(dest,list(dict.fromkeys(k for row in data for k in row)),lineterminator='\n')
        table.writeheader()
        table.writerows(data)


def money(n):
    return round(n/100,2)


def pct(n,d):
    return round(n*100/d,3) if d else None


def window(tick):
    return max(0,tick-1)//STEP*STEP


def validate(cfg,w,owners=11,migration=False):
    assert cfg['population']==(200 if owners==3 else 220) and cfg['id']=='long_tract_v3' and len(cfg['participants'])==owners
    assert all(p['cashMinor']==30000 for p in cfg['participants'])
    assert cfg['economy']['movement'].get('movementPercent',100)==100
    assert cfg['economy']['industry']['city']['policy'].get('migration',False) is migration
    assert w['initialMoneyMinor']+w['externalMoneyInMinor']-w['externalMoneyOutMinor']==sum(
        v['balanceMinor'] for v in w['accounts'])
    assert all(0<=a['reservedMinor']<=a['balanceMinor'] for a in w['accounts'])
    stock=Counter()
    for inv in w['inventories']:
        assert 0<=inv['occupiedVolume']<=inv['capacity']-inv['reservedCapacity']<=inv['capacity']
        for lot in inv['stock']+(inv.get('overflow') or []):
            assert 0<=lot.get('reserved',0)<=lot['quantity']
            stock[lot['itemId']]+=lot['quantity']
    for f in w['flows']:
        balance=sum(f.get(k,0) for k in ('initial','imported','provincialSupplied','harvested','produced','constructionRecovered'))
        balance-=sum(f.get(k,0) for k in ('recipeInput','finalUse','exported','constructionInput','lost'))
        assert balance==stock[f['itemId']],(f['itemId'],balance,stock[f['itemId']])
    assert sum(g['headcount'] for g in w['employmentGroups'])<=w['population']-w['unemployed']
    assert all(0<=g['headcount']<=g['capacity'] for g in w['employmentGroups'])


def speed(folder, add, end, owners=11, policy="entrepreneur-v12-industrial", stopped_at=None, *, migration=False, economy="real-economy-v1-17"):
    d=folder/'run'
    info=read(folder/'cost.json')
    summary=read(d/'summary.json')
    prog=read(d/'run-progress.json')
    if stopped_at is None:
        assert summary['status']=='succeeded' and info['exit']==0
    else:
        # Только отдельно запрошенный префикс с полной границей периода.
        assert summary['status']==prog['status']=='cancelled' and info['exit']==2
        assert end==stopped_at==prog['checkpointTick'] and end>0 and end%STEP==0
        assert summary['failure']=='Researcher cancelled between steps'
    assert prog['tick']==summary['tick']==end
    add('runs',revision=info.get('revision'),start=prog['startTick'],end=end,cpu=info['cpu'],
        wall=info['seconds'],simulation=round(prog['simulationSeconds'],3),export=round(prog['exportSeconds'],3),
        maxMiB=round(info['rssKiB']/1024,2),state=summary['stateHash'],controller=summary.get('controllerStateHash'),
        fault=prog.get('checkpointWarning'),lastSave=prog.get('checkpointTick'))
    scenario=read(d/'scenario.json')
    # На ранних сборках при --load отдельный паспорт отсутствует.
    params=d/'resolved-settings.json'
    if params.exists() or Path(str(params)+'.gz').exists():
        settings=read(params)
    else:
        assert prog['startTick'] and scenario['economyProfileId']=='real-economy-v1-17'
        assert scenario['economy']['movement'].get('movementPercent',100)==100
        assert not scenario['economy']['industry']['city']['policy'].get('migration')
        archived=[dict(kind=c['kind'],state=json.loads(c['stateJson'])) for c in read(d/'controllers.json')]
        journal=d/'decision-journal.meta.json'
        settings=dict(movementSpeedMultiplier=1,controllers=archived,seed=scenario['seed'],economy=None,
            decisionJournal=read(journal)['mode'] if journal.exists() else 'off')
    assert settings['movementSpeedMultiplier']==1 and settings.get('migration',False) is migration
    assert len(settings['controllers'])==owners and all(c['kind']==policy
            and c['state']['settings']['decisionIntervalTicks']==5
            and c['state']['settings']['difficulty']=='Medium' for c in settings['controllers'])
    assert not settings['economy'] or settings['economy']['id']==economy
    binaries=info['dlls']
    model='nonblocking' if scenario['economy'].get('nonBlockingTraffic') else 'dynamic'
    assert settings.get('movementModel',model)==model
    add('builds',seed=settings['seed'],revision=info.get('revision'),motion=model,
        mode=prog['researchMode'],workers=prog['workerLimit'],journal=settings.get('decisionJournal','unavailable'),
        runner=binaries['Research.Runner.dll'],core=binaries['Simulation.Core.dll'],host=binaries['Simulation.Hosting.dll'],
        agents=binaries['Agents.Algorithmic.dll'])
    marks={0:{}}
    near=None
    for r in rows(d/'performance.jsonl'):
        t=r['tick']
        if end==70000 and (near is None or abs(t-69000)<abs(near['tick']-69000)):
            near=r
        for target in [round(t/STEP)*STEP,end,prog['startTick']]:
            if 0<target<=end and (target not in marks or abs(t-target)<abs(marks[target]['tick']-target)):
                marks[target]=r
    if near and near['tick']<end:
        def elapsed(k):
            def phase(v):
                return v.get('phases',{}).get(k,{}).get('milliseconds',0)
            return round((phase(prog)-phase(near))/1000,3)
        seconds=prog['simulationSeconds']-near['simulationSeconds']
        add('tail',start=near['tick'],end=end,tps=round((end-near['tick'])/seconds,3),
            seconds=round(seconds,3),history=elapsed('history-record'),core=elapsed('core-step'),
            observations=elapsed('observations'),policy=elapsed('policy-and-feedback'),
            journalCallback=elapsed('decision-journal'),sample=elapsed('economy-snapshot'),
            diagnostics=elapsed('economy-observation'))
    marks[end]=prog
    if prog['startTick']:
        marks[prog['startTick']]={'tick':prog['startTick']}
    saves=d/'recovery-times.jsonl'
    files={r['tick']:r for r in rows(saves)} if saves.exists() else {}
    for start,stop in zip(sorted(marks),sorted(marks)[1:]):
        if start<prog['startTick']:
            continue
        a,b=marks[start],marks[stop]
        n=b['tick']-a.get('tick',0)
        if n<=0:
            continue
        def phase(key):
            def value(r):
                return r.get('phases',{}).get(key,{}).get('milliseconds',0)
            return round((value(b)-value(a))/1000,3)
        def delta(k):
            return b.get(k,0)-a.get(k,0)
        m=files.get(stop,{})
        add('speed',start=start,end=stop,fromTick=a.get('tick',0),through=b['tick'],
            tps=round(n/delta('simulationSeconds'),3),seconds=round(delta('simulationSeconds'),3),
            cpu=round(delta('cpuSeconds'),3),rssMiB=round(b['workingSetBytes']/2**20,2),
            peakMiB=round(b['peakWorkingSetBytes']/2**20,2),lohMiB=round(b['gc']['lohBytes']/2**20,2),
            gcPause=round((b['gc']['pauseMs']-a.get('gc',{}).get('pauseMs',0))/1000,3),
            allocationMiB=round(delta('allocatedBytes')/2**20,2),
            checkpointBytes=m.get('bytes'),checkpointMs=m.get('elapsedMs'),
            history=phase('history-record'),core=phase('core-step'),observations=phase('observations'),
            policy=phase('policy-and-feedback'),sample=phase('economy-snapshot'),diagnostics=phase('economy-observation'),
            journalCallback=phase('decision-journal'),journalSave=phase('save-journal'))


def diary(d,add):
    rejects=defaultdict(Counter)
    path=d/'decision-journal.jsonl'
    if not path.exists() and not Path(str(path)+'.gz').exists():
        return None
    selected=defaultdict(Counter)
    outcomes=defaultdict(Counter)
    samples=Counter()
    peak=0
    for r in rows(path):
        a,n,t,f=r['actor'],r['repeats'],r['lastTick'],r['data']
        if f['category']=='market':
            if f['status']=='declined':
                rejects[a][f['reason']]+=n
            if f.get('item')=='furniture':
                samples[a,f['action'],f['reason']]+=n
        if f['status']=='selected':
            selected[a][f['action']]+=1
        if f['status'] in ('failed','declined','focus','observed','selected'):
            outcomes[a][f['status']]+=n
        if f['status']=='declined' and n>peak:
            peak=n
            best=r
    if peak:
        add('repeat',actor=best['actor'],first=best['firstTick'],through=best['lastTick'],count=peak,
            reason=best['data']['reason'],action=best['data']['action'],item=best['data'].get('item'))
    for a,c in sorted(outcomes.items()):
        add('decisions',actor=a,selected=c['selected'],focus=c['focus'],failed=c['failed'],declined=c['declined'],
            yieldAccess=selected[a]['YieldAccess'],
            frequent=' / '.join(f'{k}={v}' for k,v in selected[a].most_common(5)))
    for (a,goal,why),n in sorted(samples.items()):
        add('furniture',actor=a,action=goal,reason=why,evaluations=n)
    return rejects


def furniture_counts(market):
    counts=Counter()
    for r in market['counts']:
        if r['item']=='furniture' and r['goal'].startswith('Decision.'):
            counts[r['actor'],r['goal'][len('Decision.'):],r['stage']]+=r['count']
    return counts


def case(folder, owners=11, policy="entrepreneur-v12-industrial", stopped_at=None, *, migration=False, economy="real-economy-v1-17", full_history=False, separate_kits=False):
    d=folder/'run'
    tables=defaultdict(list)
    def add(name,**row):
        tables[name].append(dict(world=folder.name,**row))
    w=read(d/'final-state.json')
    cfg=read(d/'scenario.json')
    end=w['tick']
    speed(folder,add,end,owners,policy,stopped_at,migration=migration,economy=economy)
    start=read(d/'run-progress.json')['startTick']
    if (start,end)==(30000,30800):
        # Одна и та же пробная линия в двух продолжениях точки A.
        selected=[]
        for x in rows(d/'events.jsonl'):
            if x['tick']>start and (x.get('actorId') or {}).get('value')==8 and x['type'] in (
                    'DefectMaterial','ProductionCompleted','ProductionBatchStarted','CapitalSaleSettled',
                    'ShelfSale','TransferCompleted','RecipeChanged','ProductionEnabled'):
                selected.append(dict(tick=x['tick'],id=x['sequence'],type=x['type'],action='',
                    reason=x['reasonCode'],item=x['itemId'],quantity=x['quantity'],amount=x['amountMinor']/100))
        if (d/'decision-journal.jsonl').exists() or (d/'decision-journal.jsonl.gz').exists():
            for x in rows(d/'decision-journal.jsonl'):
                v=x['data']
                if x['actor']==8 and v['status']=='selected':
                    selected.append(dict(tick=x['firstTick'],id=x['id'],type='selected',action=v['action'],
                        reason=v.get('reason'),item=v.get('item'),quantity=None,amount=None))
        for row in sorted(selected,key=lambda r:(r['tick'],r['type']=='selected')):
            add('wear',**row)
    if (start and not full_history) or end%STEP:
        return tables
    validate(cfg,w,owners,migration)
    diag=read(d/'economy-diagnostics.json')
    assert diag['tick']==end and diag['stateHash']==read(d/'summary.json')['stateHash']
    windows=diag['industrial']['windows']
    assert sum(r['endTick']-r['startTick'] for r in windows)==end
    actors={v['accountId']['value']:v['id']['value'] for v in w['participants']}
    sectors={r['actorId']:r['industryId'] for r in cfg['startingSpecializationRoster']}
    prices=Counter()
    count=defaultdict(Counter)
    owner=defaultdict(Counter)
    ledger=defaultdict(set)
    last=defaultdict(Counter)
    issued=defaultdict(set)
    for r in rows(d/'ledger.jsonl'):
        t=r['tick']
        k=r['reason'].split(':')[0]
        n=r['amountMinor']
        if not n:
            continue
        b=window(t)
        payer=actors.get(r['debitAccount']['value'])
        payee=actors.get(r['creditAccount']['value'])
        if k in SALES:
            assert payee and payer!=payee, (k,r)
            count[b][SALES[k]]+=n
            owner[payee,b]['revenue']+=n
            last[payee]['sale']=t
        if k in IMPORT:
            count[b][IMPORT[k]]+=n
        for a,sign in [(payee,1),(payer,-1)]:
            if not a:
                continue
            ledger[a].add(t)
            last[a]['money']=t
            if k in GRANTS:
                owner[a,b]['grant']+=sign*n
            elif sign<0 and k in CAPEX:
                owner[a,b]['investment']+=n
            else:
                owner[a,b]['operating']+=sign*n
    for r in rows(d/'events.jsonl'):
        kind=r['type']
        a=(r.get('actorId') or {}).get('value')
        t=r['tick']
        if kind=='ProductionCompleted':
            issued[window(t)].add(r['itemId'])
            last[a]['output']=t
            owner[a,window(t)]['units']+=r['quantity']
        if r['itemId']=='furniture' and kind in ('ProductionCompleted','CapitalSaleSettled','ShelfSale','DurableImport',
                    'DurablePurchase','ResidentPurchase','ConsumerImport','InstitutionPurchase','KitSale','WholesaleSale'):
            prices[kind,'n']+=r['quantity']
            prices[kind,'m']+=r['amountMinor']
    for kind in sorted(set(k for k,_ in prices)):
        add('goods',item='furniture',channel=kind,units=prices[kind,'n'],coins=money(prices[kind,'m']),
            perUnit=round(prices[kind,'m']/100/prices[kind,'n'],2) if prices[kind,'n'] else None)
    for b in range(0,end,STEP):
        period=[r for r in windows if b<r['endTick']<=b+STEP]
        assert period[0]['startTick']==b and period[-1]['endTick']==b+STEP
        rows_by_owner=[x for r in period for x in r['actors'].values()]
        for a in sorted(actors.values()):
            section=[r['actors'][str(a)] for r in period if str(a) in r['actors']]
            def ticks(key):
                return sum(z[key] for z in section)
            def frequent(key):
                values=sum((Counter(z[key]) for z in section),Counter())
                return ' / '.join(f'{k}={v}' for k,v in values.most_common(4))
            add('supply',start=b,end=b+STEP,actor=a,lines=ticks('lineTicks'),work=ticks('advancedTicks'),
                trips=ticks('trips'),idleOwner=ticks('ownerIdleTicks'),moving=ticks('ownerTravelTicks'),
                holes=ticks('starvedTicks'),atMachine=ticks('starvedWithStock'),withoutHauler=ticks('starvedNoTruck'),
                missing=frequent('missingItems'),causes=frequent('idleCauses'),elsewhere=frequent('elsewhere'))
        line=sum(x['lineTicks'] for x in rows_by_owner)
        advanced=sum(x['advancedTicks'] for x in rows_by_owner)
        idle=sum((Counter(x['idleReasons']) for x in rows_by_owner),Counter())
        assert advanced+sum(idle.values())==line
        firms={v['enterprise'] for r in period for v in r['production'].values()}
        def producing(section):
            return {v['enterprise'] for r in section for v in r['production'].values() if v['output']>0}
        c=count[b]
        internal=c['resident']+c['municipal']+c['b2b']
        exports=c['export']+c['tech']
        imports=c['households']+c['public']+c['business']
        active=sum(any(b<t<=b+STEP for t in ledger[a]) for a in actors.values())
        maximum=max(r['living']['maxWaitingTicks'] for r in period)
        snapshots=folder/f'motion-{b+STEP}.json'
        econ=folder/f'recovery.json.economy-t{b+STEP}.json'
        view=diag if b+STEP==end else read(snapshots) if snapshots.exists() else read(econ) if econ.exists() else {}
        alerts=[]
        for m in view.get('movement',{}).get('objects',[]):
            if m['kind']=='Vehicle' and m['waitTicks']>=1000:
                alerts.append(m)
                add('blocked',tick=b+STEP,actor=m['owner'],vehicle=m['id'],wait=m['waitTicks'],
                    last=m['lastProgress'],reason=m['reason'],blocker=m['blockerKind'],peer=m['blockerId'],
                    x=m['position']['x'],z=m['position']['z'],operation=m.get('operation'),trip=m.get('tripId'))
        known=len(alerts) if view or maximum<1000 else None
        lower=sum(m['kind']=='Vehicle' and m['waitTicks']-(end-b-STEP)>=1000
                  for m in diag['movement']['objects'])
        # Если все машины с таким максимумом за всю историю уже входили
        # в свои непрерывные финальные эпизоды, обе границы совпадают.
        if known is None:
            upper=sum(m['kind']=='Vehicle' and m['maxWait']>=1000 for m in diag['movement']['objects'])
            if lower==upper:
                known=lower
        if known is not None:
            assert lower<=known
        add('intervals',start=b,end=b+STEP,paid=money(internal+exports),resident=money(c['resident']),
            municipal=money(c['municipal']),b2b=money(c['b2b']),
            export=money(c['export'] if separate_kits else exports),tech=money(c['tech']),
            imports=money(imports),households=money(c['households']),public=money(c['public']),business=money(c['business']),
            internal=money(internal),internalPct=pct(internal,internal+exports),financiallyActive=active,
            sellers=sum(owner[a,b]['revenue']>0 for a in actors.values()),noPayments=len(actors)-active,
            producingOwners=sum(owner[a,b]['units']>0 for a in actors.values()),plants=len(firms),
            producing=len(producing(period)),last1000=len(producing(period[-1:])),types=len(issued[b]),
            loadPct=pct(advanced,line),noInputsPct=pct(idle['NoInputs'],line),noSpacePct=pct(idle['NoOutputSpace'],line),
            otherPct=pct(line-advanced-idle['NoInputs']-idle['NoOutputSpace'],line),
            trips=sum(x['trips'] for x in rows_by_owner),waiting1000=known,atLeast1000=known if known is not None else lower,
            longestWait=maximum)
    reasons=diary(d,add)
    if end==70000:
        counts=furniture_counts(diag['market'])
        if reasons is None:
            for v in diag['market']['opportunities']:
                if v['tick']==69997 and v['participant']==7 and v['item']=='furniture':
                    add('baseline-trial',**v)
            for (a,goal,why),n in sorted(counts.items()):
                add('furniture',actor=a,action=goal,reason=why,evaluations=n)
        else:
            assert counts==Counter({(r['actor'],r['action'],r['reason']):r['evaluations']
                                    for r in tables['furniture']})
    buildings={x['id']['value']:x for x in w['buildings']}
    for x in sorted(diag['experiment']['owners'],key=lambda x:x['actor']):
        a=x['actor']
        total=Counter()
        gaps=sorted(ledger[a]|{0,end+1})
        cash=x['initialCash']
        for b in range(0,end,STEP):
            v=owner[a,b]
            total.update(v)
            cash+=v['operating']-v['investment']+v['grant']
            add('owner-periods',actor=a,start=b,end=b+STEP,operating=money(v['operating']),
                perMinute=round(v['operating']*.6/STEP,4),revenue=money(v['revenue']),
                investment=money(v['investment']),cash=money(cash),units=v['units'])
        assert total['operating']==x['beforeInvestment'] and total['investment']==x['investment'] and cash==x['cash'], (a,x,total)
        firms=[p for p in w['enterprises'] if p['ownerId']['value']==a]
        idle=sum((Counter(u['idle']['byReason']) for u in diag['units'] if u['actor']==a and u['kind']=='workshop'),Counter())
        add('owners',actor=a,startIndustry=sectors[a],plants=len(firms),
            levels=' '.join(buildings[p['id']['value']]['typeId']+'-'+str(p['level']) for p in firms),
            revenue=money(total['revenue']),operating=money(total['operating']),investment=money(x['investment']),
            cash=money(cash),property=money(x['capital']-cash),lastPerMinute=round(owner[a,end-STEP]['operating']*.6/STEP,4),
            longestNoLedger=max(y-x-1 for x,y in zip(gaps,gaps[1:])),lastFinance=last[a]['money'],
            lastOutput=last[a]['output'],lastSale=last[a]['sale'],idle=' / '.join(f'{k}={v}' for k,v in idle.most_common(3)),
            declines=' / '.join(f'{k}={v}' for k,v in reasons[a].most_common(3)) if reasons is not None else None)
    for u in diag['units']:
        if u['kind']=='workshop':
            add('workshops',actor=u['actor'],plant=u['enterprise'],workshop=u['id'],start=u['firstTick'],
                advanced=u['advancedTicks'],reason=u['reason'],idle=u['idle']['current'],
                longest=u['idle']['longest'],withoutInputs=u['ticksByReason'].get('NoInputs',0))
    return tables


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('out',type=Path)
    p.add_argument('runs',type=Path,nargs='+')
    opts=p.parse_args()
    opts.out.mkdir(exist_ok=True,parents=True)
    total=defaultdict(list)
    for folder in opts.runs:
        print(folder,flush=True)
        for k,r in case(folder).items():
            total[k].extend(r)
    for table,values in total.items():
        write(opts.out/(table+'.csv'),values)

"""Денежные и физические потоки по окнам (start, end]. Только полные экспорты Runner."""
from collections import Counter, defaultdict
from pathlib import Path
from statistics import median
import csv
import json
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/'e6-10'))
import bench
from receipts import Receipts
from maturity import Maturity
from recovery import split_run
from study import SALES, IMPORT, GRANTS, CAPEX, rows
from research_business import BusinessAudit


def dump(path, values):
    tmp=path.with_suffix('.tmp')
    with tmp.open('w',encoding='utf-8',newline='') as stream:
        writer=csv.DictWriter(stream,fieldnames=values[0].keys(),lineterminator='\n')
        writer.writeheader()
        writer.writerows(values)
    tmp.replace(path)


def percent(x,y):
    return round(100*x/y,3) if y else None


def verify_export(run,tick):
    read=lambda name: json.loads((run/(name+'.json')).read_bytes())
    closed=read('export-complete')
    storage=read('decisions-storage')
    progress=read('run-progress')
    history=run/'decisions.dag.zip'
    if not (closed['complete'] is True and progress['status']=='completed'
            and progress['lastCompletedTick']==progress['tick']==closed['tick']==tick
            and closed['controllerHistory']==history.name
            and closed['controllerDecisionTurns']==storage['turns']
            and history.stat().st_size==storage['compressedBytes']
            and bench.sha(history)==storage['archiveSha256']):
        raise ValueError(f'{run} — экспорт не завершён или не совпадает с манифестом')


def collect(folder,minimum_mature_ticks=90000):
    run=folder/'run'
    read=lambda name: json.loads((run/(name+'.json')).read_bytes())
    summary=read('summary')
    state=read('final-state')
    diag=read('economy-diagnostics')
    scenario=read('scenario')
    meta=json.loads((folder/'cost.json').read_bytes())
    ticks=summary['tick']
    verify_export(run,ticks)
    assert meta['exit']==0 and summary['status']=='succeeded' and ticks==state['tick']==diag['tick']
    assert diag['stateHash']==summary['stateHash'] and ticks%1000==0
    assert not any(x['error'] or x['adjustment'] for x in diag['experiment']['goods'])
    for store in state['inventories']:
        assert all(x['quantity']>=x['reserved']>=0 for x in store['stock'])
    accounts={p['accountId']['value']:p['id']['value'] for p in state['participants']}
    owners=sorted(accounts.values())
    windows=diag['industrial']['windows']
    assert [(w['startTick'],w['endTick']) for w in windows]==[(t,t+1000) for t in range(0,ticks,1000)]
    assert not any(w['living']['errorMinor'] for w in windows)
    cities={r['tick']:r['city'] for r in diag['community']}
    assert not any(c['error'] for c in cities.values())
    # Платёж и физическая выдача могут быть разнесены во времени. Один раз
    # сопоставляем канал, тик, счёт и сумму с событием торговой операции.
    audit=BusinessAudit()
    sales=Receipts(state,scenario)
    mature=Maturity() if ticks>=minimum_mature_ticks else None
    ledger=defaultdict(Counter)
    changes=defaultdict(Counter)
    period=lambda tick:max(0,tick-1)//10000*10000
    for row in rows(run/'events.jsonl'):
        actor=(row.get('actorId') or {}).get('value')
        audit.event(row,actor)
        channel=sales.event(row)
        if mature:
            mature.sale(channel,row)
        k=row['type']
        if k=='KitCompleted':
            changes[period(row['tick'])]['kits']+=1
        if k in ('WholesaleSale','WholesaleOffered','WholesaleExpired','WholesaleAccepted'):
            changes[period(row['tick'])][k]+=1
    for entry in rows(run/'ledger.jsonl'):
        amount=entry['amountMinor']
        if not amount:
            continue
        t=period(entry['tick'])
        payer=accounts.get(entry['debitAccount']['value'])
        payee=accounts.get(entry['creditAccount']['value'])
        reason=entry['reason'].split(':')[0]
        audit.payment(entry,accounts)
        if reason in IMPORT:
            changes[t][IMPORT[reason]]+=amount
        if reason in SALES:
            assert payee and payer!=payee
            category=SALES[reason]
            ledger[t,payee][category]+=amount
        if mature:
            mature.payment(entry['tick'],SALES.get(reason) or IMPORT.get(reason),amount,payer,payee,reason in GRANTS,reason in CAPEX)
        if reason in GRANTS:
            continue
        if payee:
            ledger[t,payee]['op']+=amount
        if payer:
            if reason in CAPEX:
                ledger[t,payer]['capex']+=amount
            else:
                ledger[t,payer]['op']-=amount
    assert not audit.unknown, audit.unknown
    result=defaultdict(list)
    meta,part=split_run(folder,meta,summary)
    if part:
        result["segments"].append(part)
    result["receipts"]=sales.finish(folder.name,ticks,diag)
    span=[(t,min(t+10000,ticks)) for t in range(0,ticks,10000)]
    if ticks>10000:
        span.extend((0,t) for t in sorted({20000,30000,50000,70000,90000,ticks}) if t<=ticks)
    for start,end in span:
        select=range(start,end,10000)
        n=end-start
        city=cities[end]
        delta=Counter()
        for bound,sign in ((end,1),(start,-1)):
            if not bound:
                continue
            for item in cities[bound]['data']['consumers']['totals']:
                for key in ('localUnits','demand','noMoney','noStock','importUnits','tooDear'):
                    delta[item['item'],key]+=sign*item[key]
        def all_items(key,omit=None):
            return sum(value for (i,k),value in delta.items() if k==key and i!=omit)
        by_actor=Counter()
        total=Counter()
        active=0
        for actor in owners:
            own=Counter()
            for t in select:
                own.update(ledger[t,actor])
            for w in windows[start//1000:end//1000]:
                a=w['actors'][str(actor)]
                assert a['lineTicks']==a['advancedTicks']+sum(a['idleReasons'].values())
                assert sum(a['missingItems'].values())==a['starvedTicks']
                own.update({k:a[k] for k in ('outputUnits','lineTicks','advancedTicks','ownerTravelTicks',
                    'ownerIdleTicks','trips','logisticsMinor','importsMinor','starvedTicks')})
                own['paused']+=a['idleReasons'].get('UserPaused',0)
                own['noInputs']+=a['idleReasons'].get('NoInputs',0)
            by_actor[actor]=own['op']
            active+=own['outputUnits']>0
            total.update(own)
            if start==0 and end==ticks:
                actual=next(p for p in diag['experiment']['owners'] if p['actor']==actor)
                assert actual['afterInvestment']==own['op']-own['capex']
                if actual['beforeInvestment'] is not None:
                    assert actual['beforeInvestment']==own['op']
                buildings=[b for b in state['buildings'] if b['ownerId']['value']==actor]
                result['owners'].append(dict(world=folder.name,end=end,actor=actor,
                    sites=' '.join(b['typeId']+'-'+str(b['level']) for b in buildings),
                    **{k:own[k]/100 for k in ('op','capex','resident','municipal','export','tech','b2b')},
                    imports=own['importsMinor']/100,output=own['outputUnits'],load=percent(own['advancedTicks'],own['lineTicks']),
                    road=percent(own['ownerTravelTicks'],n),idle=own['ownerIdleTicks'],capital=actual['comparableCapital']/100))
        for t in select:
            total.update(changes[t])
        assert total['importsMinor']==total['business']
        pairs=Counter()
        goods=defaultdict(Counter)
        for (t,seller,buyer,item,mode),v in audit.pairs.items():
            if t not in select:
                continue
            pairs[seller,buyer]+=v['payments']
            goods[item].update(v)
            total['units']+=v['units']
            total['matched']+=v['minor']
            total[mode]+=v['payments']
        assert total['matched']==total['b2b']
        for (t,actor,item),v in audit.substitution.items():
            if t in select:
                goods[item].update(v)
        if n<=10000:
            for item,v in sorted(goods.items()):
                if any(v.values()):
                    result['flows'].append(dict(world=folder.name,start=start,end=end,item=item,
                        produced=v['produced'],localB2B=v['units'],payments=v['payments'],b2b=v['minor']/100,
                        imported=v['imported'],cost=v['importMinor']/100))
        internal=total['resident']+total['municipal']+total['b2b']
        paid=internal+total['export']+total['tech']
        den=len(owners)*n
        work=total['advancedTicks']
        duration=total['lineTicks']
        dwell=total['ownerIdleTicks']
        result['windows'].append(dict(world=folder.name,start=start,end=end,owners=len(owners),pop=city['residents'],
            jobs=city['privateJobs'],unemployed=city['unemployed'],savings=city['data']['living']['savings']/100,
            treasury=city['treasury']/100,paid=paid/100,internal=internal/100,share=percent(internal,paid),
            **{k:total[k]/100 for k in ('resident','municipal','b2b','export','tech','business','households','public','op','capex')},
            net=(total['op']-total['capex'])/100,median=median(by_actor.values())/100,
            top3=percent(sum(v for _,v in by_actor.most_common(3)),total['op']),
            perMinute=round(total['op']*.6/den,4),perActiveMinute=round(total['op']*.6/(den-dwell),4) if den>dwell else None,
            positive=sum(v>0 for v in by_actor.values()),producers=active,pairs=len(pairs),repeat=sum(x>1 for x in pairs.values()),
            payments=pairs.total(),units=total['units'],bulkPaid=total['wholesale'],bulkOffered=total['WholesaleOffered'],
            kits=total['kits'],output=total['outputUnits'],types=sum(v['produced']>0 for v in goods.values()),
            work=work,line=duration,load=percent(work,duration),paused=total['paused'],missing=total['noInputs'],
            starved=total['starvedTicks'],travel=percent(total['ownerTravelTicks'],den),idle=percent(dwell,den),
            trips=total['trips'],freight=total['logisticsMinor']/100,demand=all_items('demand'),local=all_items('localUnits'),
            cover=percent(all_items('localUnits'),all_items('demand')),other=all_items('demand','bread'),
            otherLocal=all_items('localUnits','bread'),otherCover=percent(all_items('localUnits','bread'),all_items('demand','bread')),
            otherNoMoney=all_items('noMoney','bread'),otherNoStock=all_items('noStock','bread'),
            otherImported=all_items('importUnits','bread'),otherTooDear=all_items('tooDear','bread'),
            error=city['error']))
    if mature:
        result['maturity']=mature.finish(folder.name,ticks,diag,state,accounts,result['receipts'],result['windows'][-1])
    buildings=Counter(b['typeId'] for b in state['buildings'])
    sha=lambda name:bench.sha(run/name)
    result['runs'].append(dict(world=folder.name,seed=scenario['seed'],ticks=ticks,profile=scenario['economyProfileId'],
        plants=len(state['enterprises']),electronics=buildings['electronics'],machinery=buildings['machinery'],
        shopsUp=sum(s['level']>1 for s in diag['shops']),cpu=meta['cpu'],seconds=meta['seconds'],
        peakMiB=round(meta['rssKiB']/1024,1),hash=summary['stateHash'],scenario=sha('scenario.json'),
        commands=sha('commands.jsonl'),events=sha('events.jsonl'),ledger=sha('ledger.jsonl'),
        **{k:meta['dlls'][k+'.dll'] for k in ('Research.Runner','Simulation.Core','Simulation.Hosting','Agents.Algorithmic')}))
    return result


if __name__=='__main__':
    dest=HERE/'data'
    dest.mkdir(exist_ok=True)
    for folder in map(Path,sys.argv[1:]):
        data=collect(folder)
        for name,records in data.items():
            out=dest/(name+'.csv')
            if out.exists():
                with out.open(encoding='utf-8') as stream:
                    records.extend(row for row in csv.DictReader(stream) if row['world']!=folder.name)
            dump(out, sorted(records,key=lambda r:(r['world'],int(r.get('start',0)),int(r['end'] if 'end' in r else r['ticks']))))
        print(folder.name,'OK')

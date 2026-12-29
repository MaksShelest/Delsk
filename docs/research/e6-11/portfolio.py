"""Сопоставление завершённых опытов. Периоды (t, t+10000], суммы в монетах, время в тиках."""
import argparse
from collections import Counter, defaultdict
import csv
from pathlib import Path
import sys

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/'e6-10'))
from study import STEP, case, money, pct, read, rows, window, write
from trade import offers
from research_business_export import PortfolioExport, efficiency, tours


def index(records,*keys):
    return {tuple(int(row[k]) for k in keys):row for row in records}


def market(pairs):
    links=Counter()
    goods=Counter()
    for r in pairs:
        links[r['seller'],r['buyer']]+=r['minor']
        goods[r['item']]+=r['minor']
    total=sum(links.values())
    def concentration(c):
        return round(sum((n/total)**2 for n in c.values()),5) if total else None
    return dict(pairs=len(links),items=len(goods),trades=sum(x['payments'] for x in pairs),
                b2bUnits=sum(x['units'] for x in pairs),largestPairPct=pct(max(links.values(),default=0),total),
                pairHHI=concentration(links),itemHHI=concentration(goods))


def add_stops(periods,diag):
    """Статус линии и установленный дефицит ресурса проверяются независимо."""
    for r in periods:
        start,end=int(r['start']),int(r['end'])
        samples=[p for w in diag['industrial']['windows'] if start<w['endTick']<=end
                 for p in w['actors'].values()]
        line=sum(p['lineTicks'] for p in samples)
        idle=sum((Counter(p['idleReasons']) for p in samples),Counter())
        assert line==int(r['line'])==int(r['work'])+sum(idle.values())
        for stop,key in [('NoInputs','noInputs'),('NoOutputSpace','noSpace')]:
            r[key+'Ticks']=idle[stop]
            assert pct(idle[stop],line)==float(r[key+'Pct'])
        r['starvedPct']=pct(int(r['starved']),line)


def compare(source, out, baseline=False, inspect=False, stopped_at=None, *, policy=None, **protocol):
    key,folder=source.name,source/'run'
    cfg=read(folder/'scenario.json')
    owners=len(cfg['participants'])
    if baseline:
        tables={}
        for name in ('intervals','owner-periods','speed','builds','runs','owners','supply'):
            with (HERE.parent/'e6-10'/'data'/(name+'.csv')).open(encoding='utf-8-sig') as f:
                tables[name]=[x for x in csv.DictReader(f) if x['world']==key]
    else:
        version='entrepreneur-v12-industrial' if key.startswith('A') else 'entrepreneur-v13-portfolio'
        # В periods оплата комплекта составляет отдельную колонку tech.
        tables=case(source,owners,policy or version,stopped_at,separate_kits=True,**protocol)
    summary=read(folder/'summary.json')
    diag=read(folder/'economy-diagnostics.json')
    assert summary['stateHash']==tables['runs'][0]['state']==diag['stateHash']
    tables['runs'][0]['status']=summary['status']
    end=summary['tick']
    assert end%STEP==0 and len(tables['intervals'])*STEP==end
    state=read(folder/'final-state.json')
    sectors={r['actorId']:r['industryId'] for r in cfg['startingSpecializationRoster']}
    buildings={x['id']['value']:x for x in state['buildings'] if x['kind']=='Production'}
    mines={x['id']['value']:x for x in state['equipment']}
    accounts={p['accountId']['value']:p['id']['value'] for p in state['participants']}
    treasury=next(x for x in state['accounts'] if x['kind']=='Treasury')
    vault=treasury['id']['value']
    levels=defaultdict(list)
    fleet=defaultdict(list)
    purchases=[]
    audit=PortfolioExport()
    for r in rows(folder/'events.jsonl'):
        a=(r.get('actorId') or {}).get('value')
        audit.event(r,a)
        kind,t,e=r['type'],r['tick'],r['entityId']
        if kind=='VehiclePurchased':
            fleet[a].append((t,e))
        if kind=='ParcelPurchased':
            purchases.append((t,a,e))
        if e in buildings and kind in ('BuildingConstructed','BuildingUpgraded'):
            levels[e].append((t,1 if kind=='BuildingConstructed' else int(r['reasonCode'])))
    if not baseline:
        for r in rows(folder/'decision-journal.jsonl'):
            audit.decision(r)
    if audit.tables['location-decisions']:
        plans=[]
        selected=defaultdict(dict)
        for r in sorted(audit.tables['location-decisions'],key=lambda x:x['tick']):
            selected[r['actor'],r['selected']][r['tick']]=r
        for t,a,e in purchases:
            available=selected[a,e]
            latest=max((k for k in available if k<t),default=None)
            match=available.get(latest,{})
            plans.append(dict(tick=t,actor=a,plot=e,priorTick=latest,reason=match.get('reason'),
                         rank=match.get('option',0)+1 if match else None,decision=match.get('id')))
        audit.tables['chosen-plots']=plans
    budget=Counter()
    for r in rows(folder/'ledger.jsonl'):
        audit.audit.payment(r,accounts)
        for account,sign in [('creditAccount',1),('debitAccount',-1)]:
            if r[account]['value']==vault:
                budget[window(r['tick'])]+=sign*r['amountMinor']
    assert not audit.audit.unknown and not any(audit.audit.events.values())
    trade=dict(audit.audit.tables(sectors))
    if inspect:
        detail=list(offers(folder,audit.audit.imports))
        trade['offers']=detail
        counts=defaultdict(Counter)
        for x in detail:
            counts[x['status'],x['item'],x['channel']].update(payments=1,units=x['units'],minor=x['minor'])
        trade['import-options']=[dict(status=k[0],item=k[1],channel=k[2],**v) for k,v in sorted(counts.items())]
    for name, items in trade.items():
        tables[name]=[dict(world=key,**x) for x in items]
    cycles={(r['actor'],r['route'],r['end']):r for r in diag.get('routeCycles') or []}
    trips=defaultdict(Counter)
    for (a,e),trace in sorted(audit.traces.items()):
        for trip,ops in tours(a,e,trace,audit.readings,cycles):
            if trip['status']!='RouteCompleted' or not ops:
                continue
            c=trips[a,window(trip['end'])]
            c['runs']+=1
            if trip['stops']>2:
                c['multi']+=1
                c['wages']+=trip['driverMinor'] or 0
                c['delivered']+=sum(o['units'] for o in ops if o['operation']=='RouteUnloaded')
            if trip['sameItem']:
                c['same']+=1
    for name in ('chosen-plots','location-alternatives','location-decisions','investment-comparison',
                 'bottlenecks','owner-time-budget','business-capacity','supply-alternatives'):
        tables[name]=[dict(world=key,**x) for x in audit.tables[name]]
    supply=defaultdict(Counter)
    for row in efficiency(diag,audit.manual,state):
        supply[row['actor'],window(row['end'])].update(hand=row['manualUnits'],truck=row['delivered'])
    owner=index(tables['owner-periods'],'actor','start')
    speeds=index(tables['speed'],'start')
    portfolio=[]
    periods=[]
    firms=defaultdict(Counter)
    total=Counter()
    cash=treasury['balanceMinor']-sum(budget.values())
    for interval in tables['intervals']:
        start,stop=int(interval['start']),int(interval['end'])
        cash+=budget[start]
        samples=[w for w in diag['industrial']['windows'] if start<w['endTick']<=stop]
        group=[]
        for a in sorted(accounts.values()):
            by_owner=[w['actors'][str(a)] for w in samples]
            def ticks(field):
                return sum(v[field] for v in by_owner)
            units=Counter()
            for w in samples:
                for p in w['production'].values():
                    if p['actor']!=a:
                        continue
                    e=p['enterprise']
                    firms[a][e]+=p['output']
                    units[e]+=p['output']
                    total[e,'work']+=p['advanced']
                    total[e,'line']+=p['lineTicks']
                    total[e,'load']+=p['output']
            sale=owner[a,start]
            assert sum(units.values())==int(sale['units'])
            machines=[v for t,v in fleet[a] if t<=stop and v in mines]
            plant_levels=[max((lev for t,lev in levels[e] if t<=stop),default=1) for e in firms[a]]
            c=trips[a,start]
            v=supply[a,start]
            all_ticks=sum(ticks('owner'+k+'Ticks') for k in ('Travel','Harvest','Handling','Sale','Idle'))
            assert all_ticks==STEP
            entry=dict(world=key,actor=a,opening=sectors[a],start=start,end=stop,plants=len(firms[a]),
                active=sum(n>0 for n in units.values()),never=sum(n==0 for n in firms[a].values()),
                sectors=len({buildings[e]['typeId'] for e in firms[a]}),levels=' '.join(map(str,plant_levels)),
                units=sum(units.values()),work=ticks('advancedTicks'),line=ticks('lineTicks'),
                starved=ticks('starvedTicks'),atMine=ticks('starvedWithStock'),travel=ticks('ownerTravelTicks'),
                loaded=ticks('ownerLoadedTicks'),handling=ticks('ownerHandlingTicks'),harvest=ticks('ownerHarvestTicks'),
                remainderBusy=ticks('ownerSaleTicks'),idle=ticks('ownerIdleTicks'),machines=len(machines),
                machineOutput=ticks('machineUnits'),machineWork=ticks('equipmentWorkTicks'),machineTime=ticks('equipmentTicks'),
                manualInput=v['hand'],truckInput=v['truck'],regularTrips=c['runs'],multiTrips=c['multi'],
                sameResourceTrips=c['same'],multiDelivery=c['delivered'],multiWages=money(c['wages']),
                operating=float(sale['operating']),investment=float(sale['investment']),perMinute=float(sale['perMinute']),
                revenue=float(sale['revenue']),cash=float(sale['cash']))
            group.append(entry)
            portfolio.append(entry)
        pairs=[r for r in trade['b2b-by-pair'] if r['start']==start]
        assert sum(r['minor'] for r in pairs)==round(float(interval['b2b'])*100)
        measured=summary_stats(group)
        assert measured['plants']==int(interval['plants']) and measured['active']==int(interval['producing'])
        # После --load состояние охватывает весь мир, измеритель времени только текущий процесс.
        timing=None if start<int(tables['runs'][0]['start']) else speeds[start,]
        periods.append({**interval,**market(pairs),**measured,'treasury':money(cash),'owners':owners,
            **{k:None if timing is None else timing[k] for k in ['cpu','seconds','tps','peakMiB','policy','core','checkpointMs']}})
    add_stops(periods,diag)
    tables['periods']=periods
    tables['portfolio']=portfolio
    tables['facilities']=[dict(world=key,actor=b['ownerId']['value'],plant=e,sector=b['typeId'],level=b['level'],
        x=b['position']['x'],z=b['position']['z'],start=min((t for t,_ in levels[e]),default=0),
        units=total[e,'load'],work=total[e,'work'],line=total[e,'line'],load=pct(total[e,'work'],total[e,'line']))
        for e,b in buildings.items()]
    tables['groups']=[]
    for start in range(0,end,STEP):
        for size in (1,2,3,4):
            group=[p for p in portfolio if p['start']==start and min(4,p['plants'])==size]
            if group:
                tables['groups'].append(dict(world=key,start=start,end=start+STEP,size=str(size) if size<4 else '4+',
                    members=' '.join(str(x['actor']) for x in group),n=len(group),**summary_stats(group)))
    out.mkdir(exist_ok=True,parents=True)
    for name, items in tables.items():
        write(out/(name+'.csv'),items)
    print(key,'pairs',market(trade['b2b-by-pair'])['pairs'],'paid',round(sum(float(r['paid']) for r in periods),2),
          'b2b',sum(x['minor'] for x in trade['b2b-by-pair'])/100,'cash',money(cash),flush=True)


def summary_stats(group):
    def total(k):
        return sum(x[k] for x in group)
    d={k:round(total(k),2) for k in ('plants','active','never','units','work','line','starved','atMine','travel',
         'handling','harvest','remainderBusy','loaded','idle','machines','machineOutput','machineWork','machineTime',
         'manualInput','truckInput','regularTrips','multiTrips','sameResourceTrips','multiDelivery','multiWages',
         'operating','investment','revenue')}
    n=len(group)
    return dict(**d,plantsMean=round(d['plants']/n,3),perOwnerMinute=round(total('perMinute')/n,4),
                travelPct=pct(d['travel'],STEP*n),manualPct=pct(d['handling']+d['harvest'],STEP*n),
                automaticPct=pct(d['truckInput'],d['manualInput']+d['truckInput']),utilization=pct(d['work'],d['line']))


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('sources',type=Path,nargs='+')
    parser.add_argument('--inspect',action='store_true')
    parser.add_argument('--stopped-at',type=int,help='Только преднамеренно остановленный префикс')
    a=parser.parse_args()
    for path in a.sources:
        compare(path,a.out/path.name,path.name=='O42',a.inspect,a.stopped_at)

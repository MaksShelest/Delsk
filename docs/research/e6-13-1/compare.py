"""Итог из таблиц extract.py и опубликованных контролей. Запуск из VALIDATION.md."""
import json
from pathlib import Path
import sys
from extract import HERE, load
from report import save

OLD=HERE.parent/'e6-13/data'
ORIGINAL=HERE.parent/'e6-12/data'
DATA=HERE/'data'
WORLDS=('H42','G42','K42')
SOURCES={'H':ORIGINAL,'G':OLD}

def total(rows,k):
    return round(sum(float(x[k]) for x in rows),2)

def portion(n,d):
    return round(100*n/d,3) if d else 0

def rows(root,w,name):
    folder=SOURCES[w[0]] if w[0] in SOURCES else root/'tables'/w
    return [x for x in load(folder,name) if x['world']==w]

def stops(cars):
    return sum(json.loads(r['reasons']).get('UserPaused',0) for r in cars)

def metrics(root,w,start,end):
    def cover(which):
        return [r for r in rows(root,w,which) if start<=int(r['start']) and int(r['end'])<=end]
    p,c=cover('periods'),cover('city')
    assert len(p)==len(c)==(end-start)//10000
    assert all(int(x['owners'])==11 for x in p)
    assert all(int(x['error'])==0 for x in c)
    values={k:total(p,k) for k in ('paid','resident','municipal','b2b','export','internal','operating',
        'investment','trades','b2bUnits','work','line','noSpaceTicks','noInputsTicks','travel','idle',
        'truckInput','manualInput','trips','business','units')}
    r=dict(world=w,start=start,end=end,residents=int(c[-1]['residents']),**values)
    for k in ('trades','b2bUnits','work','line','noSpaceTicks','noInputsTicks','travel','idle',
              'truckInput','manualInput','trips','units'):
        r[k]=int(r[k])
    assert abs(r['paid']-r['internal']-r['export']-total(p,'tech'))<.01
    assert abs(r['internal']-r['resident']-r['municipal']-r['b2b'])<.01
    r.update(share=portion(r['internal'],r['paid']),after=round(r['operating']-r['investment'],2),
             perMinute=round(r['operating']*60/11/(end-start),3),load=portion(r['work'],r['line']),
             blocked=portion(r['noSpaceTicks'],r['line']),noInputs=portion(r['noInputsTicks'],r['line']),
             travelPct=portion(r['travel'],11*(end-start)),
             automaticPct=portion(r['truckInput'],r['truckInput']+r['manualInput']),
             localPct=portion(total(c,'localUnits'),total(c,'demand')),
             capacityPct=portion(total(c,'volumeTicks'),total(c,'capacityTicks')),
             vehicleTicks=int(total(c,'vehicleTicks')),
             activeVehiclesPct=portion(total(c,'activeVehicleTicks'),total(c,'vehicleTicks')),
             plants=int(p[-1]['plants']),never=int(p[-1]['never']))
    if start==0 and end==70000:
        cars=rows(root,w,'vehicle-usage')
        r.update(vehicles=len(cars),paused=stops(cars))
    # Для двух старых миров сравниваем пересчёт с опубликованными итогами.
    if w in WORLDS[:2] and (end==70000 or start==0 and end<=20000):
        ref=next(x for x in load(OLD,'comparison') if x['world']==w and int(x['start'])==start and int(x['end'])==end)
        for k in r.keys() & ref.keys()-{'world'}:
            if ref[k]:
                assert abs(float(ref[k])-r[k])<=.002,(w,start,end,k,ref[k],r[k])
    return r

def actors(root,w):
    portfolio=rows(root,w,'portfolio')
    base={(x['actor'],x['start']):x for x in rows(root,'H42','portfolio')}
    deals=rows(root,w,'b2b-by-pair')
    facilities=rows(root,w,'facilities')
    cars=rows(root,w,'vehicle-usage')
    baseline=metrics(root,w,0,70000)
    assert all(x['seller']!=x['buyer'] for x in deals)
    assert abs(total(deals,'minor')/100-baseline['b2b'])<.01
    assert abs(total(portfolio,'operating')-baseline['operating'])<.01
    for actor in range(1,12):
        def own(table,field='actor'):
            return [r for r in table if int(r[field])==actor]
        p=own(portfolio)
        sites=own(facilities)
        assert len(p)==7
        sales,buys=own(deals,'seller'),own(deals,'buyer')
        fv=own(cars)
        profit,invest=total(p,'operating'),total(p,'investment')
        avoided=idle=0
        for obs in p:
            old=base[obs['actor'],obs['start']]
            for record in (old,obs):
                assert total([record],'travel')+sum(int(record[k]) for k in ('idle','harvest','handling','remainderBusy'))==10000
            shorter=max(0,int(old['travel'])-int(obs['travel']))
            avoided+=shorter
            idle+=min(shorter,max(0,int(obs['idle'])-int(old['idle'])))
        yield dict(world=w,actor=actor,opening=p[0]['opening'],plants=len(sites),
                   assets=' '.join(b['sector']+b['level'] for b in sites),
                   operating=profit,investment=invest,after=round(profit-invest,2),
                   cash=float(p[-1]['cash']),paid=total(p,'revenue'),
                   b2b=round(total(sales,'minor')/100,2),bought=round(total(buys,'minor')/100,2),
                   customers=len({x['buyer'] for x in sales}),suppliers=len({x['seller'] for x in buys}),
                   load=portion(total(p,'work'),total(p,'line')),travel=portion(total(p,'travel'),70000),
                   idle=int(total(p,'idle')),vehicles=len(fv),paused=stops(fv),
                   shorter=avoided,overlapIdle=idle,overlapActive=avoided-idle,
                   automatic=portion(total(p,'truckInput'),total(p,'truckInput')+total(p,'manualInput')))

def detail(root,w,log):
    source={k:json.loads(v) for _,k,v in (l.split(' ',2) for l in log.read_text().splitlines() if l.startswith('OBS '))}
    assert source['world']==w
    run=rows(root,w,'runs')[0]
    assert source['state']==run['state']
    for truck in source['trucks']:
        start=truck['start']
        periods=[x for x in rows(root,w,'b2b-by-pair') if int(x['start'])>=start]
        volume=truck['departureVolume']
        legs,empty=truck['legs'],truck['emptyLegs']
        # У всех машин в опыте одна и та же вместимость. Отмечаем нарушение допущения.
        assert truck['departureCapacity']==100*legs and truck['potential']==100*truck['distance']
        r=dict(world=w,start=start,**{k:v for k,v in truck.items() if k!='start'},
               departurePct=portion(volume,truck['departureCapacity']),
               loadedDeparturePct=portion(volume,100*(legs-empty)),
               emptyLegPct=portion(empty,legs),emptyDistancePct=portion(truck['empty'],truck['distance']),
               loadedDistPct=portion(truck['work'],truck['potential']-truck['emptyCapacityDistance']),
               below20Loaded=portion(truck['below20']-empty,legs-empty),
               volumePerCycle=round(truck['delivered']/truck['cycles'],3),
               per1000=round(1000*truck['cycles']/truck['delivered'],3),
               wholesale=round(total([x for x in periods if x['channel']=='wholesale'],'minor')/100,2),
               pairs=len({(x['seller'],x['buyer']) for x in periods}))
        for item in ('flour','plank','steel','lubricant'):
            r[item]=round(total([x for x in periods if x['item']==item],'minor')/100,2)
        if not start:
            speed=rows(root,w,'speed')
            assert len(speed)==7
            r.update(dispatch=sum(t['trips'] for t in source['dispatch'].values()),
                     upToTwo=sum(t['small'] for t in source['dispatch'].values()),
                     **source['ledger'],**source['idle'],**source['flourChoice'],
                     paidWait=source['owner']['paidWaitTicks'],backhauls=source['owner']['backhauls'],
                     ownerTrips=source['owner']['trips'],cpu=run['cpu'],wall=run['wall'],maxMiB=run['maxMiB'],
                     state=source['state'],controller=run['controller'],
                     policySeconds=total(speed,'policy'),observationSeconds=total(speed,'observations'),
                     coreSeconds=total(speed,'core'),allocatedMiB=total(speed,'allocationMiB'),
                     lastTps=speed[-1]['tps'],usedLubricant=source['maintenance'].get('lubricant',0),
                     usedSpare=source['maintenance'].get('spare',0))
        yield r

def build(root,worlds=WORLDS):
    controls=load(OLD,'comparison')
    output=[]
    owners=[]
    diagnostics=[]
    for w in worlds:
        intervals=[(0,70000)]+[(s,s+10000) for s in range(0,70000,10000)]
        output.extend(metrics(root,w,start,end) for start,end in intervals)
        owners.extend(actors(root,w))
        diagnostics.extend(detail(root,w,root/({'H42':'h2','G42':'g','K42':'k'}[w]+'.log')))
    save(DATA,'windows',output)
    save(DATA,'owners',owners)
    save(DATA,'diagnostics',diagnostics)
    keys='world start end residents paid b2b trades share operating after load blocked travelPct automaticPct localPct capacityPct activeVehiclesPct'.split()
    controls=[r for r in controls if r['world'] in ('H42','G42','H100','G100','H101','G101') and r['end']=='20000']
    for w in ['K42','K100','K101']:
        if rows(root,w,'periods'):
            controls.append(metrics(root,w,0,20000))
    save(DATA,'stability',({k:r[k] for k in keys} for r in controls))

if __name__=='__main__':
    build(Path(sys.argv[1]),sys.argv[2:] or WORLDS)

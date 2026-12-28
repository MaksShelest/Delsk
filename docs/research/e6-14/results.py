"""Итог из таблиц прошедших проверку миров и сохранённых контролей."""
from pathlib import Path
import sys
import json

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/'e6-13-1'))
import compare as controls
from report import save, load, read
from freight import measured

DATA=HERE/'data'
REFERENCE=HERE.parent/'e6-13-1/data'
OLD=controls.WORLDS
pct=controls.portion
total=controls.total


def by_owner(root,w,start):
    def group(name):
        return [r for r in controls.rows(root,w,name) if int(r['start'])>=start]
    portfolio=group('portfolio')
    deals=group('b2b-by-pair')
    for actor in range(1,12):
        own=[r for r in portfolio if int(r['actor'])==actor]
        sales=[r for r in deals if int(r['seller'])==actor]
        bought=[r for r in deals if int(r['buyer'])==actor]
        assert len(own)==(70000-start)//10000
        assert all(int(x['seller'])!=int(x['buyer']) for x in sales)
        assert sum(total(own,k) for k in ('travel','handling','idle','harvest','remainderBusy'))==70000-start
        op=total(own,'operating')
        investment=total(own,'investment')
        yield dict(world=w,start=start,end=70000,actor=actor,opening=own[0]['opening'],plants=own[-1]['plants'],
                   sectors=own[-1]['sectors'],levels=own[-1]['levels'],output=int(total(own,'units')),
                   paid=total(own,'revenue'),b2b=round(total(sales,'minor')/100,2),
                   bought=round(total(bought,'minor')/100,2),customers=len(set(x['buyer'] for x in sales)),
                   suppliers=len(set(x['seller'] for x in bought)),operating=op,investment=investment,
                   after=round(op-investment,2),perMinute=round(op*60/(70000-start),3),cash=own[-1]['cash'],
                   load=pct(total(own,'work'),total(own,'line')),travel=pct(total(own,'travel'),70000-start),
                   idle=int(total(own,'idle')),handling=int(total(own,'handling')),
                   manual=int(total(own,'manualInput')),automatic=int(total(own,'truckInput')))


def key(r):
    return r['world'],int(r['start']),int(r['end'])


def supply(root,w):
    for start in (0,60000):
        lots=[d for d in controls.rows(root,w,'b2b-by-pair') if int(d['start'])>=start]
        products=[p for p in controls.rows(root,w,'products') if int(p['start'])>=start]
        for good in sorted({r['item'] for r in lots+products}):
            deals=[d for d in lots if d['item']==good]
            rows=[p for p in products if p['item']==good]
            yield dict(world=w,start=start,item=good,output=int(total(rows,'units')),
                       wholesale=round(total([d for d in deals if d['channel']=='wholesale'],'minor')/100,2),
                       b2b=round(total(deals,'minor')/100,2),units=int(total(deals,'units')),
                       pairs=len({(d['buyer'],d['seller']) for d in deals}),
                       imported=int(total(rows,'business')),cost=round(total(rows,'businessMinor')/100,2),
                       residents=round(total(rows,'residentMinor')/100,2),
                       municipal=round(total(rows,'municipalMinor')/100,2),
                       export=round(total(rows,'exportMinor')/100,2))


def standard_time(products,rule):
    # Единая корзина для всех миров. У каждой позиции одно и то же время
    # основного рецепта (ящики из доски, выпечка с молоком), одинаковый уровень.
    norm={}
    for line in load(DATA,'recipes'):
        if '_v' in line['recipe'] or line['recipe'] in ('glass_box','plastic_box','bake_curd','bake_cream'):
            continue
        level=max(3,int(line['unlock']))
        assert line['output'] not in norm
        norm[line['output']]=int(line[rule+'_ticks'].split('/')[level-1])/int(line['quantity'])
    return sum(int(p['units'])*norm[p['item']] for p in products if int(p['units']))


def performance(root,w,traffic):
    for start in [0,60000]:
        f=traffic[w,start,70000]
        m=controls.metrics(root,w,start,70000)
        accounts=list(by_owner(root,w,start))
        for k in ['paid','b2b','investment','operating','after']:
            assert abs(total(accounts,k)-m[k])<.01,(w,start,k,total(accounts,k),m[k])
        products=[r for r in controls.rows(root,w,'products') if int(r['start'])>=start]
        deals=[r for r in controls.rows(root,w,'b2b-by-pair') if int(r['start'])>=start]
        assert f['output']==m['units']==total(products,'units')==total(accounts,'output')
        assert total(products,'businessMinor')==f['importMoney']
        assert total(deals,'units')==m['b2bUnits']
        assert f['trips']==m['trips'],(w,start,f['trips'],m['trips'])
        sold=m['b2bUnits']+sum(int(total(products,k)) for k in ('resident','municipal','export','tech'))
        assert abs(sum(total(products,k+'Minor') for k in ('resident','municipal','export','tech'))/100+m['b2b']-m['paid'])<.01
        # Знаменатель — точное время существования площадок. Линии на одной площадке не удваивают её.
        scale=(70000-start)/f['plantTicks']
        base=standard_time(products,'P4')
        revised=standard_time(products,'P5')
        yield dict(world=w,start=start,end=70000,sites=f['sites'],siteEquivalents=round(1/scale,3),
                   output=m['units'],sold=sold,batches=f['batches'],paid=m['paid'],operating=m['operating'],
                   siteOutput=round(m['units']*scale,2),siteSold=round(sold*scale,2),
                   sitePaid=round(m['paid']*scale,2),siteOperating=round(m['operating']*scale,2),
                   siteMinute=round(m['operating']*60/f['plantTicks'],3),
                   unitsPer1000Working=round(m['units']*1000/m['work'],2),
                   unitsPer1000Line=round(m['units']*1000/m['line'],2),
                   atP4Per1000=round(1000*base/m['line'],2),atP5Per1000=round(1000*revised/m['line'],2),
                   productionWages=f['productionWages']/100,energy=f['energy']/100,
                   pairs=len(set((r['buyer'],r['seller'])for r in deals)),
                   wholesale=f['wholesaleMoney']/100,tech=total(products,'techMinor')/100,
                   wagesPerUnit=round(f['productionWages']/100/m['units'],4),
                   starvedPct=m['noInputs'],blockedPct=m['blocked'],load=m['load'])


def freight(f):
    wages=f['LogisticsWages']/100
    fees=f.get('RoadPrincipal',0)/100
    return dict(world=f['world'],start=f['start'],end=f['end'],
        deliveredUnits=f['deliveredUnits'],volume=f['physical'],v118=f['oldScale'],trips=f['trips'],
        per1000=round(f['trips']*1000/f['oldScale'],3),avgUnits=round(f['deliveredUnits']/f['trips'],3),
        avg118=round(f['oldScale']/f['trips'],3),wages=wages,road=fees,
        perUnit=round((wages+fees)/f['deliveredUnits'],4),per118=round((wages+fees)/f['oldScale'],4),
        direct=f['direct'],smallPct=pct(f['small'],f['direct']),multi=f.get('itineraries',0),
        combined=f.get('combined',0),extraDrops=f.get('extraDrops',0),
        truckCycles=f['cycles'],truckUnits=f.get('truckunits',''),truckVolume=f['delivered'],
        truck118=f['truckdelivered118'],truckPer1000=round(1000*f['cycles']/f['truckdelivered118'],3),
        truckPay=f['payroll']/100,truckMean118=round(f['truckdelivered118']/f['cycles'],3),
        emptyPct=pct(f['empty'],f['distance']),loadedPct=pct(f['work'],f['potential']-f['emptyCapacityDistance']),
        loaded118Pct=pct(f['truckwork118'],f['potential']-f['emptyCapacityDistance']),
        departurePct=pct(f['departureVolume'],f['departureCapacity']),
        urgent=f.get('urgentTrips',0))


def lots(f,stem):
    n=f.get(stem+'Payments',0)
    q=f.get(stem+'Quantity',0)
    return dict(world=f['world'],start=f['start'],end=f['end'],channel=stem,
                payments=n,coins=f.get(stem+'Money',0)/100,units=q,mean=round(q/n,3) if n else '',
                p50=f.get(stem+'50',0),p90=f.get(stem+'90',0),maximum=f.get(stem+'100',0),
                over12=f.get(stem+'Over12',0),smallPct=pct(f.get(stem+'Small',0),n))


def generate(root,kroot,out,prior=False):
    raw=[{k:(v if k in ('world','state') else int(v))for k,v in x.items()if v!=''}for x in load(DATA,'freight-reference')]
    windows=load(REFERENCE,'windows')
    full=load(REFERENCE,'owners')
    stability=load(REFERENCE,'stability')
    worlds=list(OLD)
    if not prior:
        worlds.append('L42')
        for w in ['L42','L100','L101']:
            progress=read(root/w/'run/run-progress.json')
            assert progress['tick']==(70000 if w=='L42' else 20000)
            raw.extend(measured(root/w,w))
            m=controls.metrics(root,w,0,20000)
            stability.append({k:m[k] for k in stability[0]})
        windows.append(controls.metrics(root,'L42',0,70000))
        windows.extend(controls.metrics(root,'L42',t,t+10000)for t in range(0,70000,10000))
        full.extend(controls.actors(root,'L42'))
        save(out,'freight-observed',[r for r in raw if r['world'].startswith('L')])
        for table in ('facilities','vehicle-usage','builds','runs','speed'):
            save(out,table,(r for w in ('L42','L100','L101') for r in load(root/'tables'/w,table)))
    freight_data={key(f):f for f in raw}
    annual=[]
    actors=[]
    for w in worlds:
        source=kroot if w=='K42' else root
        annual.extend(performance(source,w,freight_data))
        for t in (0,60000):
            actors.extend(by_owner(source,w,t))
    assert len(actors)==22*len(worlds)
    save(out,'windows',windows)
    save(out,'supply',(row for w in worlds for row in supply(kroot if w=='K42' else root,w)))
    save(out,'owners',actors)
    save(out,'assets',full)
    save(out,'stability',stability)
    save(out,'productivity',annual)
    save(out,'transport',map(freight,raw))
    save(out,'orders',(lots(r,channel)for r in raw for channel in ('import','wholesale')))


if __name__=='__main__':
    generate(Path(sys.argv[1]),Path(sys.argv[2]),Path(sys.argv[3])if len(sys.argv)>3 else DATA,'--prior' in sys.argv)

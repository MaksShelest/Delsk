"""Расчёт по фактическим журналам. Неполные миры остаются в реестре."""
from collections import Counter,defaultdict
from pathlib import Path
import json,sys
DOC=Path(__file__).resolve().parent
sys.path.insert(0,str(DOC.parent/'e6-8-1'))
sys.path.insert(0,str(DOC.parents[2]/'scripts'))
from research_activity import Activity
from collect import measure,event_tables,write,read,sha,records,ONCE

def report(root,out):
    out.mkdir(parents=True,exist_ok=True)
    data=defaultdict(list)
    cases=[]
    ONCE.add('LogisticsPurchase')
    for f in sorted(root.glob('?-*-*-*')):
        cost=read(f/'cost.json')
        if cost.get('exit')!=0:
            cases.append(dict(case=f.name,failed=cost.get('exit','pending')))
            continue
        path=f/'run'
        scenario=read(path/'scenario.json')
        assert scenario['population']==200 and scenario['id']=='long_tract_v3'
        assert len(scenario['participants'])==10 and all(a['cashMinor']==30000 for a in scenario['participants'])
        assert scenario['economy']['movement']['movementPercent']==120 and not scenario['economy']['workshops'].get('trial')
        base={r['id']:r['basePriceMinor'] for r in scenario['items']}
        tables=defaultdict(list)
        meta=measure(f,base,tables)
        meta.update(command=cost['command'],scenario=sha(path/'scenario.json'))
        row=tables['worlds'][0]
        diag=read(path/'economy-diagnostics.json')
        event_tables(f,base,tables,diag,row,public_buyers={p['id'] for p in scenario['participants']}
            if scenario['economy']['industry']['supply'].get('living') else ())
        world=read(path/'final-state.json')
        if scenario['economy']['industry']['supply'].get('living'):
            active=Activity(scenario,world)
            for event in records(path/'events.jsonl'):
                active.observe(event)
            for r in active.result()['windows']:
                data['activity'].append(dict(world=f.name,**r))
        vehicles=world['logistics']
        porters=[l for l in vehicles if not l.get('vehicleId')]
        row.update(positions=len(porters),activePorters=sum(l['completedTrips']>0 for l in porters),
            porterTrips=sum(l['completedTrips'] for l in porters),fleetTrips=sum(l['completedTrips'] for l in vehicles if l.get('vehicleId')),
            delegated=sum('delegation' in e for e in world['enterprises']),
            busy=sum(r['personalTicks'] for r in tables['owners']),
            regional=sum(r['minor'] for r in tables['flows'] if r['reason']=='RegionalGrant')/100)
        row['beforeRegion']=round(row['recurring']-row['regional'],2)
        print({k:row[k] for k in ('npc','internal','exports','coverage','local','load','noSpace','noInputs','output','afterInvestment','second','delegated','porterTrips','fleetTrips','recurring','idleStock')},flush=True)
        for k,v in tables.items():
            data[k].extend(v)
        cases.append(meta)
    for k in ('activity','worlds','actual','periods','turnover','flows','staff','service','owners','goods','consumption',
              'items','owner_periods','expansion','speed','deals','wholesale','decisions','windows'):
        if data[k]:write(out/(k+'.csv'),data[k])
    (out/'protocol.json').write_text(json.dumps(cases,indent=2,ensure_ascii=False)+'\n')

if __name__=='__main__':report(*map(Path,sys.argv[1:]))

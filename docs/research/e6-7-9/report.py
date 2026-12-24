"""Сводка только по закрытым опытам Runner. Вызов из корня проекта после matrix.py."""
import csv
from collections import Counter
import hashlib
import json
from pathlib import Path
import shutil
import statistics
import sys

DOC=Path(__file__).resolve().parent
DATA=DOC/'data'
sys.path.insert(0,str(DOC.parents[2]/'scripts'))
from research_households import describe
from research_industry import industry


def load(path):
    return json.loads(path.read_bytes())


def save(name, value):
    (DATA/name).write_text(json.dumps(value,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')


def write(name,rows):
    with (DATA/name).open('w',encoding='utf-8',newline='') as f:
        out=csv.DictWriter(f,fieldnames=list(dict.fromkeys(k for r in rows for k in r)),lineterminator='\n')
        out.writeheader()
        for row in rows:
            out.writerow({k:json.dumps(v,ensure_ascii=False,sort_keys=True,separators=(',',':')) if isinstance(v,(dict,list)) else v
                          for k,v in row.items()})


def catalog(root):
    profiles=root/'profiles'
    source=profiles/'real-v1-15.json'
    shutil.copyfile(source,DATA/'profile-1.15.json')
    w=load(source)['world']
    rules=w['rules']
    old=load(profiles/'real-v1-14.json')['world']
    before={r['id']:r['basePriceMinor'] for r in old['items']}
    prices={r['id']:r['basePriceMinor'] for r in w['items']}
    imports={i['itemId']:i['unitPriceMinor'] for i in rules['productionContent']['imports']}
    assert before.keys()==prices.keys() and len(prices)==47
    write('prices.csv',[dict(item=k,v114=before[k],v115=p,terminal=imports.get(k)) for k,p in prices.items()])
    with (DOC.parent/'e6-7-8/data/recipes115.csv').open(encoding='utf-8') as f:
        source={r['id']:r for r in csv.DictReader(f)}
    versions={r['recipeId']:r for r in rules['productionContent']['versions']}
    sectors={r['recipeId']:i['id'] for i in rules['development']['industries'] for r in i['products']}
    buildings={b['id']:b['levels'] for b in w['buildingTypes']}
    basis={r['id']:r for r in rules['workshops']['schedule']}
    result=[]
    for r in w['recipes']:
        k=r['id']
        v=versions[k]
        industry=sectors[k]
        level=buildings[industry][v['technologyLevel']-1]
        original=source[k]
        pct={'materials':75,'chemical':65,'metallurgy':65,'dairy':65,'woodworking':65}.get(industry,100)
        t=r['fullStaffTicks']
        inputs={m['itemId']:m['quantity'] for m in r['inputs']}
        assert inputs==json.loads(original['inputs']) and r['outputQuantity']==int(original['q']),k
        assert t==(basis[k]['ticks'] if v['version']==1 else max(1,(int(original['ticks'])*pct+50)//100)),k
        assert r['energyPerBatchMinor']==r['baseFullStaffTicks']*2
        result.append(dict(id=k,base=v['baseRecipe'],industry=industry,version=v['version'],technology=v['technologyLevel'],
            inputs=inputs,output=r['outputItem'],units=r['outputQuantity'],ticks=t,unitsPerMinute=round(60*r['outputQuantity']/t,4),
            serviceTicks=r['baseFullStaffTicks'],energy=r['energyPerBatchMinor'],staff=r['requiredStaff'],minimum=r['minimumStaff'],
            inputCapacity=level['inputCapacity'],outputCapacity=level['outputCapacity'],inputValue=sum(prices[i]*n for i,n in inputs.items()),
            outputValue=prices[r['outputItem']]*r['outputQuantity']))
    assert len(result)==108 and len(set(sectors.values()))==8
    write('recipes.csv',result)


def collect(folder,tables):
    directory=folder/'run'
    def read(name):
        return load(directory/(name+'.json'))
    cost=load(folder/'cost.json')
    arm,seed,ticks,mode=folder.name.split('-')
    key=arm+seed
    s=read('summary')
    manifest=read('manifest')
    d=read('economy-diagnostics')
    settings=read('resolved-settings')
    assert cost['exit']==0 and s['status']=='succeeded' and s['tick']==int(ticks) and s['researchMode']==mode
    assert manifest['cleanComparisonEligible'] and manifest['economyProvenance']['profileFileSha256']==cost['profile']
    assert manifest['participantCount']==10 and settings['movementSpeedMultiplier']==1 and manifest['seed']==int(seed)
    assert d['stateHash']==s['stateHash'] and d['observedTicks']==s['tick'] and industry(d,read('services'))
    x=describe(settings,{},d)['experiment']
    c=d['community'][-1]['city']
    data=c['data']
    facts=data.get('facts') or {}
    regular=data['consumers']['totals']
    durable=facts.get('purchases',[])
    assert c['error']==0 and all(g['error']==0 for g in x['goods'])
    assert c['residents']==c['privateJobs']+c['unemployed']+sum(data['jobs'])
    assert c['residents']==(80 if arm=='A' else 200) and not data['shortfall']
    assert sum(r['units'] for r in x['production'])==sum(r['produced'] for r in x['goods'])
    def total(rows,k):
        return sum(r.get(k,0) for r in rows)
    def coverage(rows):
        need=total(rows,'demand')
        local=total(rows,'localUnits')
        foreign=total(rows,'importUnits')
        waiting=total(rows,'pending')
        failed=sum(total(rows,k) for k in ('noStock','noMoney','tooDear'))
        assert need==local+foreign+waiting+failed
        return dict(need=need,local=local,imports=foreign,pending=waiting,unmet=failed,
            coverage=round(100*(local+foreign)/need,4) if need else None)
    basket=coverage(regular)
    big=coverage(durable)
    for name,obj,rows in [('regular',basket,regular),('durable',big,durable)]:
        final=Counter()
        for miss in x['misses']:
            if miss['stage']=='final' and miss['basket']==name:
                final[miss['item']]+=miss['units']
        assert sum(final.values())==obj['unmet']
        for item in rows:
            assert final[item['item']]==coverage([item])['unmet']
    assert x['net']==c['paid']+sum(data['wallet'])+data['living']['savings']+facts.get('durablePaid',0) or arm!='C'
    flows=Counter()
    for r in d['payments']:
        flows[r['reason']]+=r['minor']
    assert flows['ConsumerImport']+flows['ResidentPurchase']==c['paid']
    assert flows['DurableImport']+flows['DurablePurchase']==facts.get('durablePaid',0)
    personal=Counter()
    with (directory/'agents.csv').open(encoding='utf-8') as f:
        for r in csv.DictReader(f):
            personal[int(r['actor_id'])]+=r['busy']=='True'
    assert all(r['personalTicks']==personal[r['actor']] for r in x['owners'])
    private=sum(a['workingTicks'] for v in d['industrial']['windows'] for a in v['actors'].values())
    if facts:
        assert private==sum(facts['privateTicks'])
    idle=Counter()
    for r in x['lines']:
        idle.update(r['idle'])
    assert sum(idle.values())+total(x['lines'],'active')==total(x['lines'],'observed')
    paid=private+sum(v['publicStaffTicks'] for v in d['industrial']['windows'])
    assert not facts or paid==x['paidTicks']
    owners=x['owners']
    after=total(owners,'afterInvestment')
    start=total(owners,'initialCash')
    observed=total(x['lines'],'observed')
    row=dict(case=key,residents=c['residents'],private=c['privateJobs'],unemployed=c['unemployed'],
        paidTicks=paid,fte=round(paid/s['tick'],4),privateTicks=private,privatePay=x['privatePay'],gross=c['income'],net=x['net'],
        regular=c['paid'],durable=facts.get('durablePaid',0),savings=data['living']['savings'],wallet=sum(data['wallet']),
        localMinor=flows['ResidentPurchase'],importMinor=flows['ConsumerImport'],**basket,durableLocal=big['local'],
        durableImports=big['imports'],output=total(x['goods'],'produced'),batches=total(x['production'],'batches'),
        load=round(100*total(x['lines'],'active')/observed,4) if observed else None,missingInputs=idle['NoInputs'],
        missingStaff=idle['NoStaff']+idle['BelowMinimumCrew'],outputFull=idle['NoOutputSpace'],
        cashGrants=total(owners,'cashGrants'),materialSupport=flows['ProvincialMaterialSupply'],investment=total(owners,'investment'),
        before=total(owners,'beforeInvestment'),after=after,worldMinute=round(after*60/s['tick']/10,4),
        personalMinute=round(after*60/sum(personal.values()),4),returnPct=round(100*after/start,4),
        capital=total(owners,'capital'),comparable=total(owners,'comparableCapital'),treasury=c['treasury'],tax=c['tax'],
        money=c['total'],externalIn=c['externalIn'],externalOut=c['externalOut'],moneyError=c['error'],goodsError=0)
    for name,rows in [('owners',owners),('production',x['production']),('lines',x['lines']),('regular',regular),
                      ('durables',durable),('refusals',x['misses']),('goods',x['goods']),('sectors',x['sectors']+x['privateJobs'])]:
        if tables is not None:
            tables[name].extend(dict(case=key,**r) for r in rows)
    info=dict(case=folder.name,commit=manifest['commit'],profile=manifest['economyProfileId'],profileSha256=cost['profile'],
        projection=settings['economy']['vNext']['projectionPayloadSha256'],seed=int(seed),ticks=s['tick'],mode=mode,
        runtime=manifest['runtimeVersion'],configHash=manifest['configHash'],stateHash=s['stateHash'],
        controllerStateHash=s['controllerStateHash'],seconds=cost['seconds'],payments=dict(sorted(flows.items())),
        game=load(folder/'game.json'),controllersSha256=hashlib.sha256((folder/'controllers.json').read_bytes()).hexdigest())
    return row,info


def main(root):
    DATA.mkdir(exist_ok=True)
    catalog(root)
    from collections import defaultdict
    tables=defaultdict(list)
    meta=[]
    for arm in 'ABC':
        for seed in (42,100,101):
            folder=root/f'{arm}-{seed}-6000-fast'
            row,info=collect(folder,tables)
            tables['runs'].append(row)
            meta.append(info)
    for name,rows in tables.items():
        write(name+'.csv',rows)
    for seed in (42,100,101):
        batch=[r for r in meta if r['seed']==seed]
        assert all(r['game']==batch[0]['game'] and r['controllersSha256']==batch[0]['controllersSha256'] for r in batch)
    pairs=[collect(root/('C-42-300-'+mode),None) for mode in ('fast','scientific')]
    assert pairs[0][0]==pairs[1][0] and all(pairs[0][1][k]==pairs[1][1][k] for k in ['stateHash','controllerStateHash'])
    base=root/'C-42-6000-fast'
    cost=load(base/'cost.json')
    for info in meta+[p[1] for p in pairs]:
        assert info['commit']==meta[0]['commit'] and load(root/info['case']/'cost.json')['dlls']==cost['dlls']
    save('protocol.json',dict(assemblies=cost['dlls'],controllers=load(base/'controllers.json'),runs=meta,modes=[p[1] for p in pairs]))
    means=[]
    for arm in 'ABC':
        rows=[r for r in tables['runs'] if r['case'][0]==arm]
        means.append(dict(arm=arm,**{k:round(statistics.mean(r[k] for r in rows),4) for k in rows[0] if k!='case'}))
    write('means.csv',means)
    for row in means:
        print(row)


if __name__=='__main__':
    main(Path(sys.argv[1]))

"""Матрица E5.5. Все варианты передаются штатному Runner и общему Core."""
import argparse
import concurrent.futures
import json
from pathlib import Path
import subprocess
import time

def change(p, factors):
    p['id'] = 'vnext-lab-custom-1'
    world = p['world']
    rules = world['rules']
    c = rules['cityDemand']
    s = rules['enterpriseSupply']
    for key in factors.split('+'):
        if key.startswith('income'):
            if key == 'incomeD':
                c.update(dynamicShare=True)
            else:
                c.update(wagePercent=int(key[6:]), dynamicShare=False)
        elif key.startswith('aid'):
            c.update(aidPercent=int(key[3:]))
        elif key == 'reserve':
            c.update(targetedAid=False,reserveLimit=2)
        elif key == 'direct':
            c.update(targetedAid=True,reserveLimit=0)
        elif key.startswith('food'):
            c.update(pricePercent=int(key[4:]))
        elif key == 'old':
            s.update(cityPlanning=False)
        elif key == 'nomotor':
            s.update(mechanization=False)
        elif key == 'noplans':
            s.pop('continuous',None)
        elif key == 'nobuffer':
            s.update(replenish=False)
        elif key.startswith('buffer'):
            s['continuous'].update(targetBatches=int(key[6:]))
        elif key.startswith('load'):
            s['continuous'].update(dispatchLoadPercent=int(key[4:]))
        elif key == 'scarce':
            for site in world['resources']:
                if site['itemId'] in ['wood','grain','milk','stone']:
                    site['public']['capacity'] = min(60,site['public']['capacity'])
        elif key.startswith('manual'):
            world['harvestTicksPerUnit'] = int(key[6:])
        elif key.startswith('vehicle'):
            next(m for m in rules['fleet']['models'] if m['id']=='sputnik20')['capacityVolume']=int(key[7:])
        elif key.startswith('cart'):
            s.update(cartCapacity=int(key[4:]))
        elif key.startswith('batch'):
            for r in world['recipes']:
                if r['id'] in ['make_cheese','crush_stone','mill_flour','saw_planks']:
                    divisor = int(key[5:])
                    r['outputQuantity'] //= divisor
                    r['inputs'][0]['quantity'] //= divisor
                    for branch in rules['development']['industries']:
                        for product in branch['products']:
                            if product['itemId']==r['outputItem']:
                                product['xpPerUnit'] = round(100 / r['outputQuantity'])
        elif key == 'nodeficit':
            rules['productionContent']['trade'].update(enabled=False)
        else:
            raise ValueError(key)

def run(args, design):
    key, seed, count, ticks, version, world, mode, factors = design
    root = args.out
    name = root / (key+'.json')
    if name.exists():
        return
    dll = ['dotnet',str(args.dll)]
    profile = args.profiles / ('real-v1-'+version+'.json')
    if factors:
        doc = json.loads(profile.read_text())
        change(doc, factors)
        edited = name.with_suffix('.edit')
        profile = name.with_suffix('.profile')
        edited.write_text(json.dumps(doc,ensure_ascii=False))
        subprocess.run(dll+['--refresh-projection-hash',edited,profile],check=True)
    scenario = Path('scenarios/vnext/'+world+'.json')
    if world in ('Dirt','Improved','Highway'):
        scenario = root / (key+'.map')
        data=json.loads(Path('scenarios/vnext/long-tract-v3.json').read_text())
        data['layout']['mainRoadSurface']=world
        scenario.write_text(json.dumps(data,ensure_ascii=False))
    cmd = dll+['--study-e55' if ticks>10000 else '--study-e53',scenario,profile,seed,count,ticks,mode,'detail',name]
    with name.with_suffix('.log').open('x') as log:
        print(' '.join(map(str,cmd)),file=log,flush=True)
        started = time.monotonic()
        result = subprocess.run(list(map(str,cmd)),stdout=log,stderr=subprocess.STDOUT,check=False)
        print(f'exit={result.returncode} total={time.monotonic()-started:.3f}',file=log)
    if result.returncode:
        print('ERROR',key,flush=True)
        return key
    d=json.loads(name.read_text())
    windows=d['industrial']['windows']
    a=[a for w in windows for a in w['actors'].values()]
    def n(k): return sum(i[k] for i in a)
    m=windows[-1].get('living',{})
    print(key, d['cpuMs'], 'busy',round(100*n('advancedTicks')/max(1,n('lineTicks')),2),
          'batches',n('batches'),'paid',n('productSalesMinor'),'B2B',n('internalSalesMinor'),
          'city',m.get('residentPaidMinor'),m.get('aidPaidMinor'),'wait',d['delays'] if isinstance(d['delays'],int) else d['idleTicks'],flush=True)

def case(key,seed=42,n=3,t=10000,v='3',world='long-tract-v3',mode='ordinary',f=''):
    return key,seed,n,t,v,world,mode,f

def plan(group):
    if group == 'screen':
        for f in ['income0+aid0','income20','income60','income80','incomeD','aid0','reserve','direct','aid1','aid8','income0','food100','food120','manual1','cart80','batch2','noplans','nomotor','old','nodeficit']:
            yield case('s-'+f,t=3000,f=f)
    if group == 'pre':
        yield case('initial42')
        yield case('initial43',seed=43,t=5000)
    if group == 'candidate':
        for f in ['cart64+vehicle128','cart80+vehicle160','cart50+vehicle100']:
            yield case('k-'+f,t=6000,f=f)
    if group == 'long':
        yield case('D42',t=50000)
    if group == 'second':
        yield case('D43',seed=43,t=30000)
    if group == 'ordinary':
        for seed in [44,45,46,137,211,307]:
            yield case('D'+str(seed),seed=seed)
    if group == 'validation':
        for seed in [19579, 16093, 15969, 25523, 35639]:
            yield case('V'+str(seed),seed=seed)
    if group == 'holdout':
        for seed in [2027,3547,6151,8581,11939]:
            yield case('H'+str(seed),seed=seed)
    if group == 'roads':
        for i,world in [(0,'long-tract-v2'),(1,'Dirt'),(3,'Improved'),(4,'Highway')]:
            yield case('T'+str(i),world=world)
    if group == 'density':
        yield case('N10',n=10)
        yield case('N6',n=6)
    if group == 'solo':
        yield case('N1',mode='solo')
    if group == 'marathon':
        yield case('solo',t=100000,mode='solo')
    if group == 'contracts':
        yield case('N10final',n=10)
    if group == 'recheck':
        yield case('N10fix',n=10)
        yield case('repeat43',seed=43)
    if group == 'mix':
        for i,mode in enumerate(['dairy,materials,food','materials,food,dairy','food,dairy,materials',
                                 'materials,materials,materials','woodworking,dairy,materials']):
            yield case('R'+str(i),mode='ordinary@'+mode)
        yield case('valley',world='compact-valley-v2')
        yield case('strategic',mode='strategic')
    if group == 'stress':
        yield case('repeat',t=10000)
        yield case('scarce',f='scarce')
        yield case('manual',f='nomotor')
    if group == 'paired':
        # Те же города для оценки изменения экономики без изменения геометрии.
        for seed in [42,43,44,45,46,137,211,307,19579,16093,15969,25523,35639]:
            yield case('P'+str(seed),seed=seed,v='2')
    if group == 'clear':
        yield case('clear',seed=2027,t=20000)
    if group == 'regression':
        yield case('dense',n=10)
        yield case('six',n=6)
        yield case('check42')
    if group == 'speed':
        yield case('former',v='2',t=30000)
    if group == 'mills':
        # Разбор отставания относительно 1.2. Эти города больше не служат отбору параметров.
        for seed in [46,137,35639]:
            yield case('noDemand'+str(seed),seed=seed,f='income0+aid0')
            yield case('oldPolicy'+str(seed),seed=seed,f='old')
    if group == 'matched':
        # Один старт, финальная сборка, два независимых процесса для измерения затрат.
        for version in ('2','3'):
            yield case('time1'+version,v=version,t=30000)
    if group == 'millbuffer':
        for seed in [46,137,35639]:
            yield case('stockOne'+str(seed),seed=seed,f='buffer1')
    if group == 'serial':
        yield case('again13',v='3',t=30000)
    if group == 'previous':
        yield case('previous',v='3',t=20000)
    if group == 'ranking':
        yield case('ranking',v='3',t=20000)
    if group == 'queue':
        yield case('queue',seed=2027,t=20000)
    if group == 'verify':
        # D42 уже прошёл проверку на этой же сборке в группе stress.
        for seed in [43,44,45,46,137,211,307]:
            yield case('Z'+str(seed),seed=seed)
    if group == 'control':
        for version in ('1','2'):
            for i in [3,2]:
                yield case('c'+version+'-v'+str(i),v=version,world='long-tract-v'+str(i))

if __name__ == '__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('dll',type=Path)
    parser.add_argument('profiles',type=Path)
    parser.add_argument('out',type=Path)
    parser.add_argument('group')
    parser.add_argument('--jobs',type=int,default=2)
    args=parser.parse_args()
    args.out.mkdir(parents=True,exist_ok=True)
    matrix=list(plan(args.group))
    if not matrix: raise ValueError(args.group)
    (args.out/(args.group+'.matrix')).write_text(json.dumps(matrix,indent=2))
    with concurrent.futures.ThreadPoolExecutor(args.jobs) as pool:
        results=list(pool.map(lambda row: run(args,row),matrix))
    if any(results): raise SystemExit(1)

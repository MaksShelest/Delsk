"""Первые и последующие производственные корпуса по физическим идентификаторам E6.18.1."""
import argparse
import csv
import gzip
import json
from collections import defaultdict
from pathlib import Path
import re
import sys
from logistics import records

STEP=1000
SPAN=2*STEP
DATA=Path(__file__).parent/'data'
FIELDS='work lines batches output noInputs paused delivered'.split()
FILTER=re.compile(rb'"type":"(BuildingConstructed|WorkshopBatchStarted|ProductionCompleted)"')


def stream(path):
    if path.exists():
        return path.open(encoding='utf-8')
    return gzip.open(str(path)+'.gz','rt',encoding='utf-8')


def read(path):
    with stream(path) as f:
        return json.load(f)


def windows(path):
    """Читаем по одному объекту industrial.windows, не разворачивая весь экспорт."""
    decoder=json.JSONDecoder()
    with stream(path) as f:
        buf=f.read(65536)
        start=buf.index('"industrial":')
        pos=buf.index('"windows":[',start)+len('"windows":[')
        while True:
            buf=buf[pos:].lstrip(', \r\n\t')
            if len(buf)<65536:
                buf+=f.read(65536)
            if buf.startswith(']'):
                return
            try:
                row,pos=decoder.raw_decode(buf)
            except json.JSONDecodeError:
                more=f.read(65536)
                if not more or len(buf)>16<<20:
                    raise
                buf+=more
                pos=0
                continue
            yield row


def physical(run,horizon):
    state=read(run/'final-state.json')
    assert state['tick']==horizon
    owner={p['id']['value']:p['ownerId']['value'] for p in state['enterprises']}
    lines={u['id']:p['id']['value'] for p in state['enterprises'] for u in p['workshops']}
    types={x['id']['value']:x['typeId'] for x in state['buildings'] if x['kind']=='Production'}
    assert owner.keys()==types.keys() and set(lines.values())==set(owner)
    del state
    flows=defaultdict(dict)
    previous=0
    for w in windows(run/'economy-diagnostics.json'):
        start=w['startTick']
        assert start==previous and w['endTick']==start+STEP
        previous=w['endTick']
        for key,p in w['production'].items():
            uid=int(key)
            assert uid==p['enterprise'] and owner[uid]==p['actor']
            assert p['advanced']+sum(p['stops'].values())==p['lineTicks']
            flows[uid][start]=dict(work=p['advanced'],lines=p['lineTicks'],batches=p['batches'],output=p['output'],
                noInputs=p['stops'].get('NoInputs',0),paused=p['stops'].get('UserPaused',0),
                delivered=sum(i['delivered'] for i in p['inputs'].values()),ticks=p['ticks'],
                actual=0,units=0,items=set())
    assert previous==horizon
    built,open_batches={},{}
    completed=defaultdict(list)
    goods=defaultdict(list)
    for e in records(run/'events.jsonl',FILTER):
        uid,t,op=e['entityId'],e['tick'],e['type']
        if op=='BuildingConstructed':
            if uid in owner:
                assert owner[uid]==e['actorId']['value'] and types[uid]==e['reasonCode']
                built[uid]=t
        elif op=='WorkshopBatchStarted':
            open_batches[uid]=lines[int(e['reasonCode'])]
        else:
            plant=open_batches.pop(uid)
            assert owner[plant]==e['actorId']['value'] and built[plant]<t
            completed[plant].append(t)
            goods[plant].append(e['itemId'])
            entry=flows[plant][(t-1)//STEP*STEP]
            entry['actual']+=1
            entry['units']+=e['quantity']
            entry['items'].add(e['itemId'])
    assert built.keys()==owner.keys()
    for plant,rows in flows.items():
        for start,r in rows.items():
            assert (r['actual'],r['units'])==(r['batches'],r['output']), (plant,start,r)
    return owner,types,flows,built,completed,goods


def sample(rows,start,length=SPAN):
    if start is None or any(rows.get(i,{}).get('ticks')!=STEP for i in range(start,start+length,STEP)):
        return None
    return {f:sum(rows[i][f] for i in range(start,start+length,STEP)) for f in FIELDS}


def mature_windows():
    with (DATA/'maturity.csv').open() as f:
        return {r['world']:(int(r['start']),int(r['end'])) for r in csv.DictReader(f) if r['phase']=='after'}


def episodes(rows,cycles,goods,start,end):
    """Первое полное окно без работы после хотя бы одной готовой партии и следующий выпуск."""
    for i in range(start,end,STEP):
        if i in rows and rows[i]['ticks']==STEP and not rows[i]['work'] and cycles and cycles[0]<=i:
            n=next((k for k,t in enumerate(cycles) if t>i+STEP),len(cycles))
            return (i,rows[i]['noInputs'],rows[i]['paused'],goods[n-1],
                    cycles[n] if n<len(cycles) else None,goods[n] if n<len(cycles) else None)
    return (None,)*6


def peers(owners,actor,built,types,flows,before,after):
    """Одновременно действовавшие первые корпуса того же типа без второго до конца окна."""
    focus=types[owners[actor][0]]
    pairs=[]
    if after is not None:
        for a,plants in owners.items():
            if a==actor or types[plants[0]]!=focus or len(plants)>1 and built[plants[1]]<=after+SPAN:
                continue
            x=sample(flows[plants[0]],before-SPAN)
            y=sample(flows[plants[0]],after)
            if x and y:
                pairs.append((plants[0],x,y))
    stats={'peers':'|'.join(str(p[0]) for p in pairs)}
    for j,key in ((1,'peerBefore'),(2,'peerAfter')):
        for column in ('work','lines'):
            stats[key+'_'+column]=sum(p[j][column] for p in pairs)
    return stats


def collect(folder):
    run=folder/'run'
    assert read(folder/'cost.json')['exit']==0 and read(run/'run-progress.json')['phase']=='completed'
    summary=read(run/'summary.json')
    end=summary['tick']
    assert end%STEP==0 and summary['status']=='succeeded'
    owner,types,flows,built,cycles,goods=physical(run,end)
    mature_start,mature_end=mature_windows().get(folder.name,(None,None))
    owners=defaultdict(list)
    for p in sorted(built,key=lambda x:(built[x],x)):
        owners[owner[p]].append(p)
    for actor,plants in sorted(owners.items()):
        first=plants[0]
        for j,new in enumerate(plants[1:],1):
            t=built[new]
            launch=cycles[new][0] if cycles[new] else None
            before=((t-1)//STEP)*STEP
            after=((launch-1)//STEP+1)*STEP if launch else None
            prior=plants[:j]
            rivals=[p for p in built if owner[p]!=actor and types[p]==types[new] and built[p]<t]
            active=sum(any(before-SPAN<tick<=before for tick in cycles[p]) for p in rivals)
            established=[r for p in rivals if (r:=sample(flows[p],before-SPAN))]
            prior_items={item for p in rivals for i,r in flows[p].items()
                         if before-SPAN<=i<before for item in r['items']}
            f=flows[first]
            old=sample(f,before-SPAN)
            post=sample(f,after)
            later=sample(f,after+SPAN) if after is not None else None
            extra=sample(flows[new],after)
            tail=sample(f,end-SPAN) if after is not None and after<=end-SPAN else None
            row=dict(world=folder.name,end=end,hash=summary['stateHash'],actor=actor,rank=j+1,
                     first=first,firstType=types[first],new=new,newType=types[new],built=t,launch=launch,
                     firstAfter=next((x for x in cycles[first] if launch and x>launch),None),
                     nextBuild=built[plants[j+1]] if j+1<len(plants) else None,
                     ownerSameType=sum(types[p]==types[new] for p in prior),rivals=len(rivals),activeRivals=active,
                     fullRivals=len(established),rivalWork=sum(r['work'] for r in established),
                     rivalLines=sum(r['lines'] for r in established),rivalNoInputs=sum(r['noInputs'] for r in established),
                     beforeEnd=before,afterStart=after)
            row.update(peers(owners,actor,built,types,flows,before,after if post else None))
            for name,group in [('before',old),('after',post),('later',later),('tail',tail),('newAfter',extra)]:
                row.update({name+'_'+k:group[k] if group else None for k in FIELDS})
            # Общий товар считается только при фактическом выпуске в одном окне.
            same=set()
            market=set()
            early=set()
            early_market=set()
            if after is not None:
                for i in range(after,end,STEP):
                    if i<after+SPAN:
                        early.update(flows[new][i]['items'])
                    for p in built:
                        if p==new or p not in flows or i not in flows[p]:
                            continue
                        products=flows[new][i]['items']&flows[p][i]['items']
                        if p in prior:
                            same.update(products)
                        elif owner[p]!=actor:
                            market.update(products)
                            if i<after+SPAN:
                                early_market.update(products)
            row['newProducts']='|'.join(sorted(early)) if extra else ''
            row['priorProducts']='|'.join(sorted(prior_items&early)) if extra else ''
            row['rivalEarly']='|'.join(sorted(early_market)) if extra else ''
            row['sameProducts']='|'.join(sorted(same))
            row['rivalProducts']='|'.join(sorted(market))
            for tag,p in [('first',first),('new',new)]:
                gap=episodes(flows[p],cycles[p],goods[p],after or end,end)
                for k,v in zip(('Gap','GapNoInputs','GapPaused','PreviousItem','Restart','NextItem'),gap):
                    row[tag+k]=v
            row.update(matureStart=mature_start,matureEnd=mature_end)
            for tag,p in [('first',first),('new',new)]:
                row[tag+'Last']=cycles[p][-1] if cycles[p] else None
                observations=sample(flows[p],mature_start,mature_end-mature_start) if mature_end else None
                row.update({tag+'Mature_'+k:observations[k] if observations else None for k in FIELDS})
            yield row


def validate(rows):
    mature=mature_windows()
    with (DATA/'runs.csv').open() as f:
        runs={x['world']:x for x in csv.DictReader(f)}
    with (DATA/'owners.csv').open() as f:
        sites={(x['world'],x['actor']):[p.rsplit('-',1)[0] for p in x['sites'].split()
                                      if not p.startswith('shop-')] for x in csv.DictReader(f)}
    seen=set()
    for r in rows:
        key=(r['world'],r['actor'],r['rank'])
        assert key not in seen and r['hash']==runs[r['world']]['hash']
        seen.add(key)
        assert int(r['end'])==int(runs[r['world']]['ticks']) and r['first']!=r['new']
        assert int(r['rank'])>=2 and max(int(r['activeRivals']),int(r['fullRivals']))<=int(r['rivals'])
        assert int(r['rivalWork'])+int(r['rivalNoInputs'])<=int(r['rivalLines'])
        assert set(r['priorProducts'].split('|'))-{''}<=set(r['newProducts'].split('|'))
        assert set(r['rivalEarly'].split('|'))-{''}<=set(r['rivalProducts'].split('|'))
        if r['launch']:
            assert int(r['built'])<int(r['launch'])<=int(r['afterStart'])<=int(r['end'])
        for tag in ('first','new'):
            if r[tag+'Restart']:
                assert r[tag+'NextItem'] and int(r[tag+'Gap'])+STEP<int(r[tag+'Restart'])<=int(r['end'])
            if r[tag+'Last']:
                assert int(r[tag+'Last'])<=int(r['end'])
        if r['matureStart']:
            assert mature[r['world']]==(int(r['matureStart']),int(r['matureEnd']))
        for name in ('before','after','later','tail','newAfter','firstMature','newMature'):
            if r[name+'_lines']:
                assert int(r[name+'_lines'])>=SPAN
                assert sum(int(r[name+'_'+k]) for k in ('work','noInputs','paused'))<=int(r[name+'_lines'])
    worlds={x['world'] for x in rows}
    expected={(w,a,str(i)) for (w,a),s in sites.items() if w in worlds for i in range(2,len(s)+1)}
    assert seen and seen==expected
    for w in sorted(worlds):
        assert sum(len(s) for (world,_),s in sites.items() if world==w)==int(runs[w]['plants'])
        second=[x for x in rows if x['world']==w and x['rank']=='2']
        pairs=[x for x in second if x['before_lines'] and x['after_lines']]
        def percent(group):
            n=sum(int(x[group+'_lines']) for x in pairs)
            return f"{100 * sum(int(x[group+'_work']) for x in pairs) / n:.2f}" if n else '—'
        drops=sum(int(x['after_work'])*int(x['before_lines']) < int(x['before_work'])*int(x['after_lines'])
                  for x in pairs)
        print(w,len(second),len(pairs),drops,percent('before'),percent('after'),percent('newAfter'),file=sys.stderr)
    print('Проверено расширений',len(seen),file=sys.stderr)


if __name__=='__main__':
    if not __debug__:
        raise RuntimeError('Запустите без -O для проверки данных')
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folders',type=Path,nargs='*')
    parser.add_argument('--verify',action='store_true')
    args=parser.parse_args()
    if args.verify:
        with (DATA/'portfolio.csv').open() as f:
            validate(list(csv.DictReader(f)))
    elif args.folders:
        writer=None
        for folder in args.folders:
            for row in collect(folder):
                if not writer:
                    writer=csv.DictWriter(sys.stdout,fieldnames=row,lineterminator='\n')
                    writer.writeheader()
                writer.writerow(row)
            sys.stdout.flush()
    else:
        parser.error('Укажите каталоги запусков или --verify')

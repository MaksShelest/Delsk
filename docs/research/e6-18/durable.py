"""Дорогие покупки из сбережений. Сверка длинных миров на seed 42."""
import csv
import json
import re
import sys
import zipfile
from collections import Counter, defaultdict
from functools import lru_cache
from pathlib import Path
from logistics import records

DATA=Path(__file__).parent/'data'
sys.path.insert(0,str(DATA.parents[3]/'scripts'))
from research_decision_archive import verify_archive

START,END=72000,92000
ITEMS=('furniture','electronics','window')
FILTER=re.compile(rb'"itemId":"(furniture|electronics|window)"|"type":"DurableWindow"')
LEDGER=re.compile(rb'"reason":"Durable(Import|Purchase)"')


def jsonfile(path):
    with path.open() as f:
        return json.load(f)


def turns(run,volume,changes):
    """Только нужные поля фактических наблюдений №5 в двух соседних интервалах."""
    path=run/'decisions.dag.zip'
    marker=jsonfile(run/'decisions-storage.json')
    trade=run.parent.name=='trade42'
    expected=('7262acec8e6cfd45db6de33e605f8c426a5dec7953419b9156c80454149ce858' if trade else
              '93eac62430b923ba09282964983a88e7d44d70a46501cef8935992df5d700560')
    assert marker['archiveSha256']==expected
    with path.open('rb') as f:
        verify_archive(f,marker)
    out=defaultdict(Counter)
    with zipfile.ZipFile(path) as a:
        idx=json.loads(a.read('index.json'))
        assert idx['version']==1 and len(idx['rows'])==marker['turns']
        # Разбираем небольшие страницы доверенного экспорта и только выбранные ветви.
        @lru_cache(120)
        def nodes(page):
            return json.loads(a.read('nodes/'+str(page)))

        @lru_cache(1)
        def page(n):
            return json.loads(a.read('turns/'+str(n)))

        def node(i):
            assert 0<=i<idx['nodes']
            n,k=divmod(i,idx['nodePage'])
            return nodes(n)[k]

        @lru_cache(50000)
        def value(i):
            r=node(i)
            if r['kind']==0:
                return json.loads(r['json'])
            assert all(j<i for j in r['children'])
            children=[value(j) for j in r['children']]
            if r['kind']==1:
                return dict(zip(idx['shapes'][r.get('shape',0)],children,strict=True))
            if r['kind']==2:
                return children
            assert r['kind']==3
            return [x for part in children for x in part]

        if trade:
            # Проверка решения в момент публикации и в момент повторной выкладки.
            modes=Counter()
            signals={}
            for n,(tick,actor) in enumerate(idx['rows']):
                if actor!=5 or not (88472<=tick<88850 or tick in (90211,90301,90316)):
                    continue
                p,k=divmod(n,idx['turnPage'])
                entry=page(p)[k]
                d=json.loads(entry['metadata'])['decision']
                if not d['actions']:
                    continue
                action=d['actions'][0]
                if action['kind']!='SetShelf' or action['itemId']!='window':
                    continue
                assert changes.pop(tick+1)==(action['enabled'],action['unitPriceMinor'])
                if tick<88850:
                    modes[d['goal'],d['reason']]+=1
                    continue
                assert d['goal']=='Relist' and action['unitPriceMinor']==255
                root=value(entry['roots'][idx['fields'].index('retail')])
                x=next(x for x in root['consumerSignals'] if x['sales']['item']=='window')
                orders=[o for o in root.get('consumerOrders',[]) if o['item']=='window']
                signals[tick]=(x['meanLocalMinor'],x['meanImportMinor'],
                               [(o['id'],o['payable'],o['ceiling']) for o in orders])
            assert not changes and modes=={('Relist','StoredGoods'):35,('Withdraw','Rotate'):23,('Withdraw','EndWindow'):13}
            assert signals=={90211:(None,None,[(126834,1,255)]),90301:(255,None,[]),90316:(255,None,[])}
            print('Проверено по решениям №5',modes,signals,file=sys.stderr)
            return out
        for n,(tick,actor) in enumerate(idx['rows']):
            if actor!=5 or not START<=tick<END or tick%1000<500:
                continue
            p,k=divmod(n,idx['turnPage'])
            roots=dict(zip(idx['fields'],page(p)[k]['roots'],strict=True))
            assert value(roots['tick'])==tick and value(roots['participant'])['id']['value']==actor
            own=value(roots['buildings'])
            shop=next(b for b in own if b['typeId']=='shop')
            output=next(b for b in own if b['typeId']=='woodworking')['outputId']
            inventories={x['id']['value']:x for x in value(roots['inventories'])}
            bag=inventories[value(roots['participant'])['inventoryId']['value']]
            dest=inventories[shop['inputId']['value']]
            stock={x['itemId']:x['quantity']-x['reserved'] for x in inventories[output['value']]['stock']}
            r=node(roots['retail'])
            retail=dict(zip(idx['shapes'][r['shape']],r['children'],strict=True))
            shelves=[x['shelf'] for x in value(retail['offers']) if x['seller']==actor]
            assert shop['level']==1 and dest['capacity']==50 and len(shelves)==2
            assert sorted(x['item'] for x in shelves if x['open'])==['bread','plank']
            window='notice' if tick%1000>=800 else 'earlier'
            if window=='notice':
                notices=value(retail['residents'])[-3:]
                assert {x['itemId'] for x in notices if not x['municipal']}==set(ITEMS)
                for x in notices:
                    c=out[(tick//1000+1)*1000,x['itemId']]
                    c.setdefault('first',tick)
                    c.setdefault('firstPrice',x['unitPriceMinor'])
                    c['last']=tick
                    c['lastPrice']=x['unitPriceMinor']
            room=min(s['capacity']-s['occupiedVolume']-s['reservedCapacity'] for s in (bag,dest))
            for item in ('furniture','window'):
                c=out[(tick//1000+1)*1000,item]
                c[window]+=1
                if stock.get(item,0)>0:
                    c[window+'Stock']+=1
                    c[window+'Fits']+=room>=volume[item]
    return out


def door(scenario,rule,tick):
    """Цена действующего периода CapitalTrade.ImportCycle и ConsumerImportPrice в 1.21."""
    trade=scenario['economy']['productionContent']['trade']
    assert trade['enabled'] and trade['spreadPercent']==100
    mask=(1<<64)-1
    phase=scenario['seed']^14695981039346656037
    for ch in rule['itemId']:
        phase=((phase^ord(ch))*1099511628211)&mask
    period=tick//rule['refreshTicks']
    if period and (period+phase)%trade['cyclePeriods']<trade['shortagePeriods']:
        return 0
    x=(phase+period*0x9E3779B97F4A7C15)&mask
    x=((x^(x>>30))*0xBF58476D1CE4E5B9)&mask
    x=((x^(x>>27))*0x94D049BB133111EB)&mask
    index=(x^(x>>31))%201-100
    # В C# деление целых округляет к нулю.
    change=int(-index*trade['priceSwingPercent']/100)
    price=(rule['unitPriceMinor']*(100+change)+99)//100
    return (price*(100+scenario['economy']['industry']['logisticsPercent'])+99)//100


def trials(path):
    # Счётчики накопительные. Берём одинаковые ключи контрольной точки и финиша.
    data=path.read_bytes()
    start=data.index(b'"omitted":0,"counts":')+len(b'"omitted":0,"counts":')
    counts=json.JSONDecoder().raw_decode(data[start:start+2000000].decode('utf-8','ignore'))[0]
    return Counter({(x['item'],x['stage']):x['count'] for x in counts
                    if x['actor']==5 and x['item'] in ITEMS and x['goal']=='Decision.Trial'})


def collect(folder):
    run=folder/'run'
    control=folder.name=='long42'
    trade=folder.name=='trade42'
    assert folder.name in ('long42','trade42','cityLong42') and jsonfile(folder/'cost.json')['exit']==0
    assert jsonfile(run/'export-complete.json')['complete']
    summary=jsonfile(run/'summary.json')
    with (DATA/'runs.csv').open() as f:
        record=next(x for x in csv.DictReader(f) if x['world']==folder.name)
    end=int(record['ticks'])
    assert summary['status']=='succeeded' and summary['stateHash']==record['hash'] and summary['tick']==end
    del summary
    s=jsonfile(run/'scenario.json')
    policy=s['economy']['industry']['city']['policy']
    assert policy['durablePeriod']==1000 and policy['durableWait']==200 and policy['development']['extraShelf']
    assert [x['item'] for x in policy['durables']]==list(ITEMS)
    industry=next(b for b in s['buildingTypes'] if b['id']=='electronics')
    assert min(l['level'] for l in industry['levels'] if 'make_electronics' in l['additionalRecipeIds'])==4
    buildings=jsonfile(run/'final-state.json')['buildings']
    levels={'long42':[1,3,3,3], 'trade42':[3,3,3,4], 'cityLong42':[3,3,3,3,3,4]}
    assert sorted(b['level'] for b in buildings if b['typeId']=='electronics')==levels[folder.name]
    supply=s['economy']['industry']['supply']['living']
    assert supply['sharedMarket'] and supply['importPercent']==100
    imports={x['itemId']:x for x in s['economy']['productionContent']['imports'] if x['itemId'] in ITEMS}
    stock={i:x['package'] for i,x in imports.items()}
    if control:
        savings={x['tick']:x['community']['data']['living']['savings'] for x in
                 records(run/'economy-samples.jsonl',re.compile(rb'^\{"tick":(72000|92000),'))}
        print('Сбережения до и после',savings[START],savings[END],file=sys.stderr)
    refresh={i:0 for i in ITEMS}
    short={i:False for i in ITEMS}
    shelves={i:{} for i in ITEMS}
    windows=defaultdict(Counter)
    pays=Counter()
    changes={}
    low=Counter()
    early=[]
    for x in records(run/'events.jsonl',FILTER):
        t,k,i,q,m,why=(x[z] for z in ('tick','type','itemId','quantity','amountMinor','reasonCode'))
        if folder.name=='cityLong42' and t==6000 and k=='DurablePurchase':
            early.append((i,x['actorId']['value'],q,m))
        if k=='DurableWindow':
            for item in ITEMS:
                c=windows[t,item]
                c['limit']=q
                c['spent']=m
            continue
        c=windows[(t+999)//1000*1000,i]
        if k=='ImportStockRecalled':
            assert q==stock[i]
            stock[i]=0
        if k=='ImportRestocked':
            refresh[i]=t
            short[i]=why=='ImportShortage'
            stock[i]+=q
        if k in ('ImportPurchased','InstitutionImport','ConsumerImport','DurableImport'):
            stock[i]-=q
            assert stock[i]>=0
        if k=='ShelfChanged':
            c['changes']+=1
            if trade and i=='window' and x['entityId']==5 and (88473<=t<=88850 or t in (90212,90302,90317)):
                changes[t]=(why=='Open',m)
            if why=='Open':
                shelves[i][x['entityId']]=m
            else:
                shelves[i].pop(x['entityId'],None)
        if trade and i=='window' and 88473<=t<=88850:
            assert k!='ShelfSale' or x['entityId']!=5
        if trade and i=='window' and 90212<=t<=91050 and (x.get('actorId') or {}).get('value')==5 and m==255*q:
            low[k]+=q
        if k=='LocalSupplyGap' and why.startswith('durable|'):
            assert ('NoListing' in why)==(not shelves[i]) and t%1000==0
            if folder.name=='cityLong42' and t in (75000,77000,80000):
                checks={(75000,'window'):(187000,2430),(77000,'furniture'):(9995,1740),(80000,'furniture'):(180,8864)}
                if (t,i) in checks:
                    assert (m,shelves[i][1])==checks[t,i]
            c.update(gap=q,available=m,listed=len(shelves[i]),stock=stock[i],refresh=refresh[i],short=int(short[i]))
            c['flags']=why.split('|',1)[1]
        if k in ('DurablePurchase','DurableImport'):
            pays[t,k,m]+=1
            if k=='DurablePurchase':
                assert shelves[i][x['entityId']]*q==m
                c['sellers']=c.get('sellers','')+str(x['actorId']['value'])+'|'
        if k=='DurableMiss':
            c['miss']=q
            c['reason']=why
        for op,name in [('ProductionCompleted','made'),('CapitalSaleSettled','sold'),
                        ('DurablePurchase','local'),('DurableImport','imported')]:
            if k==op:
                if control and t>START and name in ('made','sold'):
                    assert x['actorId']['value']==5
                c[name]+=q
                c[name+'Minor']+=m
    closing=jsonfile(run/'production-content.json')
    assert stock=={x['itemId']:x['remaining'] for x in closing['imports'] if x['itemId'] in ITEMS}
    assert pays==Counter((x['tick'],x['reason'],x['amountMinor']) for x in records(run/'ledger.jsonl',LEDGER))
    if control:
        diff=trials(run/'economy-diagnostics.json')-trials(folder/'recovery.json.economy-t90000.json')
        print('Trial с 90 до 92 тысяч',diff,file=sys.stderr)
    elif trade:
        assert low['ShelfSale']==5 and (low['ResidentPurchase'],low['DurablePurchase'],low['InstitutionPurchase'])==(1,2,2)
    else:
        assert early==[('window',5,1,7842),('window',5,1,7842),('window',1,2,16492)]
    # Для City используем только операции, без реконструкции намерений по архиву наблюдений.
    seen=turns(run,{x['id']:x['unitVolume'] for x in s['items']},changes) if control or trade else {}
    ceiling={x['id']:x['basePriceMinor']*s['economy']['cityDemand']['pricePercent']//100 for x in s['items']}
    for t in range(1000,end+1,1000):
        for j in range(3):
            i=ITEMS[(t//1000-1+j)%3]
            c=windows[t,i]
            assert c['gap']==c['imported']+c['miss']
            row=dict(world=folder.name,tick=t,item=i,position=j+1,need=c['local']+c['gap'],door=door(s,imports[i],t),
                     sellers=c.get('sellers','').rstrip('|'),changes=c['changes'])
            for k in 'limit spent made sold soldMinor local localMinor imported importedMinor miss reason available listed refresh stock short flags'.split():
                row[k]=c[k] if k!='reason' else c.get(k,'')
            for k in 'notice noticeStock noticeFits earlier earlierStock earlierFits'.split():
                row[k]=seen[t,i][k] if control and t>START and i!='electronics' else ''
            row['cap']=min(ceiling[i],row['door'] or ceiling[i])
            for k in ('first','last'):
                row[k]=seen[t,i][k] if control and t>START else ''
                row[k+'Price']=seen[t,i][k+'Price'] if control and t>START else ''
                if control and t>START:
                    quote=door(s,imports[i],row[k])
                    assert row[k+'Price']==min(ceiling[i],quote or ceiling[i])
            yield row


def verify_world(world,rows):
    with (DATA/'maturity.csv').open() as f:
        periods={r['phase']:r for r in csv.DictReader(f) if r['world']==world}
    start,stop=int(periods['after']['start']),int(periods['after']['end'])
    end=int(periods['total']['end'])
    assert [(r['tick'],r['position']) for r in rows]==[(t,j) for t in range(1000,end+1,1000) for j in range(1,4)]
    for n in range(0,len(rows),3):
        part=rows[n:n+3]
        remaining=part[0]['limit']
        for r in part:
            assert r['need']==r['local']+r['imported']+r['miss']
            assert r['stock']>=r['imported'] and r['refresh']<=r['tick']<r['refresh']+240
            assert r['importedMinor']==r['door']*r['imported'] and bool(r['short'])==(not r['door'])
            remaining-=r['localMinor']
            assert remaining==r['available']
            remaining-=r['importedMinor']
            assert ('NoListing' in r['flags'])==(r['listed']==0)
            assert bool(r['local'])==bool(r['sellers'])
            if world=='long42' and r['tick']>START:
                assert r['tick']-200<=r['first']<=r['last']<r['tick']
                assert r['limit']==187000 and not r['listed'] and 'NoListing' in r['flags']
                assert (r['reason']=='NoLocalOffer')==bool(r['short']) and (r['stock']==0)==bool(r['short'])
                assert r['reason'] in ('','NoBudget','NoLocalOffer')
                if r['reason']=='NoBudget':
                    assert r['stock']>=r['need'] and remaining<r['door']
                if r['item']!='electronics':
                    assert 'StockOffShelf' in r['flags']
                    for label in ('notice','earlier'):
                        assert 0<=r[label+'Fits']<=r[label+'Stock']<=r[label]
        assert 0<=remaining==part[0]['limit']-part[0]['spent']
    for item in periods.values():
        part=[r for r in rows if int(item['start'])<r['tick']<=int(item['end'])]
        assert sum(r['local'] for r in part)==int(item['durable'])
        assert sum(r['imported'] for r in part)==int(item['durableAway'])
    for item in ITEMS:
        part=[r for r in rows if r['item']==item and start<r['tick']<=stop]
        report={k:sum(r[k] or 0 for r in part) for k in
                'need made sold soldMinor local localMinor imported importedMinor miss notice noticeStock noticeFits earlier earlierStock earlierFits'.split()}
        report['additionalMinor']=sum(r['miss']*r['door'] for r in part if r['reason']=='NoBudget')
        print(world,item,report,file=sys.stderr)
    if world=='long42':
        for k in ('firstPrice','lastPrice'):
            print(k,'отличается',sum(r[k]!=r['cap'] for r in rows if r['tick']>START),file=sys.stderr)


def verify(rows):
    assert rows
    for world in sorted({r['world'] for r in rows}):
        verify_world(world,[r for r in rows if r['world']==world])


if __name__=='__main__':
    if not __debug__:
        raise RuntimeError('Проверки требуют Python без -O')
    if sys.argv[1:]==['--verify']:
        with (DATA/'durable.csv').open() as f:
            verify([{k:int(v) if v.isdigit() else v for k,v in x.items()} for x in csv.DictReader(f)])
    else:
        results=[r for folder in sys.argv[1:] for r in collect(Path(folder))]
        verify(results)
        writer=csv.DictWriter(sys.stdout,fieldnames=results[0],lineterminator='\n')
        writer.writeheader()
        writer.writerows(results)

"""Сплошные счётчики наблюдений, динамика городского спроса, выбранные команды и их исполнение."""
from collections import Counter, defaultdict
from pathlib import Path
import csv
import json
import sys
from measure import HERE, dump, percent, rows


def detail(folder,with_trace=True):
    run=folder/'run'
    read=lambda file:json.loads((run/f'{file}.json').read_bytes())
    summary=read('summary')
    d=read('economy-diagnostics')
    assert summary['status']=='succeeded' and summary['stateHash']==d['stateHash']
    name=folder.name
    data=defaultdict(list)
    cities={r['tick']:r['city'] for r in d['community']}
    end=summary['tick']
    for start in range(0,end,10000):
        stop=min(start+10000,end)
        key=dict(world=name,start=start,end=stop)
        before=cities[start]['data'] if start else {}
        after=cities[stop]['data']
        previous={r['item']:r for r in before.get('consumers',{}).get('totals',[])}
        city=Counter()
        for row in after['consumers']['totals']:
            item=row['item']
            previous_item=previous.get(item,{})
            values={k:row.get(k,0)-previous_item.get(k,0) for k in (
                'demand','demandMinor','localUnits','localMinor','localDeals','importUnits','importMinor',
                'importDeals','noLocalStock','localTooDear','noStock','tooDear','noMoney','pending')}
            assert values['demand']==sum(values[k] for k in ('noMoney','noStock','tooDear','localUnits','importUnits','pending'))
            if any(values.values()):
                data['consumers'].append(dict(**key,item=item,**values))
            city.update(values)
            # Аналитическая группа повседневных непродовольственных товаров из
            # Consumer.Totals. Долговечные товары учитываются в своей книге.
            if item not in ('bread','milk','pastry','cheese','cream','curd'):
                city.update({'nf'+k:v for k,v in values.items()})
        c=Counter()
        for window in d['industrial']['windows'][start//1000:stop//1000]:
            c.update(people=window['populationTicks'],civic=window['publicStaffTicks'],
                     unemployed=window['unemployedTicks'],plant=sum(p['ticks'] for p in window['production'].values()))
            for a in window['actors'].values():
                for line in a['lines'].values():
                    c.update(line)
                c.update({k:a[k] for k in ('payrollMinor','energyMinor','manualUnits','machineUnits',
                                          'productSalesUnits','outputUnits')})
        n=stop-start
        data['demography'].append(dict(**key,meanPop=round(c['people']/n,3),meanPlants=round(c['plant']/n,3),
            publicJobs=round(c['civic']/n,3),unemployed=round(c['unemployed']/n,3),
            treasury=cities[stop]['treasury']/100,externalIn=cities[stop]['externalIn']/100,
            externalOut=cities[stop]['externalOut']/100,money=cities[stop]['total']/100,
            plantAssets=sum(x['asset']['kind']=='plant' for x in next(
                row['assets'] for row in d['community'] if row['tick']==stop)),
            nonfood=city['nfdemand'],local=city['nflocalUnits'],imports=city['nfimportUnits'],
            stockout=city['nfnoStock'],dear=city['nftooDear'],noMoney=city['nfnoMoney'],
            pendingChange=city['nfpending'],cover=percent(city['nflocalUnits'],city['nfdemand'])))
        live=lambda k:after['living'][k]-before.get('living',{}).get(k,0)
        data['availability'].append(dict(**key,ordered=c['openOrderTicks'],work=c['openOrderAdvancedTicks'],
            orderedPct=percent(c['openOrderAdvancedTicks'],c['openOrderTicks']),contract=c['contractTicks'],
            supplied=c['contractAdvancedTicks'],contractPct=percent(c['contractAdvancedTicks'],c['contractTicks']),
            enabled=c['enabledTicks'],activePct=percent(c['advancedTicks'],c['enabledTicks']),
            payroll=c['payrollMinor']/100,energy=c['energyMinor']/100,manual=c['manualUnits'],machine=c['machineUnits'],
            production=c['outputUnits'],legacyProductUnits=c['productSalesUnits'],sole=live('sole'),competed=live('contested'),
            cheapest=live('cheapest'),tie=live('tied'),premium=live('premium')/100,
            empty=live('empty'),soldOut=live('soldOut'),pendingChange=city['pending'],
            localPrice=round(city['localMinor']/100/city['localUnits'],4) if city['localUnits'] else None))
    counts=Counter()
    for x in d['market']['counts']:
        counts[x['goal'],x['stage']]+=x['count']
    for (goal,stage),count in sorted(counts.items()):
        data['opportunities'].append(dict(world=name,goal=goal,stage=stage,count=count))
    market=d['experiment']['commerce']['turnover']
    key={'world':name,'ticks':end}
    for k in ('residents','municipality','b2b','ordinary','technology','residentImports','municipalImports','ownerImports'):
        key[k]=market[k]['units']
    key['observedCap']=next((t for t,x in cities.items() if x['residents']==440),None)
    key['minAfter']=min((x['residents'] for t,x in cities.items() if key['observedCap'] and t>=key['observedCap']),default=None)
    data['units'].append(key)
    journal=run/'decision-journal.jsonl'
    if with_trace and (journal.exists() or Path(str(journal)+'.gz').exists()):
        data.update(trace(folder))
    return data


def trace(folder):
    run=folder/'run'
    offers={}
    selected=Counter()
    excluded=Counter()
    tech=[]
    for j in rows(run/'decision-journal.jsonl'):
        a=j['data']
        if a['status']!='selected':
            continue
        actor=j['actor']
        b=a.get('details') or {}
        business=b.get('business') or {}
        if a['action']=='Technology':
            tech.append(dict(world=folder.name,tick=j['lastTick'],actor=actor,reason=a['reason'],item=a['item'],
                             project=json.dumps(b.get('project'),separators=(',',':'))))
        if not business:
            continue
        selected[a['action']]+=1
        for reason in business['excluded']:
            excluded[reason]+=1
        if a['action']=='OfferWholesale':
            for command in b['commands']:
                offers[command]=dict(world=folder.name,tick=j['lastTick'],actor=actor,command=command,
                    reason=a['reason'],item=a['item'],offered=0,contract=None,paid=0,units=0,minor=0,last=None,
                    buyer=None,expired=None)
    if not selected:
        return {}
    ids={}
    for event in rows(run/'events.jsonl'):
        kind=event['type']
        if kind=='WholesaleOffered' and event['commandId'] in offers:
            v=offers[event['commandId']]
            ids[event['entityId']]=v
            v.update(offered=event['quantity'],contract=event['entityId'])
        elif kind in ('WholesaleSale','WholesaleExpired') and event['entityId'] in ids:
            v=ids[event['entityId']]
            if kind=='WholesaleExpired':
                v['expired']=event['tick']
                continue
            assert v['item']==event['itemId'] and v['actor']==event['actorId']['value']
            v['paid']+=1
            v['units']+=event['quantity']
            v['minor']+=event['amountMinor']
            v['last']=event['tick']
            v['buyer']=event['reasonCode']
    data={'offers':sorted(offers.values(),key=lambda x:x['tick']),'actions':[]}
    if tech:
        data['technology']=sorted(tech,key=lambda x:x['tick'])
    for kind,counts in [('selected',selected),('excluded',excluded)]:
        for reason,n in sorted(counts.items()):
            data['actions'].append(dict(world=folder.name,status=kind,reason=reason,count=n))
    return data


if __name__=='__main__':
    dest=HERE/'data'
    quick='--diagnostics-only' in sys.argv
    for folder in (Path(x) for x in sys.argv[1:] if x!='--diagnostics-only'):
        for key,records in detail(folder,not quick).items():
            if not records:
                continue
            out=dest/(key+'.csv')
            if out.exists():
                with out.open(encoding='utf-8') as stream:
                    records.extend(row for row in csv.DictReader(stream) if row['world']!=folder.name)
            dump(out,sorted(records,key=lambda r:r['world']))
        print(folder.name,'OK',flush=True)

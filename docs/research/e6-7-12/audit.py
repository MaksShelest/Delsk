"""Дополнительные сверки по проводкам и оплате труда. Стоимость выпуска отделена от выручки."""
import csv
import json
import sys
from pathlib import Path
from collections import Counter, defaultdict
from evidence import DATA,read,records,sha,write

GRANTS={'ProvincialParcelGrant','ProvincialConstructionGrant','ProvincialOperatingReserve'}
CAPEX=set('PlotPurchase ParcelPurchase Construction BuildingUpgrade WorkshopOutfit WorkshopModernization VehiclePurchase EquipmentPurchase EquipmentUpgrade LogisticsPurchase LogisticsUpgrade VehicleHandlingKit LoadingPlatformUpgrade HandcartPurchase ResourcePurchase RoadConstruction'.split())

def rows(path):
    with path.open(encoding='utf-8') as stream:
        return list(csv.DictReader(stream))

def case(path,world,profile):
    tables=defaultdict(list)
    def add(name,**row):tables[name].append(dict(world=world,**row))
    end=read(path/'final-state.json')
    actors={r['accountId']['value']:r['id']['value'] for r in end['participants']}
    owner=Counter()
    cap=Counter()
    grant=Counter()
    last=Counter()
    below=Counter()
    floor=Counter()
    vehicles=Counter()
    log={}
    t=0
    def close():
        for actor,amount in owner.items():
            floor[actor]=min(floor[actor],amount)
            if amount<0:below[actor]=t
            if t>=last[actor]>0 and amount>=0:log.setdefault(actor,t)
            if amount<0:log.pop(actor,None)
    for r in records(path/'ledger.jsonl'):
        a=actors.get(r['debitAccount']['value'])
        b=actors.get(r['creditAccount']['value'])
        if not (a or b):continue
        if r['tick']!=t:
            close()
            t=r['tick']
        n=r['amountMinor']
        k=r['reason'].split(':')[0]
        if a:
            owner[a]-=n
            if k in CAPEX:
                cap[a]+=n
                last[a]=t
                log.pop(a,None)
                if k in ('VehiclePurchase','EquipmentPurchase','HandcartPurchase'): vehicles[a]+=n
                add('investments',actor=a,tick=t,kind=k,minor=n)
        if b:
            if k in GRANTS:grant[b]+=n
            else:owner[b]+=n
    close()
    for a in actors.values():
        add('recovery',actor=a,after=owner[a],capex=cap[a],grants=grant[a],fleet=vehicles[a],
            minimum=floor[a],lastInvestment=last[a],lastNegative=below[a],nonnegativeFrom=log.get(a))
    base={r['id']:r['basePriceMinor'] for r in profile['items']}
    plants={x['id']['value']:x for x in end['equipment']}
    salaries=Counter()
    machines={}
    for i,x in plants.items():
        a=x['ownerId']['value']
        if world.startswith('P-') and a in (9,10) and x['typeId'] in ('extract_field','extract_dairy'):
            machines[i]=(a,'initial',0,(24000 if a==9 else 25000))
    units=defaultdict(Counter)
    first={}
    for line in (path/'events.jsonl').open('rb'):
        if not any(w in line for w in (b'"VehiclePurchased"',b'"EquipmentCycleCompleted"',b'"WagesPaid"',b'"EquipmentTravelWagesPaid"')):continue
        r=json.loads(line)
        i=r['entityId']
        if i not in plants:continue
        if r['type']=='VehiclePurchased':
            machines[i]=(r['actorId']['value'],r['itemId'],r['tick'],r['amountMinor'])
        elif r['type']=='EquipmentCycleCompleted':
            units[i][r['itemId']]+=r['quantity']
            first.setdefault(i,r['tick'])
        elif r['type'] in ('WagesPaid','EquipmentTravelWagesPaid'):salaries[i]+=r['amountMinor']
    for i,x in plants.items():
        a,name,start,price=machines.get(i,(x['ownerId']['value'],None,None,None))
        value=sum(v*base[k] for k,v in units[i].items())
        add('machines',actor=a,equipment=i,model=x['typeId'],source=name,start=start,
            price=price,first=first.get(i),output=dict(units[i]),wages=salaries[i],fixed=value,
            fixedAfterWages=value-salaries[i],unrecoveredAtBase=None if price is None else max(0,price+salaries[i]-value))
    return tables

def main(root,dest=DATA):
    profile=read(root/'worlds/profiles/real-v1-15-supply.json')['world']
    cache=root/'audit-cache'
    cache.mkdir(exist_ok=True)
    tables=defaultdict(list)
    hashes={x['case']:x['files'] for x in read(dest/'protocol.json')}
    control={(r['world'],int(r['actor'])):r for r in rows(dest/'owners.csv')}
    for world,files in hashes.items():
        arm,seed,ticks,mode,*_=world.split('-')
        if int(ticks)<6000 or arm not in 'AERPL':continue
        group='worlds' if arm in 'AR' else 'replica' if arm=='L' else 'extension' if ticks=='50000' else 'additional' if ticks=='24000' else 'final'
        path=root/group/world/'run'
        stamp=[sha(Path(__file__)),files,sha(path/'final-state.json')]
        out=cache/(world+'.json')
        if not out.exists() or (entry:=read(out))['stamp']!=stamp:
            entry=dict(stamp=stamp,results=case(path,world,profile))
            out.write_text(json.dumps(entry),encoding='utf-8')
        for k,items in entry['results'].items():tables[k].extend(items)
    for row in tables['recovery']:
        other=control[row['world'],row['actor']]
        for metric,ref in [('after','afterInvestment'),('capex','investment'),('grants','cashGrants')]:
            assert row[metric]==int(other[ref]),(row,other,metric)
    imports={x['itemId']:x['unitPriceMinor'] for x in profile['rules']['productionContent']['imports']}
    for r in rows(dest/'deals.csv'):
        if r['world'][0]=='R':continue
        price=imports.get(r['item'])
        q=int(r['units'])
        cash=int(r['minor'])
        tables['alternatives'].append(dict(**r,importQuote=price,importDifference=None if not price else price*q-cash,
            sellerVsBase=cash-int(r['fixed'])))
    for k,items in tables.items():
        write(dest/(k+'.csv'),items)
        print(k,len(items),flush=True)

if __name__=='__main__':main(*map(Path,sys.argv[1:]))

"""Сводка. Аргументы после OUT — непустые каталоги portfolio.py или ИМЯ=каталог."""
import argparse
from collections import Counter, defaultdict
import csv
from pathlib import Path
from portfolio import market, pct
from proof import save


def aggregate(out, inputs):
    tables=defaultdict(list)
    seen=set()
    for arg in inputs:
        name,_,path=arg.rpartition('=')
        folder=Path(path)
        key=name or folder.name
        assert key not in seen
        seen.add(key)

        def rows(n):
            file=folder/(n+'.csv')
            if not file.exists():
                return []
            with file.open(encoding='utf-8-sig') as f:
                return [{**r,'world':key} for r in csv.DictReader(f)]

        pairs=rows('b2b-by-pair')
        for r in pairs:
            for column in ('payments','firstPaidContracts','minor','units'):
                r[column]=int(r[column])
        periods=rows('periods')
        historical=key=='E691'
        assert (periods or historical) and pairs
        full=key in ('E691','O42','G42','F42')
        if not historical:
            runs=rows('runs')
            assert len(runs)==1 and int(runs[0]['end'])==int(periods[-1]['end'])
            r=runs[0]
            r.setdefault('status','succeeded')
            tables['runs'].extend(runs)
            for n in ('periods','builds','speed','groups','owners','facilities','portfolio','supply'):
                if not key.startswith('pilot') or n in ('periods','builds'):
                    tables[n].extend(rows(n))
            # Данные неполного прогона остаются только в его собственных периодах.
            for end in (int(row["end"]) for row in periods):
                part=[r for r in periods if int(r['end'])<=end]
                total=lambda k:round(sum(float(r[k]) for r in part),2)
                box={k:total(k) for k in ('paid','internal','export','tech','resident','municipal','b2b',
                    'imports','business','households','public','operating','investment','units','work','line',
                    'atMine','starved','noInputsTicks','noSpaceTicks','travel','manualInput','truckInput','regularTrips','multiTrips',
                    'sameResourceTrips','trips','machineOutput','machineWork','machineTime')}
                match=[r for r in pairs if int(r['end'])<=end]
                assert round(box['b2b']*100)==sum(r['minor'] for r in match)
                assert abs(total('internal')+total('export')+total('tech')-total('paid'))<0.005
                last=part[-1]
                n=int(last['owners'])
                tables['cumulative'].append(dict(world=key,end=end,**box,**market(match),
                    owners=n,plants=last['plants'],never=last['never'],machines=last['machines'],
                    paidShare=pct(box['internal'],box['paid']),load=pct(box['work'],box['line']),
                    travelPct=pct(box['travel'],end*n),noInputsPct=pct(box['noInputsTicks'],box['line']),
                    noSpacePct=pct(box['noSpaceTicks'],box['line']),starvedPct=pct(box['starved'],box['line']),
                    manualPct=pct(total('handling')+total('harvest'),end*n),
                    automaticPct=pct(box['truckInput'],box['truckInput']+box['manualInput']),
                    perMinute=round(60*box['operating']/(n*end),4),treasury=last['treasury']))
        if full:
            for n in ('b2b-by-pair','b2b-by-item','import-substitution'):
                tables[n].extend(rows(n))
        if not key.startswith('pilot'):
            for n in ('import-options','chosen-plots','location-decisions'):
                tables[n].extend(rows(n))
            if full:
                tables['location-alternatives'].extend(rows('location-alternatives'))
            # Один заказ с частичными платежами может иметь много проводок.
            summary=defaultdict(Counter)
            for v in pairs:
                for by in ('item','channel','seller','buyer','sellerOpening','buyerOpening'):
                    summary[by,v[by]].update({k:v[k] for k in ('minor','payments','firstPaidContracts','units')})
            for (dim,k),value in sorted(summary.items()):
                tables['market'].append(dict(world=key,dimension=dim,key=k,**value))
            if historical:
                tables['reference'].append(dict(world=key,end=70000,b2b=sum(r['minor'] for r in pairs)/100,**market(pairs)))
            reasons=defaultdict(Counter)
            for n in ('investment-comparison','bottlenecks','supply-alternatives'):
                for v in rows(n):
                    k=max(0,int(v['tick'])-1)//10000*10000
                    reasons[k,v['action'],v['reason'],v['status']].update(records=1,observations=int(v['observations']))
                    if v['action']=='Bottleneck' and v['reason']=='ExtractionRate' and key.startswith(('G','F')):
                        tables['extraction-signals'].append(v)
                    if v['action'] in ('ExtraMachine','Collection'):
                        tables['collection'].append(v)
                    if full and v['action'] in ('Vertical','Diversify') and v['status']=='candidate':
                        tables['candidates'].append(v)
            for (start,action,reason,status),c in sorted(reasons.items()):
                tables['reasons'].append(dict(world=key,start=start,action=action,reason=reason,status=status,**c))
            for n in ('owner-time-budget','business-capacity'):
                latest={}
                for v in rows(n):
                    if v.get('horizon','3000')!='3000':
                        continue
                    a=int(v['actor'])
                    if a not in latest or int(v['tick'])>int(latest[a]['tick']):
                        latest[a]=v
                tables['last-'+n].extend(latest[a] for a in sorted(latest))
    links=defaultdict(Counter)
    for x in tables['b2b-by-pair']:
        if x['world'] in ('E691','O42','G42'):
            for good in (x['item'],'all'):
                links[int(x['seller']),int(x['buyer']),good][x['world']]+=int(x['minor'])
    for (seller,buyer,item),z in sorted(links.items()):
        def difference(first,second):
            return round((z[second]-z[first])/100,2) if second in seen else None
        tables['links'].append(dict(seller=seller,buyer=buyer,item=item,
                **{k:round(z[k]/100,2) for k in ('E691','O42','G42') if k in seen},
                deltaO=difference('E691','O42'),deltaG=difference('O42','G42')))
    out.mkdir(exist_ok=True,parents=True)
    for n,r in sorted(tables.items()):
        if r:
            save(out/(n+'.csv'),r)
            print(n,len(r))


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('inputs',nargs='+')
    args=parser.parse_args()
    aggregate(args.out,args.inputs)

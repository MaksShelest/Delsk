"""Проверка компактных данных и нормировка. Не требует сырых директорий симуляции."""
from collections import Counter, defaultdict
from decimal import Decimal as D
from pathlib import Path
import csv
import json
from measure import dump

HERE=Path(__file__).resolve().parent
DATA=HERE/'data'
LEGACY=HERE.parent/'e6-16/data'


def read(name,root=DATA):
    with (root/(name+'.csv')).open(encoding='utf-8') as stream:
        return list(csv.DictReader(stream))


def key(row):
    return row['world'],int(row['start']),int(row['end'])


def plus(rows,field):
    return sum(D(r[field]) for r in rows)


def grouped(name):
    result=defaultdict(list)
    for r in read(name):
        result[key(r)].append(r)
    return result


def check_maturity(worlds,windows,receipts):
    required={n for n,r in worlds.items() if int(r['ticks'])>=90000}
    if not required:
        return
    rows=read('maturity')
    phases={(x['world'],x['phase']):x for x in rows}
    assert len(rows)==len(phases) and {n for n,k in phases}==required
    for name in sorted(required):
        end=int(worlds[name]['ticks'])
        parts=[r for k,r in receipts.items() if k[0]==name]
        summary=windows[name,0,end]
        total=phases[name,'total']
        last=phases[name,'last']
        assert key(total)==(name,0,end) and key(last)==(name,end-20000,end)
        for column in ('op','net','output','load','b2b','pairs','paid','internal','export','tech',
                       'work','line','travel','starved','median','capex','positive','treasury','savings'):
            assert D(total[column])==D(summary[column]),(name,column)
        for col,src in (('sold','sold'),('demand','needs'),('covered','covered'),('b2bUnits','b2b'),
                        ('residentUnits','residents'),('importUnits','imported'),('durableAway','durableImport')):
            assert D(total[col])==plus(parts,src),(name,col)
        cap=total['firstCap']
        if not cap:
            assert not any(x['firstCap'] for x in parts)
            continue
        assert {x['firstCap'] for x in parts if x['firstCap']}=={cap}
        assert end-int(cap)==int(total['postCap'])==plus(parts,'postCap')
        before,after=phases[name,'before'],phases[name,'after']
        a,b,c,d=map(int,(before['start'],before['end'],after['start'],after['end']))
        assert a<b<=int(cap)<=c<d<=end and b-a==d-c and c-b<=1000
        for row in (total,last,before,after):
            assert D(row['op'])-D(row['capex'])==D(row['net'])
            assert D(row['internal'])==sum(D(row[x]) for x in ('b2b','resident','municipal'))
            assert D(row['paid'])==D(row['internal'])+D(row['export'])+D(row['tech'])
            assert D(row['load'])==D(str(round(100*int(row['work'])/int(row['line']),3)))
            assert int(row['positive'])<=int(summary['owners'])
            assert int(row['repeat'])<=int(row['pairs'])
            assert row['firstCap']==cap


def main():
    if not __debug__:
        raise RuntimeError('Запустите без -O для проверки инвариантов')
    plan=json.loads((HERE/'series.json').read_bytes())
    worlds={r['world']:r for r in read('runs')}
    windows={key(r):r for r in read('windows')}
    receipts={key(r):r for r in read('receipts')}
    demo={key(r):r for r in read('demography')}
    evidence={key(r):r for r in read('availability')}
    units={r['world']:r for r in read('units')}
    owners=defaultdict(list)
    for o in read('owners'):
        owners[o['world']].append(o)
    consumers=grouped('consumers')
    flows=grouped('flows')
    old={key(r):r for r in read('periods',LEGACY)}
    cover={key(r):r for r in read('coverage',LEGACY) if r['bread']=='0'}
    assert len(worlds)==len(read('runs')) and len(windows)==len(read('windows'))
    assert set(worlds)==set(units)==set(owners)=={k[0] for k in windows}
    comparable=dict(paid='paid',op='operating',net='after',internal='internal',b2b='b2b',units='b2bUnits',
        payments='trades',pairs='pairs',business='business',export='export',tech='tech',output='units',
        work='work',line='line',load='loadPct',travel='travelPct',trips='trips',localNoBread='localUnits')
    for old_name,new_name in [('control','long42'),('speed42','speed30'),('stock42','extended42'),
                              ('invest42','review42'),('city42','cityLong42')]:
        if old_name in worlds and new_name in worlds:
            for k,fields in windows.items():
                if k[0]==old_name:
                    assert fields|{'world':new_name}==windows[(new_name,*k[1:])],(old_name,new_name,k)
            for k,fields in receipts.items():
                if k[0]==old_name:
                    assert fields|{'world':new_name}==receipts[(new_name,*k[1:])],(old_name,new_name,k)
    if 'service42' in worlds:
        for channel in ['commands','events','ledger']:
            assert worlds['service42'][channel]==worlds['control'][channel],channel
    normalized=[]
    paired=[]
    for name,r in sorted(worlds.items()):
        until=int(r['ticks'])
        args=plan[name].split()
        assert int(args[args.index('--ticks')+1])==until
        assert int(r['seed'])==(int(args[args.index('--seed')+1]) if '--seed' in args else 42)
        assert all(len(r[x])==64 for x in ('hash','commands','events','ledger','scenario','Simulation.Core'))
        total=windows[name,0,until]
        assert int(total['owners'])==len(owners[name])
        for column in ('op','capex','output','resident','municipal','export','tech','b2b'):
            assert D(total[column])==plus(owners[name],column),(name,column)
        assert int(total['units'])==int(units[name]['b2b'])
        assert r['profile']=='real-economy-v1-'+(args[args.index('--economy')+1] if '--economy' in args else '21')
        assert int(total['owners'])==(int(args[args.index('--owners')+1]) if '--owners' in args else 11)
        parts=[windows[name,t,min(t+10000,until)] for t in range(0,until,10000)]
        for col in ('paid','internal','op','capex','net','b2b','payments','units','output','work','line','demand',
                    'local','other','otherLocal','resident','municipal','tech','export','business','households','public'):
            assert plus(parts,col)==D(total[col]),(name,col)
        for row in parts:
            k=key(row)
            _,start,stop=k
            m=demo[k]
            sale=receipts[k]
            for a,b in [('resident','residents'),('municipal','municipality'),('b2b','b2b'),('export','ordinary'),
                        ('tech','technology'),('households','residentImports'),('public','municipalImports'),
                        ('business','ownerImports')]:
                assert D(row[a])*100==D(sale[b+'Minor']),(k,a)
            assert sale['final']==row['pop'] and sale['b2b']==row['units']
            assert int(sale['initial'])+int(sale['arrived'])-int(sale['left'])==int(row['pop'])
            assert int(sale['regular'])+int(sale['durable'])==int(sale['residents'])
            assert int(sale['regularImport'])+int(sale['durableImport'])==int(sale['residentImports'])
            assert int(sale['sold'])==sum(int(sale[x]) for x in ('internal','ordinary','technology'))
            assert int(sale['internal'])==sum(int(sale[x]) for x in ('residents','municipality','b2b'))
            assert D(row['error'])==0 and D(row['line'])>=D(row['work'])
            assert D(row['op'])-D(row['capex'])==D(row['net'])
            assert D(row['internal'])==sum(D(row[x]) for x in ('resident','municipal','b2b'))
            assert D(row['paid'])==D(row['internal'])+D(row['export'])+D(row['tech'])
            assert D(row['units'])==plus(flows[k],'localB2B')
            assert D(row['b2b'])==plus(flows[k],'b2b')
            assert D(row['output'])==plus(flows[k],'produced')==D(evidence[k]['production'])
            assert D(row['demand'])==plus(consumers[k],'demand') and D(row['local'])==plus(consumers[k],'localUnits')
            assert D(m['nonfood'])==sum(D(m[x]) for x in ('local','imports','stockout','dear','noMoney','pendingChange'))
            scale=10000/(stop-start)
            def rate(field,den):
                return round(float(row[field])*scale/float(den),3) if float(den) else None
            normalized.append(dict(world=name,start=start,end=stop,meanPop=m['meanPop'],meanPlants=m['meanPlants'],
                paidPerResident=rate('paid',m['meanPop']),localPerResident=rate('local',m['meanPop']),
                operatingPerOwner=rate('op',row['owners']),netPerOwner=rate('net',row['owners']),
                outputPerPlant=rate('output',m['meanPlants']),internalPerResident=rate('internal',m['meanPop']),
                b2bPerOwner=rate('units',row['owners']),exportPerOwner=rate('export',row['owners'])))
            baseline='N'+r['seed']
            anchor=(baseline,start,stop)
            if anchor in old and int(row['owners'])==11 and '--fixed' not in args:
                ref=old[anchor]|cover[anchor]
                row=row|dict(localNoBread=row['otherLocal'])
                delta={field:float(D(row[field])-D(ref[alias])) for field,alias in comparable.items()}
                if name in ('control','long42','base100','base101'):
                    assert all(value==0 for value in delta.values()),(name,start,delta)
                paired.append(dict(world=name,control=baseline,start=start,end=stop,**delta))
    check_maturity(worlds,windows,receipts)
    dump(DATA/'rates.csv',normalized)
    dump(DATA/'delta.csv',paired)
    print(len(worlds),'миров,',len(normalized),'непересекающихся окон,',len(paired),'сравнений с E6.16')


if __name__=='__main__':
    main()

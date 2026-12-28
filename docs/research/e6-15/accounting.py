"""Денежные потоки и простой по владельцу. Работает и с исходным ZIP G42."""
from collections import Counter, defaultdict
from contextlib import nullcontext
import csv
import json
from pathlib import Path
import sys
import zipfile
from indicators import GROUP, CATEGORIES

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/'e6-10'))
from study import SALES, GRANTS, CAPEX

FIELDS=('resident','municipal','export','tech','b2b','purchases','imports','grants','operating',
        'investment','modernization','equipment','transport','logistics','wages','energy','tax')
PARTS={'WorkshopModernization':'modernization','WorkshopOutfit':'modernization',
       'EquipmentPurchase':'equipment','EquipmentUpgrade':'equipment','VehiclePurchase':'transport',
       'LogisticsPurchase':'transport','LogisticsUpgrade':'transport','HandcartPurchase':'transport',
       'LoadingPlatformUpgrade':'transport','VehicleHandlingKit':'transport','LogisticsWages':'logistics',
       'ImportPurchase':'imports','Wages':'wages','Energy':'energy','EnterpriseIncomeTax':'tax'}


def audit(path):
    name=path.stem
    with (zipfile.ZipFile(path) if path.is_file() else nullcontext()) as archive:
        def file(k):
            return archive.open(name+'/run/'+k) if archive else (path/'run'/k).open('rb')
        def read(k):
            with file(k+'.json') as f:
                return json.load(f)
        summary=read('summary')
        diag=read('economy-diagnostics')
        final=read('final-state')
        end=summary['tick']
        assert end==diag['tick']==final['tick'] and summary['stateHash']==diag['stateHash']
        if name in ('H42','G42','K42','L42'):
            source='e6-14/data/freight-observed.csv' if name=='L42' else 'e6-13-1/data/diagnostics.csv'
            with (HERE.parent/source).open() as f:
                assert end==70000 and next(r for r in csv.DictReader(f) if r['world']==name)['state']==summary['stateHash']
        accounts={p['accountId']['value']:p['id']['value'] for p in final['participants']}
        assert set(accounts.values())==set(range(1,12))
        data=defaultdict(Counter)
        pairs=defaultdict(set)
        starts=[0,end-10000] if end>10000 else [0]
        # Код товара есть в событии, но отсутствует у проводки ImportPurchase.
        with file('events.jsonl') as f:
            for buf in f:
                if b'"type":"ImportPurchased"' not in buf:
                    continue
                row=json.loads(buf)
                a=row['actorId']['value']
                for t in starts:
                    if not t or row['tick']>t:
                        data[a,t][GROUP[row['itemId']]]+=row['amountMinor']
        with file('ledger.jsonl') as f:
            for buf in f:
                row=json.loads(buf)
                a=accounts.get(row['debitAccount']['value'])
                b=accounts.get(row['creditAccount']['value'])
                if not (a or b):
                    continue
                reason=row['reason'].split(':')[0]
                n=row['amountMinor']
                for t in starts:
                    if t and row['tick']<=t:
                        continue
                    if a:
                        x=data[a,t]
                        x[PARTS.get(reason,'uncategorized')]+=n
                        if reason in CAPEX:
                            x['investment']+=n
                        else:
                            x['operating']-=n
                    if b:
                        y=data[b,t]
                        y['grants' if reason in GRANTS else 'operating']+=n
                        if reason in SALES:
                            y[SALES[reason]]+=n
                            if SALES[reason]=='b2b':
                                assert a and a!=b
                                data[a,t]['purchases']+=n
                                pairs[b,t].add(a)
        for t in starts:
            for w in diag['industrial']['windows']:
                if w['endTick']<=t:
                    continue
                assert w['startTick']>=t
                for a,p in w['actors'].items():
                    x=data[int(a),t]
                    x.update({k:p[k] for k in ('importsMinor','outputUnits','advancedTicks','lineTicks','starvedWithStock','starvedNoTruck','ownerTravelTicks','ownerIdleTicks','trips')})
                    x['noInputs']+=p['idleReasons'].get('NoInputs',0)
                    x['noSpace']+=p['idleReasons'].get('NoOutputSpace',0)
                    assert p['lineTicks']==p['advancedTicks']+sum(p['idleReasons'].values())
            for m in diag['transport']:
                if m['start']<t:
                    continue
                x=data[m['actor'],t]
                x.update({k:m[k] for k in ('cycles','distance','empty','potential','emptyCapacityDistance',
                                          'manualTicks','autoTicks','urgentTrips','awaitingStock','awaitingSpace','driverShortage','budgetShortage')})
                x['work118']+=m['cargo']['work118'] if name.startswith('L') and 'cargo' in m else m['work']
            for a in range(1,12):
                x=data[a,t]
                assert x['imports']==x['importsMinor']==sum(x[c] for c in CATEGORIES)
                assert x['modernization']+x['equipment']+x['transport']<=x['investment']
                loaded=x['potential']-x['emptyCapacityDistance']
                yield dict(world=name,start=t,actor=a,**{k:x[k]/100 for k in (*FIELDS,*CATEGORIES)},
                    links=len(pairs[a,t]),units=x['outputUnits'],line=x['lineTicks'],work=x['advancedTicks'],
                    noInputs=x['noInputs'],noSpace=x['noSpace'],cycles=x['cycles'],distance=x['distance'],
                    empty=x['empty'],manual=x['manualTicks'],auto=x['autoTicks'],urgent=x['urgentTrips'],
                    travel=x['ownerTravelTicks'],idle=x['ownerIdleTicks'],trips=x['trips'],
                    withStock=x['starvedWithStock'],noTruck=x['starvedNoTruck'],
                    awaitStock=x['awaitingStock'],awaitSpace=x['awaitingSpace'],
                    noDriver=x['driverShortage'],noBudget=x['budgetShortage'],
                    load118=round(100*x['work118']/loaded,3) if loaded else '')


if __name__=='__main__':
    rows=[row for f in sys.argv[1:] for row in audit(Path(f))]
    out=csv.DictWriter(sys.stdout,list(rows[0]),lineterminator='\n')
    out.writeheader()
    out.writerows(rows)

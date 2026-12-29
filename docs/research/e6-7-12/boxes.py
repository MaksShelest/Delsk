"""Себестоимость по шести запускам игрового цеха. Транспорт измерен отдельно."""
import csv
import math
from pathlib import Path
import sys
from evidence import read,write,DATA,DOC

def collect(samples,profile,dest=DATA):
    d=read(profile)['world']
    prices={r['id']:r['basePriceMinor'] for r in d['items']}
    policy=d['rules']['industry']['supply']
    rate=sum(prices[i]*n for i,n in [('plank',3),('steel',2),('lubricant',1)])/policy['serviceTicks']
    per=next(r['units'] for r in policy['boxes'] if r['item']=='bread')
    with (DOC.parent/'e6-7-11/data/trips.csv').open(encoding='utf-8') as f:
        trips={r['arm']:r for r in csv.DictReader(f) if r['case']=='travel-101'}
    def road(arm):
        return sum(float(trips[arm][k]) for k in ('driverCoins','roadCoins'))
    n=math.ceil(int(trips['plain']['units'])/per)
    rows=[]
    for f in sorted(samples.glob('box-*.json')):
        r=read(f)
        recipe=next(x for x in d['recipes'] if x['id']==r['recipe'])
        assert r['n']==recipe['outputQuantity']*r['factor'] and r['paid']>0
        # Норматив при полной бригаде. Удержание персонала уже включено в журнал.
        service=rate*recipe['fullStaffTicks']
        def unit(material):
            return (material+r['wages']+r['energy']+service)/r['n']/100
        cost=unit(r['replacement'])
        other=unit(r['paid'])
        actual=road('boxed')+cost*n
        external=road('boxed')+other*n
        rows.append(dict(recipe=r['recipe'],factor=r['factor'],units=r['n'],material=r['input'],
            base=r['replacement'],charged=r['paid'],payroll=r['wages'],energy=r['energy'],service=service,
            unitCoins=round(cost,6),importedInputCoins=round(other,6),tripCoins=round(actual,7),
            tripWithImportedInput=round(external,7),gain=round(road('plain')-actual,7),
            gainWithImportedInput=round(road('plain')-external,7),end=r['tick'],hash=r['hash']))
    assert len(rows)==6
    dest.mkdir(exist_ok=True,parents=True)
    write(dest/'boxes.csv',rows)
if __name__=='__main__':
    collect(*map(Path,sys.argv[1:]))

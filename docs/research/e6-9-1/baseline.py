"""Сверка длинных миров и выборка состоявшихся сделок. Цены в сотых."""
from collections import Counter
import csv
import json
from pathlib import Path
from statistics import mean

root = Path(__file__).resolve().parent
data = root/'data'
def read(table):
    with (root.parent/'e6-9'/'data'/(table+'.csv')).open() as stream:
        return [r for r in csv.DictReader(stream) if r['world'] in ('J-42-24000-fast','J-100-24000-fast')]

def total(rows, key, value):
    tally = Counter()
    for r in rows:
        tally[r[key]] += int(r[value])
    return tally

def main():
    worlds, owners, production, goods, items, deals, activity, operations, expansion = map(
        read,'worlds owners production goods items deals activity operations expansion'.split())
    last = [r for r in activity if r['end']=='24000']
    plants = [int(r['plants']) for r in expansion if r['tick']=='24000']
    sold = [r for r in items if r['channel']=='residentImports' and r['item'] in ('window','furniture','electronics')]
    output = total(production,'item','units')
    assert all(int(r['error'])==0 for r in goods)
    assert all(total(goods,'itemId','produced')[i]==q for i,q in output.items())
    assert sum(int(r['minor']) for r in deals)==sum(int(r['minor']) for r in items if r['channel']=='b2b')
    facts=dict(owners=len(owners),plants=sum(plants),holdings=Counter(plants),
        levels=sum((Counter(json.loads(r['levels'])) for r in last), Counter()),
        active=sum(int(r['active']) for r in last),produced=output,imports=total(sold,'item','units'),
        durableMinor=sum(int(r['minor']) for r in sold),b2bMinor=sum(int(r['minor']) for r in deals),
        ownerMinor=sum(int(r['minor']) for r in items if r['channel']=='ownerImports'),
        manualTicks=sum(int(r['ownerHarvestTicks']) for r in operations))
    (data/'baseline.json').write_text(json.dumps(facts,indent=2)+'\n')
    # Внутренние и внешние рынки. Всего 8 окон по 6000 тиков.
    with (data/'samples.csv').open('w') as stream:
        writer=csv.writer(stream,lineterminator='\n')
        writer.writerow(['item','b2bUnits','b2bMinor','addressable6000','paid6000'])
        for item in sorted(set(r['itemId'] for r in goods)):
            local=[r for r in deals if r['item']==item]
            channels=total([r for r in items if r['item']==item],'channel','units')
            writer.writerow([item,sum(int(r['units']) for r in local),sum(int(r['minor']) for r in local),
                sum(channels.values())//8,sum(v for k,v in channels.items() if not k.endswith('Imports'))//8])

if __name__=='__main__':
    main()

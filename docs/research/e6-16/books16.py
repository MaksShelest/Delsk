"""Полная книга, контроль обслуживания и оценка стоимости входа на правилах конкретного запуска."""
from collections import Counter
import csv
import json
from pathlib import Path
import sys
import zipfile

HERE=Path(__file__).resolve().parent
OLD=HERE.parent/'e6-15'
sys.path.insert(0,str(OLD))
import accounting
import repair
import spares
from verify16 import lines

DATA=HERE/'data'


def trace(root,scenario):
    previous=Counter()
    for tick in range(10000,70000,10000):
        with zipfile.ZipFile(root/'checkpoints'/f'N42-{tick}.zip') as z:
            snapshot=Counter()
            for _,kind,item,used,due in repair.meters(z.read,scenario):
                snapshot[kind,item,'paid']+=used
                snapshot[kind,item,'due']+=due
        for kind in ('plant','machine','vehicle'):
            for item in ('spare','lubricant'):
                due=snapshot[kind,item,'due']
                paid=snapshot[kind,item,'paid']
                issued=paid-previous[kind,item,'paid']
                accrued=issued+due-previous[kind,item,'due']
                assert issued>=0 and accrued>=0
                yield dict(through=tick,kind=kind,item=item,newlyDue=accrued,issued=issued,cumulative=paid,due=due)
        previous=snapshot


def unit_cost(s):
    # Линейное начисление труда и износа. Уровень здания равен минимуму рецепта.
    e=s['economy']
    city=e['industry']['city']
    w=e['workshops']
    supply=e['industry']['supply']
    prices={x['itemId']:x['unitPriceMinor']/100 for x in e['productionContent']['imports']}
    items={x['id']:x for x in s['items']}
    rules={x['item']:x for x in city['policy']['exchange']['parts']}
    for row in csv.DictReader((OLD.parent/'e6-14/data/recipes.csv').open()):
        if row['recipe'] not in ('saw_planks','bake_bread','make_cheese','make_spare','assemble_drive','make_prochip',
                                 'saw_planks_v2','bake_bread_v2','make_cheese_v2'):
            continue
        r=next(x for x in s['recipes'] if x['id']==row['recipe'])
        item=r['outputItem']
        level=int(row['unlock'])
        stage=next(b['levels'][level-1] for b in s['buildingTypes'] if b['id']==row['sector'])
        cycle=int(row['P4_ticks'].split('/')[level-1])
        assert cycle==max(1,(r['fullStaffTicks']*[0,100,74,55,43,33][level]+50)//100)
        crew=r['requiredStaff']
        wage=((stage['wageMinor']*10000+w['cyclePercent']//2)//w['cyclePercent'])*w['wagePercent']/1_000_000
        labor=wage*crew*cycle
        energy=r['energyPerBatchMinor']/100
        maintenance=sum(prices[p]*max(0,level-i)*cycle/supply['serviceTicks']
                        for i,p in enumerate(('plank','steel','lubricant','spare')))
        materials=sum(prices[p['itemId']]*p['quantity'] for p in r['inputs'])
        tax=city['businessTax' if item=='spare' else 'enterpriseTax']/100
        output=r['outputQuantity']
        costs=(materials+labor+energy+maintenance)/output
        for channel in (['single','joint'] if item in rules else ['base']):
            if channel=='joint':
                sales=rules[item]['quantity']
                price=rules[item]['price']/100
            elif channel=='single':
                sales=1
                price=supply['living'][item+'Minor']/100
            else:
                sales=(500//cycle)*output
                price=items[item]['basePriceMinor']/100
            net=price*(1-tax)-costs
            yield dict(recipe=r['id'],level=level,channel=channel,work=cycle,crew=crew,lot=output,
                       materials=round(materials,3),labor=round(labor,3),energy=energy,wear=round(maintenance,3),
                       costUnit=round(costs,3),price=price,unitAfterTax=round(net,3),soldPer1000=sales,
                       minutesMargin=round(net*sales*.06,3),activePct=round(cycle*sales/output/10,2))


def investment_windows(world):
    # Денежный результат всего бизнеса до и после выбора проекта.
    # Выпуск и первый платёж цели учитываются отдельно от потока владельца.
    def records(name):
        with (DATA/(name+'.csv')).open() as f:
            return [x for x in csv.DictReader(f) if x['world']==world.name]
    state=json.loads((world/'run/final-state.json').read_bytes())
    actors={x['accountId']['value']:x['id']['value'] for x in state['participants']}
    end=state['tick']
    sites={r['plant']:r for r in records('sites') if int(r['start'])>1000}
    entries=[r for r in records('entries') if r['plant']]
    assert len(entries)==len(sites) and {r['plant'] for r in entries}==set(sites)
    closed={x['plant']:x for x in records('projects') if x['status']=='closed' and x['plant']!='0'}
    changes={a:Counter() for a in actors.values()}
    spent={a:Counter() for a in actors.values()}
    kits={a:Counter() for a in actors.values()}
    with lines(world/'run/ledger.jsonl') as f:
        for line in f:
            x=json.loads(line)
            a=actors.get(x['debitAccount']['value'])
            b=actors.get(x['creditAccount']['value'])
            if not (a or b):
                continue
            k=x['reason'].split(':')[0]
            t,n=x['tick'],x['amountMinor']
            if a:
                if k in accounting.CAPEX:
                    spent[a][t]+=n
                else:
                    changes[a][t]-=n
            if b and k not in accounting.GRANTS:
                changes[b][t]+=n
                if k=='KitPayment':
                    kits[b][t]+=n
    for r in records('owners'):
        if int(r['start'])==0:
            a=int(r['actor'])
            assert changes[a].total()==round(float(r['operating'])*100)
            assert spent[a].total()==round(float(r['investment'])*100)
    for x in sorted(entries,key=lambda r:int(r['plan'])):
        a,t,p=int(x['actor']),int(x['plan']),x['plant']
        span=min(t,10000,end-t)
        def period(series,start):
            return sum(n for tick,n in series[a].items() if start<tick<=start+span)
        before,after=period(changes,t-span),period(changes,t)
        capital=period(spent,t)
        project=closed.get(p,{})
        yield dict(world=world.name,actor=a,sector=x['sector'],plant=p,plan=t,start=x['commissioned'],
                   span=span,previous=before/100,operating=after/100,capital=capital/100,
                   after=(after-capital)/100,delta=(after-capital-before)/100,
                   kitsBefore=period(kits,t-span)/100,kitsAfter=period(kits,t)/100,
                   firstPayment=project.get('firstSale',''),review=project.get('reason',''),
                   lifetimeOutput=sites[p]['output'],load=sites[p]['load'])


def books(root):
    world=root/'N42'
    observations=list(repair.collect(world))
    scenario=json.loads((world/'run/scenario.json').read_bytes())
    assert scenario['economyProfileId']=='real-economy-v1-21'
    spares.DATA=DATA
    spares.run(scenario)
    spares.table('potential',unit_cost(scenario))
    spares.table('checkpoint-debt',trace(root,scenario))
    for k in ('service','debt'):
        with (OLD/'data'/(k+'.csv')).open() as f:
            old=csv.DictReader(f)
            fields=old.fieldnames
            records=list(old)
        new=[dict(zip(fields,row[1:],strict=True)) for row in observations if row[0]==k]
        spares.table(k,records+new)
    spares.table('demand',spares.demand())
    owners={(int(r['start']),int(r['actor'])):r for r in csv.DictReader((DATA/'owners.csv').open()) if r['world']=='N42'}
    rows=list(accounting.audit(world))
    assert len(rows)==len(owners)==22
    for r in rows:
        prior=owners[r['start'],r['actor']]
        for a,b in [('b2b','b2b'),('operating','operating'),('investment','investment'),
                    ('purchases','bought'),('links','customers'),('units','output')]:
            assert float(prior[b])==float(r[a]),(a,b,r)
        assert abs(sum(r[k] for k in ('resident','municipal','export','tech','b2b'))-float(prior['paid']))<.01
    spares.table('accounting',rows)
    spares.table('investment-windows',investment_windows(world))


if __name__=='__main__':
    root=Path(sys.argv[1])
    books(root)

"""Одна необратимая инвестиция. Окно — 240 тиков. Это модель решений, без вызова Core."""
import json
from pathlib import Path
from math import ceil
import sys
from frontier import index,write

def setup(s,industry):
    b=index(s['buildingTypes'])[industry]
    level,kit=b['levels'][1],b['workshopOutfit']
    price={x['itemId']:x['unitPriceMinor'] for x in s['economy']['productionContent']['imports']}
    cost=sum(x['quantity']*price[x['itemId']] for x in level['materials']+kit['materials'])
    assert kit['ticks']+level['constructionTicks']<=240
    return level['priceMinor']+kit['priceMinor']+cost

def offer(r,inputs,view,expanded):
    # Поток ограничен общим входом, отправлениями и числом целых оплаченных комплектов.
    t,y,n=r['fullStaffTicks'],r['outputQuantity'],r['requiredStaff']
    work=min(1+expanded,view['staff']//n)*(240//t)
    cap=min(work,view['haul'],view['demand']//y,
            *(view['stock'][x['itemId']]//x['quantity'] for x in r['inputs']))
    # Оценка на полных сменах. Все величины в младших единицах, округление затрат вверх.
    per=ceil(333*t*n/100)+r['energyPerBatchMinor']
    per+=sum(inputs[x['itemId']]*x['quantity'] for x in r['inputs'])
    per+=view['freight']+ceil((185 if not expanded else 790)*t*180/100000)
    if expanded and view.get('perBox'):
        per+=ceil(65*y/view['perBox'])
        cap=min(cap,view['boxes']*view['perBox']//y)
    return cap,per,y*view['bid']*97//100

def evaluate(r,prices,views,cash,reserve,cost,owned,when):
    # Внутри интервала сегодняшние деньги финансируют весь пакет, выручка приходит в конце.
    path=[]
    for j,v in enumerate(views):
        if j==when:
            if cash<reserve+cost or not v['permit'] or owned:
                return None
            cash-=cost
            owned=True
            path.append(-1)
        else:
            cap,per,ret=offer(r,prices,v,owned)
            units=min(cap,max(0,cash-reserve)//per) if ret>per else 0
            cash+=units*(ret-per)
            path.append(units)
    return cash,path

def choose(r,prices,views,cash,reserve,cost,owned):
    # При положительном вкладе больше партий даёт больше средств на следующей границе.
    # Нет переноса заказов или сырья. Перебор даты исчерпывает пространство этой задачи.
    best=evaluate(r,prices,views,cash,reserve,cost,owned,None)
    checks=1
    if not owned:
        for j in range(len(views)):
            plan=evaluate(r,prices,views,cash,reserve,cost,owned,j)
            checks+=1
            if plan and plan[0]>best[0]:
                best=plan
    return *best,checks

def run(name,r,prices,views,cash,cost,mode,reserve=6000):
    start=cash
    owned=False
    actual=[]
    checks=0
    forecast=None
    for j,v in enumerate(views):
        left=len(views)-j
        if mode=='oracle':
            predict=views[j:]
        elif mode=='now':
            predict=[v]
        elif mode=='guard':
            floor=dict(v)
            previous=views[j-1] if j else None
            for key in ['demand','bid','staff','haul']:
                floor[key]=min(v[key],previous[key]) if previous else 0
            predict=[v]+[floor]*(left-1)
        else:
            predict=[v]*left
        val,path,count=choose(r,prices,predict,cash,reserve,cost,owned)
        if forecast is None: forecast=val-start
        checks+=count
        invest=path[0]<0
        cash,taken=evaluate(r,prices,[v],cash,reserve,cost,owned,0 if invest else None)
        assert taken[0]==path[0]
        owned|=invest
        actual.extend(taken)
    return dict(case=name,recipe=r['id'],mode=mode,start=start,cost=cost,forecast=forecast,
        net=cash-start,period=actual.index(-1)+1 if owned else None,
        output=sum(max(0,x) for x in actual)*r['outputQuantity'],evaluations=checks,path=' '.join(map(str,actual)))

def cases(s):
    # Две одинаковые линии при полном снабжении, текущая выручка по базе, сырьё по альтернативной стоимости.
    items={x['id']:x['basePriceMinor'] for x in s['items']}
    for key,industry in [('saw_planks','woodworking'),('mill_flour','food'),('make_cheese','dairy'),('crush_stone','materials')]:
        r=index(s['recipes'])[key]
        nominal=240//r['fullStaffTicks']
        q=nominal*r['outputQuantity']
        view=dict(staff=r['requiredStaff']*2,stock={x['itemId']:2*nominal*x['quantity'] for x in r['inputs']},
            bid=items[r['outputItem']],haul=nominal*2,demand=q*2,permit=True,freight=100,
            perBox=20 if r['outputItem']=='cheese' else None,boxes=100)
        cost=setup(s,industry)
        yield 'steady',r,items,[view]*8,100000,cost
        if key!='saw_planks':continue
        low=dict(view,demand=q//2)
        closed=dict(view,haul=0)
        yield 'thin',r,items,[low]*8,100000,cost
        yield 'isolatedSpike',r,items,[view]+[low]*7,100000,cost
        yield 'breakAfterTwo',r,items,[view]*2+[low]*6,100000,cost
        yield 'opening',r,items,[low]*2+[view]*6,100000,cost
        yield 'reopen',r,items,[closed]*3+[view]*5,100000,cost
        yield 'staff',r,items,[dict(view,staff=r['requiredStaff'])]*8,100000,cost
        yield 'shared',r,items,[dict(view,haul=nominal)]*8,100000,cost
        yield 'expensiveInput',r,{**items,'wood':100},[view]*8,100000,cost
        yield 'lowCash',r,items,[view]*8,30000,cost
        yield 'priceDrop',r,items,[view]*2+[dict(view,bid=view['bid']//2)]*6,100000,cost

def study(root,out):
    s=json.loads((root/'TB/run/scenario.json').read_bytes())
    suite=list(cases(s))
    other=Path(__file__).with_name('holdout.json')
    if other.exists():
        p=json.loads(other.read_bytes())
        suite.append(tuple(p[k] for k in ('case','recipe','prices','views','cash','cost')))
    rows=[]
    for entry in suite:
        batch=[run(*entry,mode) for mode in ('now','rolling','guard','oracle')]
        assert batch[-1]['net']>=max(row['net'] for row in batch)
        for row in batch:
            row['regret']=batch[-1]['net']-row['net']
            rows.append(row)
    write(out/'plans.csv',rows)
if __name__=='__main__':
    study(Path(sys.argv[1]),Path(sys.argv[2]))

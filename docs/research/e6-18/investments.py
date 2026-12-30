"""E6.18.1. Платежи, загрузка, оплаченная продукция и окна расширения."""
from argparse import ArgumentParser
from array import array
from collections import Counter, defaultdict, deque
from dataclasses import dataclass
from pathlib import Path
import json
import sys
import csv

from economics import HERE, table
from pace import GROUPS
from observations import read_diagnostics

sys.path.insert(0,str(HERE.parents[2]/'scripts'))
from research_diary_export import CAPEX, GRANTS, SALES


def ratio(a,b):
    return 100*a/b if b else None


@dataclass
class Project:
    actor: int
    plant: int
    sector: str
    kind: str
    tier: int
    start: int
    ready: int
    price: int


@dataclass
class Lot:
    plant: int
    key: str
    level: int
    ticks: int=0
    units: int=0
    left: int=0


class Audit:
    def __init__(self, path):
        self.world=path.name
        self.run=path/'run'
        self.s=self.load('scenario')
        state=self.load('final-state')
        self.state={k:state[k] for k in ('tick','participants','buildings','inventories')}
        del state
        summary=self.load('summary')
        self.end=summary['tick']
        self.diag=read_diagnostics(self.run,self.end)
        assert summary['status']=='succeeded' and self.end==self.state['tick']==self.diag['tick']
        assert summary['stateHash']==self.diag['stateHash'] and self.end%1000==0
        self.windows=self.diag['industrial']['windows']
        assert self.windows[0]['startTick']==0 and self.windows[-1]['endTick']==self.end
        self.owners={a['accountId']['value']:a['id']['value'] for a in self.state['participants']}
        self.plants={p['id']['value']:p for p in self.state['buildings'] if p['kind']=='Production'}
        # При сносе нужен отдельный учёт интервалов существования. У
        # параллельных линий одного здания общие уровень и выходной склад.
        self.units={r['id']:r for r in self.diag['units'] if r['kind']=='workshop'}
        self.parent={p:u['enterprise'] for p,u in self.units.items()}
        assert set(self.parent.values())==self.plants.keys()
        assert all(r['firstTick']>=1 and r['lastTick']==self.end for r in self.units.values())
        self.recipes={r['id']:r for r in self.s['recipes']}
        self.projects=[]
        self.by_level=defaultdict(Counter)
        self.by_plant=defaultdict(Counter)
        self.events()
        self.trace()
        self.ledger()

    def load(self,name):
        return json.loads((self.run/(name+'.json')).read_bytes())

    def events(self):
        starts,levels,active={}, {}, {}
        self.money=defaultdict(Counter)
        intervals={}
        lots=self.lots={}
        for plant,u in self.units.items():
            if plant in self.plants:
                levels[plant]=1
            intervals[plant]=u['firstTick']
        def accrue(p, tick):
            self.by_level[p,levels[p]]['line']+=tick-intervals[p]
            intervals[p]=tick
        kinds={b'StorageConstructionStarted',b'WorkshopModernizationStarted',b'BuildingConstructed',
               b'BuildingUpgraded',b'WorkshopModernizationCompleted',b'WorkshopBatchStarted',
               b'WagesPaid',b'EnergyPaid',b'ProductionCompleted',b'MaintenanceUsed',
               b'ConsumerOrderClosed',b'DurableMiss',b'WorkshopOutfitStarted',b'WorkshopOutfitCompleted'}
        with (self.run/'events.jsonl').open('rb') as f:
            for raw in f:
                if raw.partition(b'"type":"')[2].partition(b'"')[0] not in kinds:
                    continue
                e=json.loads(raw)
                typ,p,t=e['type'],e['entityId'],e['tick']
                if typ in ('ConsumerOrderClosed','DurableMiss'):
                    window=(t-1)//10000
                    self.money[typ,e['itemId'],window][e['reasonCode']]+=e['quantity']
                    continue
                actor=e['actorId']['value']
                c=e['commandId']
                if typ=='WorkshopOutfitStarted':
                    starts[e['quantity']]=e
                elif typ=='WorkshopOutfitCompleted':
                    extra=e['quantity']
                    first=starts[extra]
                    assert self.parent[extra]==p and extra not in levels and intervals[extra]==t
                    levels[extra]=levels[p]
                    self.projects.append(Project(actor,p,self.plants[p]['typeId'],typ,levels[p],
                                                  first['tick'],t,first['amountMinor']))
                elif typ in ('StorageConstructionStarted','WorkshopModernizationStarted'):
                    starts[c]=e
                elif typ in ('BuildingConstructed','BuildingUpgraded','WorkshopModernizationCompleted'):
                    if p not in self.plants:
                        continue
                    first=starts[c]
                    if typ=='BuildingConstructed':
                        tier=1
                        assert intervals[p]==t
                    elif typ=='BuildingUpgraded':
                        tier=int(e['reasonCode'])
                        assert tier==levels[p]+1
                        for v in levels:
                            if self.parent[v]==p:
                                accrue(v,t)
                                levels[v]=tier
                    else:
                        tier=e['quantity']
                    self.projects.append(Project(actor,p,self.plants[p]['typeId'],typ,tier,
                                                  first['tick'],t,first['amountMinor']))
                elif typ=='WorkshopBatchStarted':
                    plant=int(e['reasonCode'])
                    assert plant not in active
                    active[plant]=lots[p]=Lot(plant,e['itemId'],levels[plant])
                elif typ=='ProductionCompleted':
                    lot=lots[p]
                    lot.units=lot.left=e['quantity']
                    assert active.pop(lot.plant) is lot and lot.ticks>0
                    self.by_level[lot.plant,lot.level]['made']+=lot.units
                    self.by_level[lot.plant,lot.level]['completed']+=lot.ticks
                elif p in self.units:
                    out=self.by_level[p,levels[p]]
                    if typ=='WagesPaid':
                        active[p].ticks+=1
                        out['work']+=1
                        out['pay']+=e['amountMinor']
                        out['staff']+=e['quantity']
                        out['full']+=self.recipes[active[p].key]['requiredStaff']
                    if typ=='EnergyPaid':
                        out['power']+=e['amountMinor']
                    if typ=='MaintenanceUsed':
                        out[e['itemId']]+=e['quantity']
        assert levels.keys()==self.units.keys()
        for p in levels:
            accrue(p,self.end+1)
            assert levels[p]==self.plants[self.parent[p]]['level']
            assert sum(q['work'] for (i,_),q in self.by_level.items() if i==p)==self.units[p]['advancedTicks']

    def trace(self):
        # Товар учитывается в опыте только в пределах выпущенного этим
        # предпринимателем. Для распределения затрат между партиями берём FIFO.
        unclaimed=defaultdict(deque)
        completed=defaultdict(list)
        self.credits=defaultdict(Counter)
        for g in self.load('development')['grants']:
            k=g['owner'],g['industry'],g['itemId']
            if g['source']=='Production':
                lot=self.lots[g['sourceId']]
                assert lot.units==g['quantity']
                unclaimed[k].append(lot)
                completed[self.parent[lot.plant],k[-1]].append((g['tick'],lot))
            elif g['source']=='Paid':
                n=g['quantity']
                while n:
                    lot=unclaimed[k][0]
                    applied=min(n,lot.left)
                    q=self.by_level[lot.plant,lot.level]
                    q['paid']+=applied
                    q['paidWork']+=lot.ticks*applied/lot.units
                    # Для общего горизонта не зачитываем позднюю продажу
                    # партии, даже если сама партия была готова раньше.
                    c=self.credits[(g['tick']-1)//1000]
                    c['paid']+=applied
                    c['paidWork']+=lot.ticks*applied/lot.units
                    lot.left-=applied
                    n-=applied
                    if not lot.left:
                        unclaimed[k].popleft()
        stores={s['id']['value']:s for s in self.state['inventories']}
        for p,b in self.plants.items():
            for item in stores[b['outputId']['value']]['stock']:
                free=item['quantity']-item['reserved']
                rows=completed[p,item['itemId']]
                # Эквивалент времени последних партий, останься они на выходе.
                remaining=free
                for _,lot in reversed(rows):
                    n=min(remaining,lot.units)
                    remaining-=n
                    q=self.by_level[lot.plant,lot.level]
                    q['stock']+=n
                    q['stockWork']+=n*lot.ticks/lot.units
                    if self.end-rows[-1][0]>=1000:
                        q['oldStock']+=n
                        q['oldStockWork']+=n*lot.ticks/lot.units
                    if not remaining:
                        break
                assert not remaining or item['itemId']=='box'
        for (p,_),d in self.by_level.items():
            self.by_plant[self.parent[p]].update(d)
        for w in self.windows:
            for h in w['actors'].values():
                records=defaultdict(Counter)
                for unit,obs in h['lines'].items():
                    records[self.parent[int(unit)]].update(obs)
                for p,obs in records.items():
                    d=self.by_plant[p]
                    for k in ('lineTicks','advancedTicks','enabledTicks','openOrderTicks','openOrderAdvancedTicks'):
                        d[k]+=obs[k]
                    # Снимок production начинается со следующего тика после
                    # постройки, а actors.lines включает тик открытия цеха.
                    f=w['production'].get(str(p),{})
                    opened=w['startTick']<self.units[p]['firstTick']<=w['endTick']
                    assert f.get('lineTicks',0)+int(opened)==obs['lineTicks']
                    assert f.get('advanced',0)==obs['advancedTicks']
                    stops=f.get('stops',{})
                    d['missing']+=stops.get('NoInputs',0)
                    d['paused']+=stops.get('UserPaused',0)+int(opened)
                    d['noStaff']+=stops.get('NoStaff',0)
                    if obs['enabledTicks']>=500 and 4*stops.get('NoInputs',0)<=obs['enabledTicks']:
                        d['supplied']+=obs['enabledTicks']
                        d['suppliedWork']+=obs['advancedTicks']
        for p,d in self.by_plant.items():
            assert d['line']==d['lineTicks'] and d['work']==d['advancedTicks']
            for reason,field in [('UserPaused','paused'),('NoInputs','missing'),('NoStaff','noStaff')]:
                assert d[field]==sum(u['ticksByReason'].get(reason,0) for i,u in self.units.items() if self.parent[i]==p)
            assert d['paid']<=d['made'] and d['paidWork']<=d['completed']+1e-6
        total=sum(self.by_plant.values(),Counter())
        wages=sum(a['productionPayrollMinor'] for w in self.windows for a in w['actors'].values())
        energy=sum(a['energyMinor'] for w in self.windows for a in w['actors'].values())
        assert total['pay']==wages and total['power']==energy
        assert total['made']==sum(row['units'] for row in self.diag['experiment']['production'])

    def ledger(self):
        # Доход одного владельца по всему портфелю. Общий входной склад
        # и общий счёт не позволяют разделить прибыль по цехам.
        self.cash={o:{k:array('q',[0])*(self.end+1) for k in ('op','capex','sales','kit')}
                   for o in self.owners.values()}
        with (self.run/'ledger.jsonl').open('rb') as f:
            for raw in f:
                e=json.loads(raw)
                reason=e['reason'].split(':')[0]
                if reason in GRANTS:
                    continue
                source=self.owners.get(e['debitAccount']['value'])
                target=self.owners.get(e['creditAccount']['value'])
                t,v=e['tick'],e['amountMinor']
                if target:
                    self.cash[target]['op'][t]+=v
                    if reason in SALES:
                        self.cash[target]['sales'][t]+=v
                    if reason in ('KitPayment','KitSale'):
                        self.cash[target]['kit'][t]+=v
                if source:
                    if reason in CAPEX:
                        self.cash[source]['capex'][t]+=v
                    else:
                        self.cash[source]['op'][t]-=v
        for row in self.diag['experiment']['owners']:
            a=self.cash[row['actor']]
            assert sum(a['op'])==row['beforeInvestment'] and sum(a['capex'])==row['investment']

    def prefixes(self):
        if self.end<90000:
            return
        for end in sorted({20000,30000,50000,70000,90000,self.end}):
            projects=[p for p in self.projects if p.ready<=end]
            count=Counter(p.kind for p in projects)
            levels={}
            for p in projects:
                if p.kind in ('BuildingConstructed','BuildingUpgraded'):
                    levels[p.plant]=p.tier
            tiers=Counter(levels.values())
            assert sum(levels.values())==len(levels)+count['BuildingUpgraded']
            q=Counter()
            for i,w in enumerate(self.windows[:end//1000]):
                q.update(self.credits[i])
                for a in w['actors'].values():
                    for k in ('lineTicks','advancedTicks','outputUnits','productionPayrollMinor','energyMinor'):
                        q[k]+=a[k]
            assert q['paid']<=q['outputUnits'] and q['paidWork']<=q['advancedTicks']+1e-6
            op=sum(sum(a['op'][:end+1]) for a in self.cash.values())
            capex=sum(sum(a['capex'][:end+1]) for a in self.cash.values())
            yield dict(world=self.world,end=end,plants=len(levels),extra=count['WorkshopOutfitCompleted'],
                       upgrades=count['BuildingUpgraded'],modern=count['WorkshopModernizationCompleted'],
                       **{f'level{k}':tiers[k] for k in range(1,6)},
                       line=q['lineTicks'],work=q['advancedTicks'],load=ratio(q['advancedTicks'],q['lineTicks']),
                       made=q['outputUnits'],credited=q['paid'],paidWork=q['paidWork'],
                       paidLoad=ratio(q['paidWork'],q['lineTicks']),pay=q['productionPayrollMinor']/100,
                       energy=q['energyMinor']/100,op=op/100,capex=capex/100,after=(op-capex)/100)

    def projects_at(self):
        for event in self.projects:
            p,a,t=event.plant,event.actor,event.start
            age=t-self.units[p]['firstTick']
            paid=self.cash[a]
            assert paid['capex'][t]>=event.price
            record=dict(world=self.world,actor=a,plant=p,sector=event.sector,kind=event.kind,
                        tier=event.tier,start=t,ready=event.ready,price=event.price/100,
                        beforeAge=age if age>=0 else None)
            for h in (3000,10000):
                # Сравниваем два полных равных окна по дате списания.
                # Неизвестный будущий результат не превращается в нулевой.
                enough=t>h and t+h-1<=self.end
                def change(key):
                    series=paid[key]
                    return sum(series[t:t+h])-sum(series[t-h:t])
                delta=change('op') if enough else None
                cost=sum(paid['capex'][t:t+h])
                net=delta-cost if enough else None
                adjacent=sum(x.actor==a and x is not event and t-h<=x.start<t+h for x in self.projects)
                payback=None
                if enough and net>=0:
                    old=sum(paid['op'][t-h:t])
                    gain=0
                    for k in range(100,h+1,100):
                        gain+=sum(paid['op'][t+k-100:t+k])-sum(paid['capex'][t+k-100:t+k])
                        if gain*h<old*k:
                            payback=None
                        elif payback is None:
                            payback=k
                for k,v in dict(op=delta/100 if enough else None,capital=cost/100,
                                afterAll=net/100 if enough else None,other=adjacent,recovered=payback,
                                sales=change('sales')/100 if enough else None,
                                kit=change('kit')/100 if enough else None).items():
                    record[k+str(h)]=v if enough else None
            yield record

    @staticmethod
    def totals(d):
        return dict(line=d['line'],work=d['work'],load=ratio(d['work'],d['line']),
                    staffed=ratio(d['staff'],d['full']),pay=d['pay']/100,energy=d['power']/100,
                    plank=d['plank'],steel=d['steel'],lubricant=d['lubricant'],spare=d['spare'],
                    made=d['made'],credited=d['paid'],paidWork=d['paidWork'],
                    stock=d['stock'],stockWork=d['stockWork'],oldStock=d['oldStock'],
                    oldStockWork=d['oldStockWork'],unfinished=d['work']-d['completed'])

    def panel(self):
        levels=defaultdict(Counter)
        sectors=defaultdict(Counter)
        for (p,l),d in self.by_level.items():
            levels[l].update(d)
            sectors[self.plants[self.parent[p]]['typeId']].update(d)
        for k,sub in [('level',levels),('sector',sectors)]:
            for i in sorted(sub):
                yield dict(world=self.world,by=k,group=i,**self.totals(sub[i]))

    def overall(self):
        d=sum(self.by_plant.values(),Counter())
        credited=sum((v for v in self.by_plant.values() if v['paid']),Counter())
        active=sum((v for v in self.by_plant.values() if v['made']),Counter())
        complete=Counter(e.kind for e in self.projects)
        starved=sum(a['starvedTicks'] for w in self.windows for a in w['actors'].values())
        available=d['work']+d['missing']+d['noStaff']-starved
        assert available>=d['work']
        return dict(world=self.world,end=self.end,plants=len(self.plants),extra=complete['WorkshopOutfitCompleted'],
                    upgrades=complete['BuildingUpgraded'],modern=complete['WorkshopModernizationCompleted'],
                    **self.totals(d),missing=d['missing'],paused=d['paused'],noStaff=d['noStaff'],
                    active=ratio(active['work'],active['line']),enabled=d['enabledTicks'],
                    on=ratio(d['work'],d['enabledTicks']),creditLine=credited['line'],
                    activePaid=ratio(credited['work'],credited['line']),public=d['openOrderTicks'],
                    onPublic=ratio(d['openOrderAdvancedTicks'],d['openOrderTicks']),
                    supplied=d['supplied'],onSupplied=ratio(d['suppliedWork'],d['supplied']),
                    fed=available,whenFed=ratio(d['work'],available),starved=starved,
                    paidLoad=ratio(d['paidWork'],d['line']),oldShare=ratio(d['oldStockWork'],d['work']))

    def consumers(self):
        # Состояние потребительских кошельков и отдельного счёта сбережений.
        # Группировка по назначению расходов. Индивидуальных счетов у жителей нет.
        snapshots={r['tick']:r['city'] for r in self.diag['community']}
        for end in sorted(t for t in snapshots if t%10000==0 or t==self.end):
            city=snapshots[end]
            data=city['data']
            regular=data['consumers']['totals']
            durable=data['facts']['purchases']
            mappings=[('regular',regular),('durable',durable)]
            for index,keys in enumerate(GROUPS):
                if keys:
                    mappings.append((str(index),[r for r in regular if r['item'] in keys.split()]))
            for group,goods in mappings:
                totals=Counter()
                for r in goods:
                    totals.update({k:v for k,v in r.items() if isinstance(v,int)})
                sold=totals['localUnits']+totals['importUnits']
                assert totals['demand']==sold+sum(totals[k] for k in ('noMoney','noStock','tooDear','pending'))
                assert sum(r['localMinor']+r['importMinor'] for r in regular)==city['paid']
                assert sum(r['localMinor']+r['importMinor'] for r in durable)==data['facts']['durablePaid']
                money=totals['localMinor']+totals['importMinor']
                allocation=data['living']['allocated'][int(group)] if group.isdigit() else None
                typ='DurableMiss' if group=='durable' else 'ConsumerOrderClosed'
                reasons=sum((self.money[typ,r['item'],w] for r in goods for w in range((end+9999)//10000)),Counter())
                assert totals['noMoney']==reasons['NoBudget']+reasons['NoMoney']
                yield dict(world=self.world,end=end,group=group,demand=totals['demand'],sold=sold,
                           local=totals['localUnits'],imported=totals['importUnits'],noMoney=totals['noMoney'],
                           noStock=totals['noStock'],price=totals['tooDear'],pending=totals['pending'],
                           localPaid=totals['localMinor']/100,importPaid=totals['importMinor']/100,
                           basket=totals['demandMinor']/100,assigned=allocation/100 if allocation is not None else None,
                           paid=money/100,limited=reasons['NoBudget'],short=reasons['NoMoney'])

    def budgets(self):
        snapshots={r['tick']:r['city'] for r in self.diag['community']}
        assert sorted(snapshots)==list(range(100,self.end+1,100))
        base=self.s['economy']['cityDemand']['wagePercent']
        variable=self.s['economy']['industry']['city']['policy'].get('variableSpending',False)
        before=funded=carry=0
        count=Counter()
        for end,city in sorted(snapshots.items()):
            data=city['data']
            net=city['funded']+data['living']['savings']+data['facts']['durablePaid']-data['expired']
            # По приросту реально назначенного бюджета восстанавливаем
            # применённую долю с точностью до переноса остатка в 1/100 копейки.
            options=range(base,base+16,5) if variable else [base]
            candidates=[(v,amount%100) for v in options if
                        (amount:=(net-before)*v+carry)//100==city['funded']-funded]
            assert len(candidates)==1
            pct,carry=candidates[0]
            before,funded=net,city['funded']
            count[pct]+=1
            if end%10000 and end!=self.end:
                continue
            assert net==self.windows[end//1000-1]['living']['earnedMinor']
            remote,*civic=data['salary']
            private=sum(a['payrollMinor'] for w in self.windows[:end//1000] for a in w['actors'].values())
            wallet=sum(data['wallet'])
            savings=data['living']['savings']
            spent=data['facts']['durablePaid']
            assert city['error']==0 and city['income']==remote+sum(civic)+private
            assert net==wallet+savings+city['paid']+spent
            assert city['funded']==city['paid']+wallet+data['expired']
            yield dict(world=self.world,end=end,residents=city['residents'],share=base,
                       variable=variable,effective=ratio(city['funded'],net),
                       **{f'periods{q}':count[q] for q in (65,70,75,80)},
                       remote=remote/100,public=sum(civic)/100,private=private/100,
                       tax=(city['income']-net)/100,net=net/100,regular=city['paid']/100,
                       assigned=city['funded']/100,expired=data['expired']/100,
                       wallet=wallet/100,savings=savings/100,durable=spent/100)


def save(paths,folder,append):
    folder.mkdir(exist_ok=True,parents=True)
    records=defaultdict(list)
    for path in paths:
        print(path.name,flush=True)
        a=Audit(path)
        records['lines'].append(a.overall())
        if a.end>=90000:
            records['prefixes'].extend(a.prefixes())
        records['growth'].extend(a.projects_at())
        records['industries'].extend(a.panel())
        records['baskets'].extend(a.consumers())
        records['earnings'].extend(a.budgets())
        del a
    for name,rows in records.items():
        name='seen-'+name
        file=folder/(name+'.csv')
        if append and file.exists():
            names={p.name for p in paths}
            with file.open(encoding='utf-8-sig',newline='') as source:
                rows.extend(row for row in csv.DictReader(source) if row['world'] not in names)
        table(folder,name,sorted(rows,key=lambda r:r['world']))


if __name__=='__main__':
    parser=ArgumentParser(description=__doc__)
    parser.add_argument('paths',nargs='+',type=Path,help='каталоги законченных миров, содержащие run/')
    parser.add_argument('--out',type=Path,default=HERE/'model')
    parser.add_argument('--append',action='store_true',help='обновить только указанные миры')
    args=parser.parse_args()
    save(args.paths,args.out,args.append)

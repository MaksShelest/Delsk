"""Статическая смета промышленных профилей. Не выполняет тиков и не меняет мир."""
from argparse import ArgumentParser
from collections import Counter, defaultdict
from functools import lru_cache
from math import ceil, floor, inf
from pathlib import Path
import csv
import json
import subprocess

from measure66 import DOC, read, table
from study import run

# Точки чувствительности, не новые правила игры.
PATHS = {'short':8, 'typical':25, 'long':55}
SOURCES = ('manual', 'machine', 'own', 'local', 'import', 'mixed')
PRODUCTS = read(Path('config/vnext/opening-industries.json'))


def index(rows, name='id'):
    return {row[name]:row for row in rows}


def parts(row, field='materials'):
    return {p['itemId']:p['quantity'] for p in row.get(field,[])}


def check_graph(recipes):
    edges = defaultdict(set)
    for r in recipes:
        edges[r['outputItem']].update(parts(r,'inputs'))
    done = set()
    def visit(k, path):
        if k in path:
            raise ValueError('Циклическая переработка ' + ' → '.join((*path,k)))
        if k not in done:
            for v in edges.get(k,()):
                visit(v, (*path,k))
            done.add(k)
    for k in edges:
        visit(k,())


class Model:
    def __init__(self, path, observations):
        src = read(path)
        # Цены с двумя округлениями, ставки, неполный штат, упаковка и содержание из Core.
        data = json.loads(subprocess.check_output(['dotnet', run.DLL, '--balance-input', path]))
        self.id = data['id']
        self.world = w = src['world']
        self.rules = r = w['rules']
        self.policy = r['industry']
        self.content = r['productionContent']
        self.quotes = index(data['quotes'],'itemId')
        self.rows = index(data['rows'])
        self.travel = data['travel']
        self.buildings = index(w['buildingTypes'])
        self.recipes = index(w['recipes'])
        self.resources = index(w['resources'],'itemId')
        self.mines = {p['itemId']:(t['levels'][0],p['quantity']) for t in w['equipmentTypes']
                      for p in t['levels'][0]['outputByResource']}
        self.imports = index(self.content['imports'],'itemId')
        self.base = {i['id']:i['basePriceMinor'] for i in w['items']}
        self.vol = {i['id']:i['unitVolume'] for i in w['items']}
        self.tax = self.policy['salesTax']/100
        self.cart = r['enterpriseSupply']['cartCapacity']
        self.truck = next(x for x in r['fleet']['models'] if not x.get('equipmentTypeId') and not x['materialsOnly'])
        self.goods = defaultdict(list)
        self.observed = observations
        check_graph(w['recipes'])
        assert self.rows.keys()==self.recipes.keys() and self.quotes.keys()==self.base.keys()
        for key,row in self.rows.items():
            self.goods[self.recipes[key]['outputItem']].append(key)
            for x in row['staff']:
                assert x['reserve']==ceil(x['payroll100']/100)
        assert all(q['export']<q['floor']<=q['normal']<=q['peak'] for q in self.quotes.values())

    def cost(self, row):
        return row['priceMinor']+sum(n*self.quotes[k]['normal'] for k,n in parts(row).items())

    def capital(self,key):
        row = self.rows[key]
        levels = self.buildings[row['sector']]['levels'][:row['level']]
        start = self.cost(levels[0])+6*self.world['plotPriceMinor']
        upgrades = sum(map(self.cost,levels[1:]))+sum(self.cost(z) for z in self.content['modernizations'] if z['version']<=row['version'])
        return start,upgrades

    def equipment(self,k):
        m, rate = self.mines[k]
        node = self.resources[k]['private']
        return m['priceMinor']+node['purchasePriceMinor'], m['cycleTicks']/rate, m['minimumCrew']*m['wageMinor']

    def service(self,key):
        q = self.rows[key]
        return sum(n*self.quotes[k]['normal'] for k,n in parts(q,'upkeep').items())*self.policy['plantUse']/10000000

    def trip(self,k,n,distance,capacity,fill,truck,manual=False):
        # Удельные затраты рейса с оборотом тары. Полная загрузка допускает консолидацию партий.
        v = self.vol[k]
        lot = max(1,floor(capacity*fill/v))
        trips = n/lot
        perf = self.rules['handling']['personalVolumePerTick']
        if truck and manual:
            raise ValueError('Нужна перегрузка ручной добычи в кузов')
        if truck:
            perf = min(self.rules['fleet']['baseHandling'] or 10,truck['handlingMax'])
        speed = self.travel['trucking'][truck['id']][0] if truck else self.travel['walking']
        moving = 2*ceil(speed*distance)*trips
        loading = ceil(lot*v/perf)*trips
        handling = (1 if manual else 2)*loading
        debit = Counter(travel=moving,loading=0 if manual else loading,unloading=loading,trips=trips)
        if truck:
            policy = self.policy
            billing = self.rules['billing']
            debit['driver'] = self.world['logistics']['wageMinor']*(moving+handling)
            debit['road'] = 2*distance*trips*billing['lightIncrementMinor']*billing['classFactors'][truck['id']]/10000
            debit['vehicleService'] = 2*distance*trips*policy['vehicleUse']/(100*policy['truckDistance'])*self.parts_cost()
        else:
            debit['owner'] = moving+handling
        return debit

    def parts_cost(self):
        return sum(self.quotes[i]['normal'] for i in ('lubricant','spare'))

    @lru_cache(None)
    def upstream(self, item, sector, level, version):
        # Полная себестоимость, без внутренней реализации, повторного налога и выручки за остатки.
        candidates = []
        for k in self.goods[item]:
            x = self.rows[k]
            if x['sector']!=sector or x['level']>level or x['version']>version:
                continue
            r = self.recipes[k]
            cost = x['staff'][-1]['payroll100']/100+r['energyPerBatchMinor']+self.service(k)*180*r['fullStaffTicks']
            ticks, vol = r['fullStaffTicks'], 0
            people = ticks*r['requiredStaff']
            for part,n in parts(r,'inputs').items():
                price, time, labor, incoming = self.upstream(part,sector,level,version)
                cost += price*n
                ticks += time*n
                people += labor*n
                vol += incoming*n
            if x['perBox']:
                cost += r['outputQuantity']*self.quotes['box']['normal']/x['perBox']
            candidates.append(tuple(v/r['outputQuantity'] for v in (cost,ticks,people,vol)))
        return min(candidates,default=(self.quotes[item]['normal'],0,0,self.vol[item]))

    def estimate(self,key,source='mixed',distance=25,fill=1,staff=-1,delay=0,demand=None,load=1,
                 capacity=None,vehicle=None,raw_factor=1,instant=False,unlimited=False,lines=1,
                 self_drive=False,packing=True,level_override=None,mechanized=False,export_factor=1):
        row, recipe = self.rows[key], self.recipes[key]
        sector, level = row['sector'],level_override or row['level']
        building = self.buildings[sector]['levels'][level-1]
        if lines > building['workshopSlots'] or level < row['level']:
            raise ValueError('Недоступная конфигурация цеха')
        people = row['staff'][staff]
        cycle = people['ticks']
        item, n = recipe['outputItem'],recipe['outputQuantity']
        start, upgrade = self.capital(key)
        cash = Counter()
        route = Counter()
        extra_work = Counter()
        supplies = parts(recipe,'inputs')
        physical = sum(self.vol[k]*v for k,v in supplies.items())<=building['inputCapacity'] and n*self.vol[item]<=building['outputCapacity']
        per_box = row['perBox']
        upkeep = self.service(key)
        if level_override:
            # При сравнении уровней выше минимального берём нормы уровня из выгрузки Core.
            per_box = row['boxesByLevel'][level-1]
            upkeep = sum(n*self.quotes[k]['normal'] for k,n in parts(row['serviceByLevel'][level-1]).items())*self.policy['plantUse']/10000000
            upgrade += sum(map(self.cost,self.buildings[sector]['levels'][row['level']:level]))
        boxes = n/per_box if packing and per_box else 0
        physical &= sum(self.vol[k]*v for k,v in supplies.items())+ceil(boxes)*self.vol['box']<=building['inputCapacity']
        if boxes:
            supplies['box'] = supplies.get('box',0)+boxes
        truck = vehicle or (self.truck if source=='machine' else None)
        cap = truck['capacityVolume'] if truck else capacity or self.cart
        equipment = truck['priceMinor'] if truck else (self.rules['enterpriseSupply']['cartPriceMinor'] if cap==self.cart else 0)
        extraction = inflow = machine_labor = machine_count = 0
        term_limit = inf
        for k,q in supplies.items():
            raw = k in self.resources
            field = 'packing' if k=='box' and boxes else 'raw' if k not in self.goods else 'components'
            by_machine = (source=='machine' or mechanized) and k in self.mines
            manual = raw and source in ('manual','mixed') and not by_machine
            if manual:
                extraction += self.world['harvestTicksPerUnit']*q
                route['owner'] += self.world['harvestTicksPerUnit']*q
            elif by_machine:
                asset, ticks, wages = self.equipment(k)
                equipment += asset
                machine_count += self.mines[k][0]['minimumCrew']
                machine_labor += self.mines[k][0]['minimumCrew']*ticks*q
                extraction += ticks*q
                cash['extraction'] += ticks*q*wages
                cash['machineService'] += ticks*q*self.parts_cost()*self.policy['mineUse']/(100*self.policy['machineTicks'])
            elif source=='own' and self.upstream(k,sector,level,row['version'])[1]>0:
                price, time, labor, volume = self.upstream(k,sector,level,row['version'])
                cash[field] += price*q
                extra_work.update(dict(process=time*q,people=labor*q))
                route['owner'] += 2*ceil(q*self.vol[k]/self.rules['handling']['personalVolumePerTick'])
                # Подвоз исходных компонентов предшественника отдельным рейсом от терминала.
                z = self.trip(k,q*volume/self.vol[k],distance,cap,fill,None)
                route.update(z)
                inflow += z['travel']+z['loading']+z['unloading']
                continue
            elif source in ('local','mixed') and (raw or k in self.goods):
                cash[field] += q*self.base[k]*raw_factor
            else:
                cash[field] += q*self.quotes[k]['normal']*raw_factor
                rule = self.imports[k]
                trade = self.content['trade']
                periods = 1-trade['shortagePeriods']/trade['cyclePeriods'] if trade['enabled'] else 1
                term_limit = min(term_limit,rule['package']*periods/(q*rule['refreshTicks']))
            leg = self.trip(k,q,distance,min(cap,building['inputCapacity']),fill,truck,manual)
            route.update(leg)
            inflow += leg['travel']+leg['loading']+leg['unloading']
        route.update(self.trip(item,n,distance,min(cap,building['outputCapacity']),fill,truck))
        if truck and self_drive:
            route['owner'] += route['travel']+route['loading']+route['unloading']
            route['driver'] = 0
        for k in ('driver','road','vehicleService'):
            cash[k] = route[k]
        cash['energy'] = recipe['energyPerBatchMinor']
        cash['payroll'] = people['payroll100']/100
        cash['service'] = upkeep*(160*recipe['fullStaffTicks']+20*cycle/lines)
        process = (cycle+extra_work['process'])/lines
        # Один владелец, одна машина на вид ресурса, один транспорт. В пути и за рулём нельзя добывать вручную.
        haul = route['travel']+route['loading']+route['unloading']
        constrained = max(process/load,0 if instant else haul,extraction,extraction if instant else route['owner'],
                          0 if unlimited else 1/term_limit, n*1000/demand if demand else 0)
        span = constrained+delay
        cash['idle'] = max(0,span-cycle/lines)*upkeep*20
        gross = n*min(self.quotes[item]['floor']-1, floor(self.quotes[item]['export']*export_factor))
        tax = gross*self.tax
        cost = sum(cash.values())
        working = ceil(cost*(1+delay/process))+int(lines-1)*ceil(cost)
        capital = start+upgrade+equipment+working
        margin = gross-tax-cost
        labor = people['n']*cycle+extra_work['people']
        crew = people['n']*lines+machine_count+int(bool(truck and not self_drive))
        labor += machine_labor+(haul if truck and not self_drive else 0)
        observed = self.observed.get(sector)
        feasible = physical and demand!=0
        count = 1000/span if feasible else 0
        return dict(profile=self.id,sector=sector,recipe=key,version=row['version'],level=level,source=source,
            inputs=parts(recipe,'inputs'),product=item,quantity=n,volume=n*self.vol[item],inVolume=sum(q*self.vol[k] for k,q in supplies.items()),
            staff=people['n'],crew=crew,cycle=cycle,personTicks=labor,boxes=boxes,raw=cash['raw'],components=cash['components'],
            packing=cash['packing'],extraction=cash['extraction'],machineService=cash['machineService'],energy=cash['energy'],
            payroll=cash['payroll'],driver=cash['driver'],road=cash['road'],vehicleService=cash['vehicleService'],
            service=cash['service'],idleRate=upkeep*20,storage=0,idle=cash['idle'],tax=tax,start=start,upgrade=upgrade,equipment=equipment,
            working=working,capital=capital,depreciationEstimate=(capital-working)*span/60000,ownerEstimate=route['owner'],
            cost=cost,unitCost=cost/n,breakEven=ceil(cost/(n*(1-self.tax))),price=gross/n,gross=gross,
            grossMargin=gross-cash['raw']-cash['components']-cash['packing'],afterTaxCost=cost+tax,operating=margin,
            minSold=ceil(cost*n/(gross-tax)),profit1000=margin*count,profitPerWorker=margin*count/crew,
            return1000=margin*count/capital,perOwnerTick=margin/route['owner'] if route['owner'] else None,
            payback=capital*span/margin if feasible and margin>0 else None,nominal1000=n*1000/recipe['fullStaffTicks'],
            capacity1000=n*count,observedLoad=observed,span=span,extractionTicks=extraction,inboundTicks=inflow,
            travel=route['travel'],loading=route['loading'],unloading=route['unloading'],ownerTicks=route['owner'],
            importCap1000=None if term_limit==inf else term_limit*n*1000,physical=physical)

    def corridor(self):
        for k,q in self.quotes.items():
            v = self.vol[k]
            lot = self.cart//v
            if k in self.resources:
                _,ticks,wage = self.equipment(k)
                unit = ticks*(wage+self.parts_cost()*self.policy['mineUse']/(100*self.policy['machineTicks']))
            else:
                unit = min((x['unitCost'] for x in (self.estimate(t,'mixed') for t in self.goods[k])
                            if x['version']==1 and x['physical']),default=None)
            # У владельца нет тарифа за ходьбу. Для сравнения считаем 1 сотую за тик отдельно.
            local = self.trip(k,1,16,self.cart,1,None)['owner']+5/lot
            imp = self.trip(k,1,32,self.cart,1,None)['owner']+5/lot
            outside = self.trip(k,1,25,self.cart,1,None)['owner']
            seller = floor(max(unit/(1-self.tax),q['export']-outside/(1-self.tax)))+1 if unit is not None else None
            buyer = ceil(q['normal']+imp-local)-1
            ask = max(self.base[k],seller) if seller else None
            saving = 100*(1-(ask+local)/(q['normal']+imp)) if ask else None
            yield dict(profile=self.id,item=k,base=self.base[k],volume=v,**{j:x for j,x in q.items() if j!='itemId'},
                localCost=unit,minAsk=seller,askTest=ask,localTrip=local,deliveredLocal=ask+local if ask else None,
                importTrip=imp,deliveredImport=q['normal']+imp,maxAsk=buyer,feasible=bool(seller and seller<=buyer),
                savingPct=saving,importBelowCost=unit is not None and q['normal']<unit,
                stressFeasible=bool(seller and seller+self.trip(k,1,55,self.cart,.5,None)['owner']+5/max(1,lot//2)<q['floor']+imp),
                retailLimit=(self.base[k]*self.rules['cityDemand']['pricePercent']//100
                    if k in ('bread','cheese','cream','curd','pastry','furniture','electronics') else None))

    def search(self):
        # Ограниченный поиск целых изменений одного входа при неизменной логистике.
        for key,row in self.rows.items():
            if row['version']!=1:
                continue
            r = self.recipes[key]
            quoted = self.estimate(key,'import')
            for k,n in parts(r,'inputs').items():
                selected = False
                for change in range(0,n//3+1):
                    revised = n-change
                    net = quoted['operating']+change*self.quotes[k]['normal']
                    pick = not selected and net>0 and revised*self.vol[k]<=self.cart
                    selected |= pick
                    yield dict(profile=self.id,recipe=key,input=k,old=n,new=revised,firstFeasible=pick,
                        cartTrips=ceil(revised*self.vol[k]/self.cart),batchNet=net,positive=net>0)


def load_observations(path, key):
    if not path.exists():
        return {}
    with path.open(encoding='utf-8') as f:
        return {r['id']:float(r['utilizationPct'])/100 for r in csv.DictReader(f)
                if r['run']==key and r['utilizationPct'] and float(r['utilizationPct'])>0}


def main():
    parser = ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('profiles',type=Path,nargs='+')
    parser.add_argument('--observations',type=Path,default=DOC/'data/sectors.csv')
    parser.add_argument('--run',default='R42')
    args = parser.parse_args()
    args.out.mkdir(exist_ok=True,parents=True)
    spec = load_observations(args.observations,args.run)
    rows, sensitivity, prices, grid, dominance = [], [], [], [], []
    for path in args.profiles:
        m = Model(path,spec)
        for key,x in m.rows.items():
            for source in SOURCES:
                base = m.estimate(key,source)
                rows.append(base)
                modes = dict(short=dict(distance=8),long=dict(distance=55),half=dict(fill=.5),
                    minimum=dict(staff=0),limited=dict(demand=base['capacity1000']/2),late=dict(delay=60),
                    buffer=dict(unlimited=True),instant=dict(instant=True),high=dict(load=.85),
                    noPacking=dict(packing=False),decision=dict(delay=5),weakBid=dict(export_factor=.85),
                    strongBid=dict(export_factor=1.15),supplyShock=dict(raw_factor=1.2))
                if x['sector'] in spec:
                    modes['observed'] = dict(load=spec[x['sector']])
                for name,options in modes.items():
                    alt = m.estimate(key,source,**options)
                    sensitivity.append(dict(profile=m.id,recipe=key,source=source,mode=name,
                        profit1000=alt['profit1000'],units1000=alt['capacity1000'],cost=alt['unitCost'],
                        gain=alt['profit1000']-base['profit1000']))
        prices.extend(m.corridor())
        grid.extend(m.search())
    for r in rows:
        for alt in rows:
            if (r['profile'],r['product'],r['source'])!=(alt['profile'],alt['product'],alt['source']):
                continue
            if (alt['level']<=r['level'] and alt['unitCost']<=r['unitCost'] and alt['capital']<=r['capital']
                and alt['capacity1000']>=r['capacity1000'] and alt['profit1000']>r['profit1000']):
                dominance.append(dict(profile=r['profile'],source=r['source'],recipe=r['recipe'],better=alt['recipe']))
    compact = []
    for model in dict.fromkeys(r['profile'] for r in rows):
        for mode in sorted(set(r['mode'] for r in sensitivity)):
            by_mode = [r for r in sensitivity if r['profile']==model and r['mode']==mode]
            for source in SOURCES:
                group = [r for r in by_mode if r['source']==source]
                if group:
                    compact.append(dict(profile=model,mode=mode,source=source,count=len(group),
                        losses=sum(r['profit1000']<=0 for r in group),
                        meanDelta=sum(r['gain'] for r in group)/len(group),
                        improved=sum(r['gain']>1e-6 for r in group)))
    for name,records in [('effects',compact),('recipes',rows),('sensitivity',sensitivity),('prices',prices),('search',grid),('dominated',dominance)]:
        table(args.out/(name+'.csv'),records)
    summary = ['# Смета по группам снабжения','','Прибыль по нейтральной внешней цене до оплаты времени собственника. Денежные поля CSV в сотых монеты.','',
               '| Экономика | Снабжение | Рецептов | Неположительная маржа |','|---|---|---:|---:|']
    for profile in dict.fromkeys(r['profile'] for r in rows):
        for source in SOURCES:
            group = [r for r in rows if r['profile']==profile and r['source']==source]
            summary.append(f"| {profile} | {source} | {len(group)} | {sum(r['operating']<=0 for r in group)} |")
    (args.out/'SUMMARY.md').write_text('\n'.join(summary)+'\n',encoding='utf-8')
    print(len(rows),'смет,',len(sensitivity),'возмущений,',len(prices),'котировок')


if __name__=='__main__':
    main()

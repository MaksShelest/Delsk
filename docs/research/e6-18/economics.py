"""E6.18. Статический баланс по разрешённому сценарию 1.21 и фактам N42."""
import argparse
import csv
import json
from collections import Counter
from math import ceil
from pathlib import Path

HERE = Path(__file__).resolve().parent
OLD = HERE.parent / 'e6-16/data'
PARTS = ('plank', 'steel', 'lubricant', 'spare')
POPS = (200, 220, 300, 440)


def history(name, start=None):
    with (OLD / f'{name}.csv').open(encoding='utf-8-sig', newline='') as stream:
        return [r for r in csv.DictReader(stream)
                if r.get('world', 'N42') == 'N42' and (start is None or int(r['start']) == start)]


def table(folder, name, rows):
    rows = list(rows)
    with (folder / f'{name}.csv').open('w', encoding='utf-8', newline='') as stream:
        out = csv.DictWriter(stream, fieldnames=list(rows[0]), lineterminator='\n')
        out.writeheader()
        for row in rows:
            out.writerow({k: round(v, 4) if isinstance(v, float) else v for k, v in row.items()})


def quantities(costs):
    return {i['itemId']: i['quantity'] for i in costs}


def value(goods, price):
    return sum(price[k] * q for k, q in goods.items())


class Balance:
    def __init__(self, path):
        s = self.scenario = json.loads(path.read_bytes())
        assert s['economyProfileId'] == 'real-economy-v1-21' and s['layout']['sourceId'] == 'long_tract_v3'
        assert s['population'] == 220 and len(s['participants']) == 11 and s['seed'] == 42
        e = self.rules = s['economy']
        self.workshop = e['workshops']
        assert self.workshop['industrialPace'] == 4 and e['movement'].get('movementPercent', 100) == 100
        self.industry = e['industry']
        self.city = self.industry['city']
        self.policy = self.city['policy']
        self.market = self.policy['exchange']
        self.supply = self.industry['supply']
        self.den = 200 * self.supply['serviceTicks']
        self.price = {x['id']: x['basePriceMinor']/100 for x in s['items']}
        self.volume = {x['id']: x['unitVolume'] for x in s['items']}
        self.content = e['productionContent']
        self.imports = {x['itemId']: x['unitPriceMinor']/100 for x in self.content['imports']}
        self.sectors = {p['recipeId']: sector['id'] for sector in e['development']['industries']
                        for p in sector['products']}
        self.versions = {x['recipeId']: x for x in self.content['versions']}
        self.recipes = {x['id']: x for x in s['recipes']}
        self.plants = {x['id']: x['levels'] for x in s['buildingTypes']}
        self.sites = history('facilities')
        self.count = Counter(row['sector'] for row in self.sites)
        self.service = Counter()
        for row in history('service', 60000):
            for item in ('lubricant', 'spare'):
                self.service[item] += (int(row['vehicle'+item.title()])+int(row['machine'+item.title()]))/10
        assert len(self.sites) == 23 and sum(int(row['work']) for row in self.sites) == 213326
        self.exports = Counter({x['item']: (int(x['export'])+int(x['tech']))/10
                                for x in history('products', 60000)})
        assert self.exports['drive'] == 2.3 and self.exports['prochip'] == 2.5
        assert len(self.recipes) == 110 and self.imports.keys() == self.price.keys()

    def cycle(self, key, level):
        # WorkshopRules.BatchTicks. Проценты зашиты в Core, режим P4 проверен при чтении.
        return max(1, (self.recipes[key]['fullStaffTicks'] * (0, 100, 74, 55, 43, 33)[level] + 50)//100)

    def needs(self, n):
        regular = Counter({g['item']: n*g['unitsPerHundred']/100 * 1000 /
                           (g['interval']*self.rules['cityDemand']['periodTicks'])
                           for g in self.city['consumer']['basket']})
        relative = n/self.policy['referencePopulation']
        durable = Counter({g['item']: relative*g['quantity'] * 1000/self.policy['durablePeriod']
                           for g in self.policy['durables']})
        public = Counter()
        book = self.policy['institutions']
        for g in book['basket']:
            public[g['item']] += relative*g['quantity']/g['every']*1000/book['period']
        return regular, durable, public

    def scaled(self, amount, n, owners=11):
        x = self.market
        ref = self.policy['referencePopulation']
        weight = x['populationWeight']
        return amount*(weight*n*x['referenceOwners'] + (100-weight)*owners*ref)//(100*ref*x['referenceOwners'])

    def money(self):
        # Приведены только начисляемые зарплаты. Подряд, стройка и самозанятость не создаются.
        jobtypes = ('remote', 'office', 'utility', 'social')
        paid = -sum(float(t['coins']) for t in history('ledger', 60000)
                    if t['reason'] in ('Wages', 'LogisticsWages'))
        per_person = paid / 10 / float(history('periods', 60000)[0]['meanPopulation'])
        book = self.policy['institutions']
        for n in POPS:
            regular, durable, public = self.needs(n)
            jobs = [(n*self.industry[k+'Percent']+50)//100 for k in jobtypes]
            salary = [num*self.industry[k+'Rate']*self.workshop['wagePercent']/1000
                      for k, num in zip(jobtypes, jobs)]
            gross = sum(salary)+per_person*n
            income = gross*(1-self.city['incomeTax']/100)
            public_cost = sum(g['quantity']/g['every']*self.price[g['item']] * n/self.policy['referencePopulation']
                              * (1-(book['technicalShare'] if g['buyer']=='Utilities' else book['socialShare'])/100)
                              for g in book['basket'])
            for share in [self.rules['cityDemand']['wagePercent'], 70, 75]:
                limit = self.policy['durableBudgetMinor']/100*n/self.policy['referencePopulation']
                yield dict(pop=n, share=share, remote=jobs[0], civic=sum(jobs[1:]), privateMax=n-sum(jobs),
                           remotePay=salary[0], civicPay=sum(salary[1:]), privateProxy=per_person*n, net=income,
                           regular=regular.total(), regularBase=value(regular,self.price),
                           wallet=income*share/100, walletGap=income*share/100-value(regular,self.price),
                           savedBeforeExpiry=income*(100-share)/100, durable=durable.total(),
                           durableBase=value(durable,self.price), durableLimit=limit,
                           savedMin=income*(100-share)/100-limit,
                           public=public.total(), publicBase=value(public,self.price), treasuryPart=public_cost,
                           regionalGrant=self.supply['living']['regionalMinor']*n/100,
                           exportLimit=self.scaled(self.market['budgetMinor'],n)/100)

    def technical(self, mode):
        # По одному способу производства на товар. Две рецептуры тары и выпечки альтернативны.
        direct, ticks, labor = {}, {}, {}
        for key, spec in self.versions.items():
            if spec['baseRecipe'] in ('glass_box', 'plastic_box', 'bake_cream', 'bake_curd'):
                continue
            r = self.recipes[key]
            product = r['outputItem']
            if product in direct:
                continue
            level = spec['technologyLevel'] if mode=='entry' else int(mode[0])
            version = int(mode[-1]) if mode!='entry' and product not in ('drive','prochip') else 1
            if version != spec['version']:
                continue
            assert spec['technologyLevel'] <= level
            direct[product] = Counter({k: v/r['outputQuantity'] for k, v in quantities(r['inputs']).items()})
            ticks[product] = self.cycle(key, level)/r['outputQuantity']
            labor[product] = ticks[product]*r['requiredStaff']
            for j, part in enumerate(PARTS):
                direct[product][part] += 199*ticks[product]*max(0,level-j)/self.den
        assert len(direct) == len({x['outputItem'] for x in self.recipes.values()})
        return direct, ticks, labor

    @staticmethod
    def solve(direct, demand):
        # Сходящийся баланс полной потребности, включая обслуживание самих поставщиков.
        total = demand.copy()
        for _ in range(100):
            following = demand.copy()
            for item, inputs in direct.items():
                for part, amount in inputs.items():
                    following[part] += total[item]*amount
            if max(abs(following[k]-total[k]) for k in following) < 1e-10:
                return following
            total = following
        raise ArithmeticError('Не сошёлся баланс промежуточного потребления')

    def flow(self, mode, n, scenario):
        direct, times, work = self.technical(mode)
        regular, durable, public = self.needs(n)
        final = regular+durable+public+self.service
        # Постоянная часть износа на 23 корпуса. При минимальных уровнях берём
        # фактическую структуру N42 только для этой небольшой постоянной части.
        for plant in self.sites:
            level = int(plant['level']) if mode=='entry' else int(mode[0])
            for j, part in enumerate(PARTS):
                final[part] += 1000*max(0,level-j)/self.den
        external = Counter()
        if scenario=='quotas':
            # Смягчаем сразу два ограничения: общий бюджет и совместимость окон приёма.
            external.update({r['item']: self.scaled(r['limit'],n) for r in self.market['lines']})
            for g in self.market['parts']:
                external[g['item']] += g['quantity']+1
        elif scenario=='tail':
            assert n == 440
            external = self.exports.copy()
        else:
            assert scenario=='internal'
        total = self.solve(direct,final+external)
        ticks, crew = Counter(), Counter()
        for item, t in times.items():
            sector = self.sectors[next(k for k, r in self.recipes.items() if r['outputItem']==item
                                       and self.versions[k]['baseRecipe'] not in ('glass_box','plastic_box'))]
            ticks[sector] += total[item]*t
            crew[sector] += total[item]*work[item]
        return total, ticks, crew

    def capacity(self):
        for mode in ('entry', '4v1', '4v2', '5v3'):
            for n in POPS:
                for scenario in (['internal','quotas','tail'] if n==440 else ['internal','quotas']):
                    total, ticks, crew = self.flow(mode, n, scenario)
                    yield dict(mode=mode, pop=n, scenario=scenario, work=ticks.total(), crew=crew.total()/1000,
                               volume=value(total,self.volume), lines40=ticks.total()/400, lines60=ticks.total()/600,
                               load23=ticks.total()/230, **{k:ticks[k] for k in sorted(self.count)})

    def pressures(self):
        regular, durable, public = self.needs(440)
        modes = {m:self.flow(m,440,'tail')[0] for m in ('entry','4v1','4v2','5v3')}
        replenishment, launch = Counter(), Counter()
        for node in self.scenario['resourceNodes']:
            spec = node['rules']
            replenishment[node['itemId']] += spec['regenerationQuantity']*1000/spec['regenerationTicks']
            launch[node['itemId']] += spec['capacity']
        trade = self.content['trade']
        share = 1-trade['shortagePeriods']/trade['cyclePeriods']
        for g in self.content['imports']:
            item = g['itemId']
            yield dict(item=item, base=self.price[item], port=self.imports[item], size=self.volume[item],
                       regular=regular[item], durable=durable[item], public=public[item], export=self.exports[item],
                       stock=launch[item], regen=replenishment[item],
                       openImport=g['package']*1000/g['refreshTicks']*share,
                       **{k:v[item] for k,v in modes.items()})

    def margins(self):
        w = self.workshop
        places = self.rules['industrialParcels']['researchCellMinor'] * 6/100
        cart = self.rules['enterpriseSupply']['cartCapacity']
        porter = self.scenario['logistics']
        tariff = porter['wageMinor'] * self.workshop['wagePercent']/10000
        assert porter['minimumCrew']==1
        pressure = self.flow('4v2',440,'tail')[0]

        def cost(step):
            return step['priceMinor']/100 + value(quantities(step['materials']), self.imports)
        for key, r in self.recipes.items():
            version = self.versions[key]
            sector = self.sectors[key]
            observed = [a for a in self.sites if a['sector']==sector]
            load = sum(int(a['work']) for a in observed)/sum(int(a['line']) for a in observed)
            goods = quantities(r['inputs'])
            item, q = r['outputItem'], r['outputQuantity']
            for level in range(version['technologyLevel'],6):
                steps = self.plants[sector][:level]
                stage = steps[-1]
                assert key in [stage['recipeId'], *stage['additionalRecipeIds']]
                tooling = [g for g in self.content['modernizations'] if g['version']<=version['version']]
                capital = places + sum(map(cost,steps)) + sum(map(cost,tooling))
                delay = sum(z['constructionTicks'] for z in steps) + sum(z['ticks'] for z in tooling)
                wage = ((stage['wageMinor']*10000+w['cyclePercent']//2)//w['cyclePercent'])*w['wagePercent']/1_000_000
                t = self.cycle(key,level)
                labor = t*wage*r['requiredStaff']
                power = r['energyPerBatchMinor']/100
                service = {part:max(0,level-k) for k,part in enumerate(PARTS)}
                wear = value(service,self.imports)/self.den
                materials = value(goods,self.imports)
                variable = materials+labor+power+199*t*wear
                gross = q*self.price[item]*(1-self.city['enterpriseTax']/100)
                def margin(use):
                    return ((gross-variable)*use*1000/t - 1000*wear)*.06
                def shipment(capacity, speed, staff):
                    # Для портера и владельца одно плечо 15 клеток по дороге без препятствий.
                    # Полная загрузка однородным товаром. Доли рейсов усредняются на длинном окне.
                    movement = self.rules['movement']
                    quantum = 596700
                    rate = self.rules['handling']['workerVolumePerTick' if staff else 'personalVolumePerTick']
                    edge = ceil(movement['speedDivisor']*quantum*100 /
                                (movement['speedMultiplier']*movement['nominalSpeeds']['runningRoad']*speed))
                    distance = ceil(15*edge/quantum)
                    hours = 0
                    for lot, weight in ((goods,1), ({item:q},1), (service,199*t/self.den)):
                        for k, n in lot.items():
                            if not n:
                                continue
                            batch = capacity // self.volume[k]
                            if batch==0:
                                return None
                            hours += 2*(distance+ceil(batch*self.volume[k]/rate))*n*weight/batch
                    return hours
                owner = shipment(cart, 100, False)
                paid = shipment(porter['cargoCapacity'],100,True)
                # Одна линия делит с конкурентами весь выпуск товара, включая
                # промежуточный. Это сценарий спроса, а не наблюдавшиеся сделки.
                share = pressure[item]/self.count[sector]
                sale = min(share,500*q/t)
                use = sale*t/q/1000
                minutes = margin(use)
                hauled = minutes - sale/q*paid*tariff*.06 if paid is not None else None
                row = dict(key=key, sector=sector, level=level, ticks=t, crew=r['requiredStaff'], units=q,
                           inVol=value(goods,self.volume), outVol=q*self.volume[item], storage=stage['inputCapacity'],
                           material=materials, wages=labor, power=power, upkeep=199*t*wear,
                           unitPort=variable/q, unitBase=(variable-materials+value(goods,self.price))/q,
                           price=self.price[item], observedPct=100*load, netObserved=margin(load),
                           net50=margin(.5), net60=margin(.6), units50=500*q/t,
                           ownerTicksPerLot=owner, grossPerOwnerTick=(gross-variable)/owner,
                           ownerFast=shipment(cart,120,False), porterTicks=paid, share=share, netLimited=minutes,
                           netPorter=hauled, paybackLimited=delay+capital*60/hauled if hauled and hauled>0 else None,
                           capital=capital, startup=delay,
                           payback50=delay+capital*60/margin(.5) if margin(.5)>0 else None)
                yield row


    def changes(self):
        # Меняем одно условие за раз. Все эффекты ниже условны при заданных ценах и доле.
        candidates = ('bake_bread','bake_bread_v3','mill_flour','make_cheese','smelt_steel',
                      'assemble_furniture','make_electronics','assemble_conveyor','assemble_drive','make_prochip')
        for r in self.margins():
            key, level = r['key'], r['level']
            if key not in candidates or self.versions[key]['technologyLevel']!=level:
                continue
            for case in ('control','slow','fast','doubleLot','leanerCrew','halfService','baseInputs',
                         'higherDemand','largerYield','slowAndLocal','smallerInputs'):
                slow = case in ('slow','slowAndLocal')
                lot = 2 if case=='doubleLot' else 1
                t = ceil(r['ticks'] * (1.5 if slow else .75 if case=='fast' else lot))
                q = 2*r['units'] if case=='largerYield' else lot*r['units']
                crew = max(1,r['crew']-int(case=='leanerCrew'))
                wages = r['wages']*crew*t/(r['crew']*r['ticks'])
                wear = r['upkeep']*t/r['ticks']*(.5 if case=='halfService' else 1)
                price = r['price'] * (1-self.city['enterpriseTax']/100)
                goods = quantities(self.recipes[key]['inputs'])
                port = self.price if case in ('baseInputs','slowAndLocal') else self.imports
                materials = value(goods,port)*lot*(.8 if case=='smallerInputs' else 1)
                variable = materials + wages + wear + lot*r['power']
                demand = r['share']*(1.25 if case=='higherDemand' else 1)
                sold = min(demand,500*q/t)
                idle = wear*1000/(199*t)
                net = ((price*q-variable)*sold/q-idle)*.06
                yield dict(key=key,level=level,case=case,ticks=t,units=q,crew=crew,wages=wages,
                           materials=materials,wear=wear,cost=variable/q,demand=demand,sold=sold,
                           loadPct=sold*t/q/10,net=net,payback=r['startup']+r['capital']*60/net if net>0 else None)


def cash(folder):
    # Никаких сумм по событиям. Экспорт и входящее финансирование заявки различаются.
    summary = json.loads((folder/'summary.json').read_bytes())
    assert summary['tick']==10000 and summary['stateHash']=='7d5496ce38cef31ad91b0e131fe9c7b2e0eab5e4dfa42f16188a5aa800ef7962'
    accounts = summary['accounts']
    kinds = {r['id']['value']: r['kind'] for r in accounts}
    kinds[0] = 'external'
    total = Counter()
    with (folder/'ledger.jsonl').open(encoding='utf-8-sig') as source:
        for line in source:
            entry = json.loads(line)
            sender = kinds[entry['debitAccount']['value']]
            receiver = kinds[entry['creditAccount']['value']]
            total[sender, receiver, entry['reason'].split(':')[0]] += entry['amountMinor']
    paid_in = sum(v for (d,c,_),v in total.items() if d=='external')
    paid_out = sum(v for (d,c,_),v in total.items() if c=='external')
    assert summary['externalMoneyInMinor']==paid_in and summary['externalMoneyOutMinor']==paid_out
    assert summary['initialMoneyMinor']+paid_in-paid_out==sum(a['balanceMinor'] for a in accounts)
    for (sender, receiver, reason), v in sorted(total.items()):
        yield dict(sender=sender, receiver=receiver, reason=reason, coins=v/100)


def households(folder):
    diag = json.loads((folder/'economy-diagnostics.json').read_bytes())
    for item in diag['community']:
        if item['tick']%1000:
            continue
        row=item['city']
        data=row['data']
        facts=data['facts']
        assert row['error']==0 and row['residents']==sum(data['jobs'])+row['privateJobs']+row['unemployed']
        yield dict(tick=item['tick'],population=row['residents'],external=data['jobs'][0],civic=sum(data['jobs'][1:]),
                   private=row['privateJobs'],unemployed=row['unemployed'],income=row['income']/100,
                   regularPaid=row['paid']/100, savings=data['living']['savings']/100,durablePaid=facts['durablePaid']/100,
                   localDurables=facts['durableLocal'],treasury=row['treasury']/100,score=sum(facts['scores'])//len(facts['scores']),
                   growth=facts['rate'])


def sourcing():
    # Границы последнего источника, не происхождения перепродаваемого сырья.
    # Конечные продажи и остаток могут принадлежать любой части входящего потока.
    audits={r['item']:r for r in history('maintenance')}
    for item in ('steel','flour','spare','plank','coke'):
        rows=[r for r in history('flows') if r['item']==item]
        grant=int(audits.get(item,{}).get('province',0))
        channels=('made','bought','imports')
        lo,hi,volume=Counter(),Counter(),Counter()
        total=grant
        for r in rows:
            left=sum(int(r[k]) for k in ('held','sold','capital','resident','city','kit','province'))
            absorb=sum(int(r[k]) for k in channels)-left
            assert absorb>=int(r['input'])+int(r['service'])
            total+=absorb
            for key in channels:
                n=int(r[key])
                volume[key]+=n
                lo[key]+=max(0,n-left)
                hi[key]+=min(absorb,n)
        if item in audits:
            assert total==sum(int(audits[item][k]) for k in ('remainingUse','service','construction','other'))
        for key in channels:
            yield dict(item=item,absorbed=total,grant=grant,source=key,received=volume[key],
                       low=lo[key],high=min(volume[key],total,hi[key]+grant))


def wholesale():
    with (HERE.parent/'e6-17/data/wholesale-orders.csv').open(encoding='utf-8-sig', newline='') as f:
        return list(csv.DictReader(f))


def contracts():
    orders=wholesale()
    for public in (False,True):
        group=[o for o in orders if (o['buyer']=='0')==public]
        for test,subset in [('all',group),('minimum1',[o for o in group if int(o['minimum'])==1]),
                            ('minimum2+',[o for o in group if int(o['minimum'])>1]),
                            ('limitAboveFree',[o for o in group if int(o['limit'])>int(o['sellerFree'])])]:
            yield dict(channel='open' if public else 'addressed',filter=test,orders=len(subset),
                       duration240=sum(int(o['duration'])==240 for o in subset),
                       accepted=None if public else sum(bool(o['accepted']) for o in subset),
                       anyPayment=sum(int(o['payments'])>0 for o in subset),
                       expired=sum(o['status']=='Expired' for o in subset),
                       completed=sum(o['status']=='Completed' for o in subset),
                       payments=sum(int(o['payments']) for o in subset),
                       paidUnits=sum(int(o['paidUnits']) for o in subset),
                       coins=sum(int(o['paidMinor']) for o in subset)/100)


def exchange():
    # Окно публикации лишь верхняя граница времени доступа к открытому опту.
    # Сделки в магазине и доступные остатки ежетиково здесь неизвестны.
    orders=wholesale()
    with (HERE.parent/'e6-17/data/late-market.csv').open(encoding='utf-8-sig', newline='') as f:
        for r in csv.DictReader(f):
            item,start=r['item'],int(r['start'])
            if item not in ('steel','flour','spare','plank','coke'):
                continue
            opened=set()
            counts=Counter()
            for o in orders:
                if o['item']!=item:
                    continue
                first,last=int(o['start']),int(o['closed'] or o['deadline'])
                if start<=first<start+10000:
                    counts['open' if o['buyer']=='0' else 'addressed']+=1
                if o['buyer']=='0':
                    opened.update(range(max(start,first),min(start+10000,last)))
            local=int(r['b2bMinor'])/int(r['units'])/100
            imported=int(r['imported'])
            cost=int(r['importMinor'])/100
            yield dict(item=item,start=start,produced=r['produced'],traded=r['units'],imported=imported,
                       b2b=int(r['b2bMinor'])/100,public=counts['open'],addressed=counts['addressed'],
                       offeredTicks=len(opened),localUnit=local,importUnit=cost/imported,
                       hypotheticalSaving=cost-imported*local)


def attribution():
    with (HERE.parent/'e6-17/data/late-market.csv').open(encoding='utf-8-sig', newline='') as f:
        markets = {(r['item'], int(r['start'])): r for r in csv.DictReader(f)}
    for item in ('steel','flour','spare','plank','coke'):
        for start in (50000,60000):
            for side in ('seller','buyer'):
                units, money = Counter(), Counter()
                for r in history('b2b-by-pair',start):
                    if r['item']==item:
                        units[r[side]] += int(r['units'])
                        money[r[side]] += int(r['minor'])
                market = markets[item,start]
                assert units.total()==int(market['units']) and money.total()==int(market['b2bMinor'])
                for actor in sorted(units,key=int):
                    yield dict(item=item,start=start,side=side,actor=actor,units=units[actor],coins=money[actor]/100)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('scenario',type=Path,help='run/scenario.json контроля V18 + 1.21, 11 участников, seed 42, t10000 с полным каталогом run')
    parser.add_argument('--out',type=Path,default=HERE/'model')
    args = parser.parse_args()
    model = Balance(args.scenario)
    args.out.mkdir(exist_ok=True,parents=True)
    for name,rows in [('budgets',model.money()),('capacity',model.capacity()),('pressure',model.pressures()),
                      ('margins',model.margins()),('changes',model.changes()),('attribution',attribution()),
                      ('cash',cash(args.scenario.parent)),('households',households(args.scenario.parent)),
                      ('sourcing',sourcing()),('contracts',contracts()),('exchange',exchange())]:
        table(args.out,name,rows)


if __name__ == '__main__':
    main()

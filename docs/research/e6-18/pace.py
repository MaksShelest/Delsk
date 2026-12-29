"""E6.18.1. Чувствительность спроса, смет и срока открытия технологий."""
from argparse import ArgumentParser
from collections import Counter
from copy import deepcopy
from math import ceil
from pathlib import Path
import csv
import json

from economics import Balance, HERE, PARTS, table, value


# Сначала меняется расписание базовых рецептов. Производные версии
# и ускорение от корпуса затем округляются независимо, как в WorkshopRules.
SCHEDULE = {
    100: 'draw_wire roll_beams roll_sheet assemble_conveyor make_electronics',
    175: 'make_coke make_lubricant make_bitumen make_plastic plastic_box',
    200: ('crush_stone make_glass mix_concrete mix_asphalt mill_flour make_sugar '
          'bake_bread bake_milk bake_curd bake_cream make_spare'),
    250: 'make_cheese make_curd make_cream make_chip make_board',
    300: 'assemble_drive make_prochip',
}
FACTORS = {key: p for p, names in SCHEDULE.items() for key in names.split()}
FACTORS.update(dict.fromkeys(('saw_planks smelt_steel smelt_copper make_aluminum assemble_motor '
                              'make_controller assemble_furniture assemble_windows make_box glass_box').split(), 150))
GROUPS = ('bread', 'milk cheese curd cream', 'pastry', 'furniture box', '',
          'plank wood cement glass window', 'electronics spare')
PROGRAMS = {
    'woodworking':'saw_planks', 'metallurgy':'smelt_steel', 'food':'bake_bread',
    'materials':'crush_stone', 'dairy':'make_cheese', 'chemical':'make_coke',
    'machinery':'assemble_motor assemble_conveyor', 'electronics':'make_chip make_board',
}


def models(base):
    assert set(FACTORS) == {s['baseRecipe'] for s in base.versions.values()}
    for code in ('21', '125', '150', '175', '200', '250', '300',
                 '23-even', '23', '23-shift', '23-noServiceChange', '23-light'):
        m = deepcopy(base)
        m.den = 200 * {'23-even':650, '23':750, '23-shift':750, '23-light':625}.get(code,500)
        for key, spec in m.versions.items():
            r, source = m.recipes[key], spec['baseRecipe']
            if code.startswith('23'):
                pct = FACTORS[source]
                if code in ('23-even','23-light') and pct!=100:
                    pct = 150 if code=='23-even' else 125
            else:
                pct = 100 if code=='21' else int(code)
            ticks = (base.recipes[source]['fullStaffTicks']*pct+50)//100
            r['fullStaffTicks'] = (ticks*(0,100,450,245)[spec['version']]+50)//100
            if code in ('23-shift','23-light') and r['requiredStaff']>2:
                staff = 80 if code=='23-shift' else 85
                r['requiredStaff'] = max(2,(r['requiredStaff']*staff+50)//100)
                if code=='23-shift':
                    r['minimumStaff'] = (r['requiredStaff']+4)//5
        yield code,m


def check_export(model, path, share=None):
    s = json.loads(path.read_bytes())
    if 'recipes' not in s:
        world=s['economy']['world']
        s=dict(economy=world['rules'],recipes=world['recipes'])
    if share is not None:
        assert s['economy']['cityDemand']['wagePercent']==share, path
    assert model.den == 200*s['economy']['industry']['supply']['serviceTicks']
    for k in ('industrialPace','cyclePercent','wagePercent','serviceMinorPerFullTick'):
        assert model.workshop[k]==s['economy']['workshops'][k]
    assert len(model.recipes)==len(s['recipes'])
    for r in s['recipes']:
        assert model.recipes[r['id']]==r, (path, r['id'], model.recipes[r['id']],r)


def matrix(m, mode, n, market):
    quantities, ticks, labor = m.flow(mode,n,market)
    # Отраслевые доли считаются до ограничений мощности. Сверх 100%
    # объём не может быть выпущен при этом числе цехов.
    starts = Counter()
    _,times,_ = m.technical(mode)
    for item,t in times.items():
        level = int(mode[0]) if mode!='entry' else min(
            v['technologyLevel'] for k,v in m.versions.items() if m.recipes[k]['outputItem']==item)
        for j,part in enumerate(PARTS):
            starts[part] += quantities[item]*199*t*max(0,level-j)/m.den
    overflow = sum(max(0,t-m.count[k]*1000) for k,t in ticks.items())
    return dict(stage=mode,people=n,market=market,requested=ticks.total(),load=ticks.total()/230,
                overflow=overflow,workers=labor.total()/1000,weight=value(quantities,m.volume),
                serviceCost=value(starts,m.imports),**{k+'Use': starts[k] for k in PARTS},
                **{k:ticks[k]/10/m.count[k] for k in sorted(m.count)})


def partial(ticks, staff, present):
    share = 100*present
    if share<=20*staff:
        work = max(1, share//(2*staff))
    elif share<=40*staff:
        work = share//staff-10
    elif share<=80*staff:
        work = 5*share//(4*staff)-20
    else:
        work = min(100, share//staff)
    return ceil(ticks*100/work)


def grade(m, row):
    t, q = row['ticks'],row['units']
    spec = m.versions[row['key']]
    r = m.recipes[row['key']]
    minimum = r['minimumStaff']
    weak = partial(t,row['crew'],minimum)
    # Испытание одинакового спроса для всех скоростей. Единственный
    # ограничитель предложения в этой колонке — 70% времени на выпуск.
    price = row['price']*(1-m.city['enterpriseTax']/100)
    midnight = row['upkeep']*1000/(199*t)
    transport = row['ownerTicksPerLot']*10/60 if row['porterTicks'] is None else (
        row['porterTicks']*m.scenario['logistics']['wageMinor']*m.workshop['wagePercent']/10000)
    cap = 700*q/t
    def net(volume):
        return ((price-row['unitPort']-transport/q)*volume-midnight)*.06
    return dict(product=r['outputItem'],key=spec['baseRecipe'],sector=row['sector'],
                level=row['level'],version=spec['version'],ticks=t,crew=row['crew'],minimum=minimum,weakTicks=weak,
                weakLabor=row['wages']*weak*minimum/(t*row['crew']),
                weakUnit=(row['material']+row['power']+row['upkeep']*weak/t+
                          row['wages']*weak*minimum/(t*row['crew']))/q,
                units=q,wages=row['wages'],energy=row['power'],parts=row['upkeep'],materials=row['material'],
                required=row['unitPort']*q,unit=row['unitPort'],unitBase=row['unitBase'],netPrice=price,
                hand=row['ownerTicksPerLot']/q,freight=transport/q,manual=row['porterTicks'] is None,
                share=row['share'],unitCapacity=cap,busy=net(cap),shared=net(min(row['share'],cap)),
                cost=row['capital'],start=row['startup'])


def upgrades(rows):
    # Сравнение той же продукции на соседнем уровне, отдельно — покупка
    # оснастки без расширения корпуса. Общий выбор рецепта остаётся у NPC.
    grid = {(r['key'],r['version'],r['level']):r for r in rows}
    for (key,v,level),b in grid.items():
        for what,old in [('level',(key,v,level-1)), ('version',(key,v-1,level))]:
            if old not in grid:
                continue
            a = grid[old]
            cost,wait = b['cost']-a['cost'],b['start']-a['start']
            assert cost>0 and wait>0
            pairs={}
            for market in ('busy','shared'):
                outside = max(0,a[market])
                delta = b[market]-outside
                payback = wait+(cost*60+outside*wait)/delta if delta>0 else None
                pairs[market+'Gain']=delta
                pairs[market+'Return']=payback
            yield dict(sector=b['sector'],recipe=key,type=what,level=level,version=v,
                       cost=cost,wait=wait,capacityPct=100*(b['unitCapacity']/a['unitCapacity']-1),
                       unitGain=a['unit']-b['unit'],ownerSaved=a['hand']-b['hand'],**pairs)


def experience(m, code):
    rules = m.rules['development']
    for industry in rules['industries']:
        sector = industry['id']
        programs = PROGRAMS[sector].split()
        # Отдельный предприниматель, весь опыт и практика с нуля.
        # Никаких очков за перекупленное, любой проданный выпуск оплачен.
        for paid in (0,50,100):
            elapsed=0
            xp=practice=units=sold=0
            for index,threshold in enumerate(rules['expansionXp']):
                level = index+1
                key = programs[min(index,len(programs)-1)]
                plan = next(p for p in industry['products'] if p['recipeId']==key)
                limit = rules['practiceLimit']
                if gate:=industry.get('practiceThroughLevel'):
                    step=min(gate,plan['technologyLevel']+1)
                    limit=max(limit,rules['expansionXp'][step-2])
                credit=plan['xpPerUnit']
                t=m.cycle(key,level)
                setup=m.plants[sector][index+1]['constructionTicks']
                before=elapsed
                prior=units
                while xp<threshold and (paid or practice<limit):
                    q=plan['quantity']
                    units+=q
                    dt=min(limit-practice,q*credit)
                    practice+=dt
                    sales=(units-prior)*paid//100-(units-prior-q)*paid//100
                    xp+=dt+sales*credit*rules['paidFactor']
                    sold+=sales
                    elapsed+=t
                ok=xp>=threshold
                yield dict(code=code,sector=sector,paid=paid,level=level+1,key=key,threshold=threshold,
                           xp=xp,practice=practice,units=units,sold=sold,work=elapsed-before,
                           install=setup,ready=elapsed+setup if ok else None)
                if not ok:
                    break
                elapsed+=setup


def wallets(base):
    # Минимальное резервирование 110% очередного окна крупных покупок.
    # Гибкая доля ограничена 65–80% и текущей ценой регулярной корзины.
    with (HERE/'data/consumers.csv').open(encoding='utf-8-sig',newline='') as f:
        control=[o for o in csv.DictReader(f) if o['world']=='control' and int(o['end'])==10000]
    door={k:ceil(round(p*100)*(100+base.industry['logisticsPercent'])/100)/100 for k,p in base.imports.items()}
    cost={}
    for o in control:
        u=int(o['localUnits'])+int(o['importUnits'])
        cost[o['item']]=(int(o['localMinor'])+int(o['importMinor']))/u/100 if u else door[o['item']]
    assert len(cost)==15
    for b in base.money():
        n=b['pop']
        if b['share']!=65 or n not in (220,440):
            continue
        need=base.needs(n)[0]
        for salary in (80,100,120):
            net=b['net']+b['privateProxy']*(salary/100-1)*(1-base.city['incomeTax']/100)
            for basket,prices in [('base',base.price),('control',cost),('door',door)]:
                bill=value(need,prices)
                reserve=b['durableLimit']*1.1
                for rule in (65,70,75,'buffer'):
                    share=rule if rule!='buffer' else max(65,min(80,100*bill/net,100*(1-reserve/net)))
                    wallet=net*share/100
                    yield dict(pop=n,privatePct=salary,prices=basket,rule=rule,share=share,net=net,
                               bill=bill,liquid=wallet,short=wallet-bill,
                               saved=net-wallet-b['durableLimit'],maxDurable=b['durableLimit'],
                               **{f'gap{i}':wallet*base.policy['shares'][i]/100-
                                  sum(need[k]*prices[k] for k in group.split())
                                  for i,group in enumerate(GROUPS) if group})


def study(base,exports):
    summary,pressure,tiers,changes,practice=[],[],[],[],[]
    benchmark=base.flow('4v2',440,'tail')[0]
    for code,m in models(base):
        variants={'23-light':{'23-light':65, '23-city':70},
                  '23-shift':{'23-shift':65, '23-consumption':70}}
        for label,share in variants.get(code,{code:None}).items():
            if label in exports:
                check_export(m,exports.pop(label),share)
        for mode in ('entry','4v1','4v2','5v3'):
            for n,scope in [(220,'internal'),(440,'internal'),(440,'tail')]:
                pressure.append(dict(code=code,**matrix(m,mode,n,scope)))
        detail=list(m.margins())
        assert len(detail)==254
        for row in detail:
            product=m.recipes[row['key']]['outputItem']
            row['share']=benchmark[product]/m.count[row['sector']]
        cases=[grade(m,r) for r in detail]
        deltas=list(upgrades(cases))
        for typ in ('level','version'):
            subset=[r for r in deltas if r['type']==typ]
            summary.append(dict(code=code,type=typ,reviews=len(subset),service=m.den//200,
                           losses=sum(r['net50']<=0 for r in detail),
                           lossesBase=sum(r['unitBase']>=r['netPrice'] for r in cases),
                           weakLosses=sum(r['weakUnit']>=r['netPrice'] for r in cases),
                           **{name+'24k':sum(0<(r[name+'Return'] or 0)<=24000 for r in subset)
                              for name in ('busy','shared')}))
        if code in ('21','23','23-shift','23-light'):
            tiers.extend(dict(code=code,**r) for r in cases)
            changes.extend(dict(code=code,**r) for r in deltas)
            practice.extend(experience(m,code))
    assert not exports, list(exports)
    return dict(pressure=pressure,screen=summary,tiers=tiers,upgrades=changes,
                unlock=practice,wallets=wallets(base))


if __name__=='__main__':
    p=ArgumentParser(description=__doc__)
    p.add_argument('scenario',type=Path)
    p.add_argument('--out',type=Path,default=HERE/'model')
    p.add_argument('--check',nargs=2,action='append',default=[],metavar=('CODE','SCENARIO'))
    args=p.parse_args()
    args.out.mkdir(exist_ok=True,parents=True)
    for name,rows in study(Balance(args.scenario),{k:Path(v) for k,v in args.check}).items():
        table(args.out,'pace-'+name,rows)

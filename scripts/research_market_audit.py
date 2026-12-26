"""Анализ рыночных возможностей по уже зафиксированным событиям и платежам."""
from collections import Counter, defaultdict

from research_chains import Chains
from research_city_report import ident


def ratio(a,b):
    return round(a/b,5) if b else None


class MarketAudit:
    """Один проход журнала. По заявкам сохраняются открытые остатки и суммы по товару."""

    def __init__(self,state):
        self.stalls={str(ident(b['id'])):ident(b['ownerId']) for b in state.get('buildings') or [] if 'id' in b and 'ownerId' in b}
        self.delivery={d['id']:ident(d['buyer']) for d in state.get('deliveryContracts') or []}
        self.seen=set()
        self.pending={}
        self.orders=defaultdict(Counter)
        self.pairs=defaultdict(Counter)
        self.grants=Counter()
        self.batches={}
        self.production=defaultdict(Counter)
        self.paid=defaultdict(Counter)

    def observe(self,e,actor):
        kind=e['type']
        ref=e.get('entityId')
        item=e.get('itemId')
        qty,minor=e.get('quantity',0),e.get('amountMinor',0)
        if kind.startswith('ConsumerOrder'):
            self.order(e,kind,ref,item,qty,minor)
        elif kind=='WorkshopBatchStarted':
            self.batches[ref]=item
        elif kind=='ProductionCompleted':
            recipe=self.batches.pop(ref,None)
            if recipe:
                self.production[actor,recipe].update(batches=1,units=qty)
        elif kind=='BuildingConstructed' and e.get('reasonCode')=='shop':
            self.stalls[str(ref)]=actor
        elif kind=='ProvincialSupplyDelivered':
            self.grants[actor]+=minor
        elif kind=='ImportPurchased':
            self.paid[actor,item].update(units=qty,minor=minor)
        elif kind in ('ShopPurchase','WholesaleSale','DeliveryReceived','PurchaseCollected') and minor>0:
            seller,buyer,channel={
                'WholesaleSale':(actor,int(e['reasonCode']) if kind=='WholesaleSale' else None,'wholesale'),
                'ShopPurchase':(self.stalls.get(str(e.get('reasonCode'))),actor,'shop'),
                'DeliveryReceived':(actor,self.delivery.get(ref),'delivery'),
                'PurchaseCollected':(actor,ident(e.get('actorId')),'pickup')
            }[kind]
            if not seller or not buyer or seller==buyer:
                return
            # У договора несколько платежей за отдельные части поставки.
            new=channel=='shop' or (channel,ref) not in self.seen
            if channel!='shop':
                self.seen.add((channel,ref))
            self.pairs[seller,buyer,item,channel].update(deals=int(new),payments=1,units=qty,minor=minor)
            self.paid[buyer,item].update(units=qty,minor=minor)

    def order(self,e,kind,ref,item,qty,minor):
        c=self.orders[item]
        if kind=='ConsumerOrderOpened':
            self.pending[ref]=dict(start=e['tick'],demand=qty,local=0,imported=0,item=item)
            c.update(opened=1,demand=qty,reserved=minor)
        elif ref in self.pending:
            p=self.pending[ref]
            age=e['tick']-p['start']
            if kind=='ConsumerOrderFunded':
                c.update(funded=1,payable=qty)
            elif kind=='ConsumerOrderFilled':
                p['local']+=qty
                c.update(local=qty,localMinor=minor,localWait=age*qty)
            elif kind=='ConsumerOrderImported':
                p['imported']+=qty
                c.update(imported=qty,importMinor=minor)
            elif kind=='ConsumerOrderClosed':
                if p['local']+p['imported']+qty!=p['demand']:
                    raise ValueError('Остаток заявки не согласуется с исполнением')
                c.update(closed=1,wait=age,fullyLocal=int(p['demand']==p['local']),
                         partialLocal=int(0<p['local']<p['demand']),covered=int(qty==0))
                c[e['reasonCode']]+=qty
                if age and e['reasonCode']!='Filled':
                    c['age'+str(age)]+=1
                del self.pending[ref]

    def order_rows(self,windows):
        for item,c in sorted(self.orders.items()):
            # Значения берём из применённого профиля, включая укороченные окна.
            group=('staples' if item=='bread' else 'fresh' if item in ('milk','cheese','cream','curd','pastry')
                   else 'durable' if item in ('furniture','electronics')
                   else 'building' if item in ('cement','plank','wood','glass','window') else 'household')
            duration=windows.get(group)
            yield dict(item=item,window=duration,opened=c['opened'],demand=c['demand'],funded=c['funded'],
                       payable=c['payable'],reserved=c['reserved'],closed=c['closed'],open=c['opened']-c['closed'],
                       pending=c['demand']-c['local']-c['imported']-c['NoBudget']-c['Price']-c['NoStock'],
                       partialLocal=c['partialLocal'],fullyLocal=c['fullyLocal'],fullyCovered=c['covered'],
                       expired=c['age'+str(duration)],local=c['local'],localMinor=c['localMinor'],
                       imported=c['imported'],importMinor=c['importMinor'],waitTicks=c['wait'],
                       meanWait=ratio(c['wait'],c['closed']),meanLocalWait=ratio(c['localWait'],c['local']),
                       localShare=ratio(c['local'],c['demand']),noMoney=c['NoBudget'],tooDear=c['Price'],noStock=c['NoStock'])

    def links(self,graph,sectors):
        rate=graph.city.get('businessTax',graph.city['enterpriseTax'])
        for (seller,buyer,item,channel),c in sorted(self.pairs.items()):
            terminal=graph.imports.get(item)
            yield dict(seller=seller,buyer=buyer,item=item,channel=channel,source=sectors.get(seller),
                       destination=sectors.get(buyer),**c,
                       vsTerminal=terminal*c['units']-c['minor'] if terminal is not None else None,
                       vsExport=c['minor']-graph.bid(item)*c['units'],taxPercent=rate,
                       nominalRelief=round(c['minor']*(graph.city['enterpriseTax']-rate)/100,2))


def chain_rows(graph,audit,receipts,diag):
    """Факт по участнику и товару. Продажи запаса и выпуск не связываем без учёта партий."""
    best={}
    base={}
    for row in graph.rows():
        if row['channel']!='export':
            continue
        key=row['recipe']
        if row['supply']=='local':
            base[key]=row
        if key not in best or row['full']<best[key]['full']:
            best[key]=row
    actual=defaultdict(Counter)
    for window in diag['industrial']['windows']:
        for plant in window['production'].values():
            actual[plant['actor']].update(cycles=plant.get('costedBatches',0),labor=plant.get('completedLaborMinor',0),
                                          energy=plant.get('completedEnergyMinor',0))
        for key,actor in window['actors'].items():
            actual[int(key)]['logistics']+=actor.get('logisticsMinor',0)
    for (actor,recipe),output in audit.production.items():
        if recipe in best:
            for field in ('payroll','energy'):
                actual[actor][field+'Weight']+=output['batches']*best[recipe][field]
            actual[actor].update(batches=output['batches'],units=output['units'],recipes=1)
    for (_,actor,kind,item),q in receipts.units.items():
        if kind in ('MaintenanceUsed','BoxesUsed'):
            actual[actor]['supplies']+=graph.price.get(item,0)*q
    recipes={r['id']:r for r in graph.world['recipes']}
    sales=defaultdict(Counter)
    for (actor,item,_),c in receipts.sales.items():
        sales[actor,item].update(c)
    for k,row in sorted(best.items()):
        r=recipes[k]
        seen=[(a,v) for (a,recipe),v in audit.production.items() if recipe==k]
        for actor,c in seen or [(None,Counter())]:
            item=row['item']
            n=c['units']
            sold=sales[actor,item]
            price=ratio(sold['minor'],sold['units'])
            # Выборка цен закупки за прогон. Неоприходованную часть оцениваем по базе.
            inputs=0
            for part in r['inputs']:
                q=part['quantity']*c['batches']
                purchase=audit.paid[actor,part['itemId']]
                bought=min(q,purchase['units'])
                inputs+=bought*(ratio(purchase['minor'],purchase['units']) or 0)+(q-bought)*graph.price[part['itemId']]
            a=actual[actor]
            payroll=energy=unit=margin=payback=logistics=None
            if n and a['cycles']==a['batches']:
                # В многопродуктовом цехе веса нормативные, контрольная сумма фактическая.
                def allocate(amount,weight):
                    total=a[weight+'Weight']
                    share=c['batches']*row[weight]/total if total else c['batches']/a['batches']
                    return round(a[amount]*share,3)
                payroll=allocate('labor','payroll')
                energy=allocate('energy','energy')
                logistics=ratio(a['logistics'],a['units'])
                unit=round((inputs+payroll+energy)/n+a['supplies']/a['units']+logistics,3)
                if price is not None:
                    net=0
                    for (seller,good,channel),v in receipts.sales.items():
                        if seller!=actor or good!=item:
                            continue
                        rate=graph.city['enterpriseTax']
                        if channel in ('ShopRevenue','DeliveryReceived','PurchaseCollected'):
                            rate=graph.city.get('businessTax',rate)
                        net+=v['minor']*(100-rate)/100
                    margin=round(net/sold['units']-unit,3)
                    if margin>0:
                        payback=round(row['fixed']*diag['observedTicks']/(margin*min(sold['units'],n)))
            yield dict(recipe=k,industry=row['industry'],actor=actor,item=item,units=n,batches=c['batches'],
                       labor=payroll,energy=energy,allocated=a['recipes']>1,logisticsUnit=logistics,
                       observedUnitEstimate=unit,observedMarginUnit=margin,
                       observedMarginPct=ratio(100*margin,unit) if margin is not None else None,
                       estimatedPaybackTicks=payback,
                       baseUnit=base.get(k,row)['unit'],supply=row['supply'],path=row['path'],fullUnit=row['full'],
                       ownerTimeCost=row['timeCost'],basePrice=row['base'],exportPrice=row['price'],
                       salesMeanForItem=price,observedInputs=round(inputs,2) if n else None,
                       inputUnit=ratio(inputs,n),profitPerBatchModel=row['profit'],marginModelPct=row['fullPct'],
                       fixedModel=row['fixed'],channel='export',constraint='NoOutput' if not n else
                       'NoReceipts' if not sold['units'] else 'LowMargin' if price<row['breakEven'] else 'Volume',
                       alternateGross=round((row['price']-price)*sold['units'],2) if price is not None else None)


def market_report(settings,diag,receipts,people):
    audit=receipts.audit
    graph=Chains(settings['economy'])
    sectors={p['actor']:p['sector'] for p in people}
    links=list(audit.links(graph,sectors))
    market=diag.get('market') or {}
    windows=graph.city['consumer'].get('windows') or {}
    total=sum(r['minor'] for r in links)
    return dict(orders=list(audit.order_rows(windows)),links=links,
                chains=list(chain_rows(graph,audit,receipts,diag)),
                opportunities=market.get('opportunities') or [],
                exchange=dict(pairs=len({(r['seller'],r['buyer']) for r in links}),
                              sellers=len({r['seller'] for r in links}),buyers=len({r['buyer'] for r in links}),
                              products=len({r['item'] for r in links}),turnover=total,
                              units=sum(r['units'] for r in links),deals=sum(r['deals'] for r in links),
                              payments=sum(r['payments'] for r in links),relief=sum(p['taxRelief'] for p in people)))

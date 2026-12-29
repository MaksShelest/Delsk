"""Итоговые показатели домохозяйств и продавцов из общего прохода по чекам."""
from collections import Counter, defaultdict

from research_city_report import ident
from research_operating import SALES, operating_rows
from research_market_audit import MarketAudit


def ratio(a,b):
    return round(a/b,5) if b else None


class TradeReceipts:
    """Доставка вручную считается один раз на команду, даже при нескольких выгрузках."""

    def __init__(self, state):
        self.audit=MarketAudit(state)
        self.stores={ident(b['inputId']) for b in state.get('buildings',[]) if b.get('kind')=='Shop'}
        self.owners=defaultdict(Counter)
        self.sales=defaultdict(Counter)
        self.sellers=defaultdict(set)
        self.transfers=set()
        self.units=Counter()

    def observe(self,row,actor):
        self.audit.observe(row,actor)
        kind=row['type']
        item=row.get('itemId')
        qty=row.get('quantity',0)
        if kind in SALES or kind in ('ProductionCompleted','BoxesUsed','MaintenanceUsed'):
            self.units[max(0,(row['tick']-1)//100)*100,actor,kind,item]+=qty
        if not actor:
            return
        if kind in SALES and row.get('amountMinor',0)>0:
            s=self.sales[actor,item,kind]
            s.update(deals=1,units=qty,minor=row['amountMinor'])
            if kind=='ResidentPurchase':
                self.sellers[item].add(actor)
        if kind=='StockTransferred' and row.get('entityId') in self.stores:
            key=row.get('commandId') or row['sequence']
            if key not in self.transfers:
                self.owners[actor]['storeTransfers']+=1
                self.transfers.add(key)
            self.owners[actor]['storeUnits']+=qty
        elif kind=='ShelfReplenished':
            self.owners[actor]['routeUnloads']+=1
            self.owners[actor]['storeUnits']+=qty
        elif kind in ('BuildingUpgraded','EquipmentUpgraded','BuildingConstructed','WorkshopOutfitted'):
            self.owners[actor][kind]+=1


def household_market(history,receipts):
    for row in history['totals']:
        demand=row['demand']
        local,foreign=row['localUnits'],row['importUnits']
        unmet=row['noMoney']+row['tooDear']+row['noStock']
        if local+foreign+unmet+row.get('pending',0)!=demand:
            raise ValueError('Не сходятся покупки и потребность')
        yield dict({**row,"pending":row.get("pending",0)},unmet=unmet,paidMinor=row['localMinor']+row['importMinor'],
                   meanLocal=ratio(row['localMinor'],local),meanImport=ratio(row['importMinor'],foreign),
                   localShare=ratio(local,demand),importShare=ratio(foreign,demand),paidShare=ratio(local+foreign,demand),
                   sellers=len(receipts.sellers[row['item']]) if receipts else None)


def flows(city,payments,commerce=None):
    """Торговый баланс по расчётам с контрагентами. Внешний счёт содержит также ассигнования."""
    amounts=Counter()
    for p in payments:
        amounts[p['reason'].split(':')[0]]+=p['minor']
    net_budget=amounts['CapitalDemandBudget']-amounts['CapitalDemandRetired']-amounts['CapitalSettlement']
    net_budget+=amounts['KitBudget']-amounts['KitBudgetReturned']-amounts['KitPayment']
    totals=(commerce or {}).get('turnover',{})
    exports=totals['exports']['minor'] if totals else amounts['CapitalSettlement']+amounts['KitPayment']
    municipal=amounts['InstitutionImport']
    net_budget-=exports-amounts['CapitalSettlement']-amounts['KitPayment']
    imports=amounts['ImportPurchase']
    households=amounts['ConsumerImport']+amounts['DurableImport']
    sellers=amounts['ResidentPurchase']+amounts['DurablePurchase']
    npc=sum(amounts[k] for k in ('ShopPurchase','WholesalePayment','DeliveryPayment','PickupPayment'))
    if totals:
        npc=totals['b2b']['minor']
    return dict(money=city['total'],initial=city['initial'],externalIn=city['externalIn'],externalOut=city['externalOut'],
                netExternal=city['externalIn']-city['externalOut'],error=city['error'],exports=exports,
                businessImports=imports,consumerImports=households,municipalImports=municipal,trade=exports-imports-households-municipal,
                capitalDemandUnsettled=net_budget,localMoney=city['total']-net_budget,
                remotePay=amounts['RemotePay'],provincial=amounts['ProvincialSupportAppropriation'],
                treasuryReceipts=sum(p['minor'] for p in payments if p['to']=='Treasury'),
                treasuryOutlays=sum(p['minor'] for p in payments if p['from']=='Treasury'),
                npcTurnover=npc,localTurnover=npc+sellers+amounts['MunicipalFood']+amounts['InstitutionPurchase'],localResidents=sellers)


def enterprises(settings,diag,initial,receipts):
    accounts={p['actor']:p['cashMinor'] for p in initial.get('participants',[]) if initial.get('tick')==0 and 'cashMinor' in p}
    city=(((settings.get('economy') or {}).get('world') or {}).get('rules') or {}).get('industry',{}).get('city') or {}
    traders={r['actor']:r['stats'] for r in (diag.get('market') or {}).get('traders') or []}
    starts={p['actor']:p['capitalMinor'] for p in initial.get('participants',[]) if initial.get('tick')==0}
    sectors={r['actorId']:r['industryId'] for r in settings.get('startingSpecializationRoster') or []}
    windows=diag['industrial']['windows']
    payments=diag['payments']
    costs=defaultdict(list)
    for row in operating_rows(windows,payments,receipts.units,settings):
        costs[row['actor']].append(row['processingEstimate'])
    incoming,outgoing=defaultdict(Counter),defaultdict(Counter)
    for p in payments:
        code=p['reason'].split(':')[0]
        incoming[p['to']][code]+=p['minor']
        outgoing[p['from']][code]+=p['minor']
    for actor in diag['participants']:
        key=actor['actor']
        cash='actor-'+str(key)
        revenue=incoming[cash]
        start=starts.get(key)
        end=actor['capital']['totalMinor']
        metrics=receipts.owners[key]
        production=Counter()
        stops,causes=Counter(),Counter()
        for w in windows:
            a=w['actors'].get(str(key),{})
            stops.update(a.get('idleReasons') or {})
            causes.update(a.get('idleCauses') or {})
            for k in ('ownerTravelTicks','ownerHandlingTicks','equipmentWorkTicks','machineUnits',
                      'logisticsMinor','productionPayrollMinor','energyMinor','lineTicks','advancedTicks','batches','outputUnits','investmentMinor','starvedTicks','productSalesMinor'):
                production[k]+=a.get(k,0)
        goods=Counter()
        for shop in diag.get('shops') or []:
            if shop['actor']==key:
                for r in shop['inventory']:
                    goods[r['itemId']]+=r['quantity']-r['reserved']
        results=costs[key]
        grants=sum(revenue[r] for r in ('ProvincialParcelGrant','ProvincialConstructionGrant','ProvincialOperatingReserve'))
        materials=receipts.audit.grants[key]
        support=grants+materials
        # Единый остаток налога у продавца. Контрфактическая сумма за весь
        # период на тех же платежах учитывает округление между ставками.
        taxable=sum(revenue[r] for r in ('ShopPurchase','WholesalePayment','CapitalSettlement','ResidentPurchase','DurablePurchase','MunicipalShiftPay','ProvincialOutputPurchase',
            'DeliveryPayment','PickupPayment','MunicipalFood','RoadOrderReward','ServicePayment','RoadRevenue'))
        tax=outgoing[cash]['EnterpriseIncomeTax']
        relief=taxable*city['enterpriseTax']//100-tax if 'businessTax' in city and diag.get('startingTick',0)==0 else 0
        stats=traders.get(key,{})
        direct=revenue['WholesalePayment']+revenue['DeliveryPayment']+revenue['PickupPayment']
        internal=direct+revenue['ShopPurchase']+revenue['ResidentPurchase']+revenue['DurablePurchase']+revenue['MunicipalFood']
        yield dict(actor=key,sector=sectors.get(key),initialCapital=start,capital=end,
                   cashGrants=grants,materialGrants=materials,support=support,
                   changeExSupport=end-start-support if start is not None else None,
                   cashChangeExGrants=actor['capital']['moneyMinor']-accounts[key]-grants if key in accounts else None,
                   inventory=actor['capital'].get('stockMinor'),workInProgress=actor['capital'].get('workInProgressMinor'),
                   tax=tax,taxRelief=relief,shop=revenue['ShopPurchase'],direct=direct,
                   internalShare=ratio(internal,internal+revenue['CapitalSettlement']+revenue['ProvincialOutputPurchase']),
                   idleReasons=dict(stops),idleCauses=dict(causes),successfulTrials=stats.get('success'),
                   unsuccessfulTrials=stats.get('completed',0)-stats.get('success',0) if stats else None,
                   recipes=sorted(r for (a,r) in receipts.audit.production if a==key),
                   change=end-start if start is not None else None,cash=actor['capital']['moneyMinor'],
                   processingEstimate=sum(results) if results and None not in results else None,
                   residents=revenue['ResidentPurchase']+revenue['DurablePurchase'],npc=sum(revenue[c] for c in ('ShopPurchase','WholesalePayment','DeliveryPayment','PickupPayment')),
                   capitalSales=revenue['CapitalSettlement'],imports=outgoing[cash]['ImportPurchase'],
                   busy=ratio(production['advancedTicks'],production['lineTicks']),**production,
                   storeTransfers=metrics['storeTransfers'],routeUnloads=metrics['routeUnloads'],storeUnits=metrics['storeUnits'],
                   freeShopUnits=sum(goods.values()),freeShopByItem=dict(goods),built=metrics['BuildingConstructed'],
                   upgraded=metrics['BuildingUpgraded'],outfitted=metrics['WorkshopOutfitted'],equipmentUpgrades=metrics['EquipmentUpgraded'])

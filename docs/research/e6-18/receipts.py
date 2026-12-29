"""Проверяем оплаченные количества в окнах (начало, конец] и точный ход миграции."""
from collections import Counter,defaultdict


CHANNEL={
    'ResidentPurchase':'residents','DurablePurchase':'residents',
    'MunicipalFood':'municipality','InstitutionPurchase':'municipality',
    'ShopPurchase':'b2b','WholesaleSale':'b2b','CapitalSaleSettled':'ordinary',
    'KitSale':'technology','ConsumerImport':'residentImports','DurableImport':'residentImports',
    'InstitutionImport':'municipalImports','ImportPurchased':'ownerImports'
}
KINDS=('residents','municipality','b2b','ordinary','technology','residentImports','municipalImports','ownerImports')


class Receipts:
    def __init__(self,state,scenario):
        self.contracts={x['id']:x for x in state['deliveryContracts']}
        self.purchases={x['id']:x for x in state['marketAllocations']}
        self.start=scenario['population']
        self.migration=Counter()
        self.windows=defaultdict(Counter)
        self.items=defaultdict(set)

    def event(self,row):
        kind=row['type']
        tick=row['tick']
        qty=row['quantity']
        if kind in ('PopulationGrew','PopulationDeclined'):
            self.migration[tick]+=qty if kind=='PopulationGrew' else -qty
        if row['amountMinor']<=0:
            return
        channel=CHANNEL.get(kind)
        if kind=='DeliveryReceived':
            contract=self.contracts[row['entityId']]
            if contract['buyer'] is None:
                channel='ordinary'
            elif contract['buyer']!=contract['supplier']:
                channel='b2b'
        if kind=='PurchaseCollected':
            purchase=self.purchases[row['entityId']]
            if purchase['buyer']!=purchase['seller']:
                channel='b2b'
        if channel is None:
            return
        assert qty>0
        start=max(0,tick-1)//10000*10000
        c=self.windows[start]
        c[channel]+=qty
        c[channel+'Minor']+=row['amountMinor']
        if channel in ('residents','residentImports'):
            self.items[start,channel].add(row['itemId'])
            part='durable' if kind.startswith('Durable') else 'regular'
            c[channel+part]+=qty
            c[channel+part+'Minor']+=row['amountMinor']
        if channel=='ordinary' or channel=='technology':
            c['exportItems',row['itemId']]+=qty

    def finish(self,name,ticks,diag):
        market=diag['experiment']['commerce']['turnover']
        for k in KINDS:
            for suffix,col in (('','units'),('Minor','minor')):
                assert sum(c[k+suffix] for c in self.windows.values())==market[k][col],(name,k,col)
        cities={r['tick']:r['city'] for r in diag['community']}
        pop=self.start
        reached=None
        periods=[]
        for start in range(0,ticks,10000):
            end=min(start+10000,ticks)
            c=self.windows[start]
            row=dict(world=name,start=start,end=end,initial=pop)
            low=high=pop
            for tick in range(start+1,end+1):
                change=self.migration[tick]
                pop+=change
                if tick in cities:
                    assert cities[tick]['residents']==pop,(name,tick)
                if pop==440 and reached is None:
                    reached=tick
                if reached is not None and tick>reached:
                    c['postCap']+=1
                low=min(low,pop)
                high=max(high,pop)
                c['atCap']+=pop==440
                c['nearCap']+=pop>=436
                c['arrived']+=max(0,change)
                c['left']+=max(0,-change)
            data=cities[end]['data']
            live=data['living']
            before=cities[start]['data']['living'] if start else {}
            def delta(key):
                return sum(live[key])-sum(before.get(key,()))
            row.update(final=pop,low=low,high=high,firstCap=reached,
                       **{k:c[k] for k in ('atCap','nearCap','postCap','arrived','left')},
                       sold=sum(c[k] for k in KINDS[:5]),internal=sum(c[k] for k in KINDS[:3]),
                       imported=sum(c[k] for k in KINDS[5:]),**{k:c[k] for k in KINDS},
                       regular=c['residentsregular'],durable=c['residentsdurable'],
                       regularImport=c['residentImportsregular'],durableImport=c['residentImportsdurable'],
                       durablePaid=c['residentsdurableMinor']/100,durableAbroad=c['residentImportsdurableMinor']/100,
                       localTypes=len(self.items[start,'residents']),importTypes=len(self.items[start,'residentImports']),
                       needs=delta('needs'),covered=delta('covered'),allocated=delta('allocated')/100,
                       reserve=live['reserve']/100,drawn=(live['fromReserve']-before.get('fromReserve',0))/100,
                       **{k+'Minor':c[k+'Minor'] for k in KINDS})
            periods.append(row)
        assert sum(r['sold'] for r in periods)==market['npc']['units']
        return periods

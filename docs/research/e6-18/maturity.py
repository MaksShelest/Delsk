"""Пары до и после насыщения, привязанные к первой фактической границе населения."""
from collections import Counter,defaultdict
from statistics import median
from receipts import KINDS


class Maturity:
    def __init__(self):
        self.byTime=defaultdict(Counter)
        self.pairs=defaultdict(Counter)
        self.byOwner=defaultdict(Counter)

    def sale(self,channel,row):
        if channel is None:
            return
        c=self.byTime[max(0,row['tick']-1)//1000]
        c[channel]+=row['quantity']
        c[channel+'Minor']+=row['amountMinor']
        if row['type'] in ('DurablePurchase','DurableImport'):
            c[row['type']]+=row['quantity']

    def payment(self,tick,category,amount,payer,payee,grant,capital):
        t=max(0,tick-1)//1000
        c=self.byTime[t]
        c['cash']+=amount*((payee is not None)-(payer is not None))
        if category:
            c['ledger',category]+=amount
            if category=='b2b':
                self.pairs[t][payee,payer]+=1
        if not grant:
            if payee:
                self.byOwner[t][payee]+=amount
            if payer:
                if capital:
                    c['capex']+=amount
                else:
                    self.byOwner[t][payer]-=amount

    def finish(self,name,ticks,diag,state,accounts,receipts,summary):
        cities={r['tick']:r['city'] for r in diag['community']}
        windows=diag['industrial']['windows']
        owners=sorted(accounts.values())
        closing=sum(a['balanceMinor'] for a in state['accounts'] if a['id']['value'] in accounts)
        first=receipts[-1]['firstCap']
        assert first==next((t for t,c in cities.items() if c['residents']==440),None)
        spans=[('total',0,ticks),('last',ticks-20000,ticks)]
        if first is not None:
            # Население в городе пересматривается через 100 тиков. Промышленное
            # окно длится 1000. Исключаем частичную тысячу из обеих выборок.
            start=(first+999)//1000*1000
            length=min(20000,ticks-start,(first//1000)*1000)
            if length:
                spans.extend([('before',first//1000*1000-length,first//1000*1000),('after',start,start+length)])
        result=[]
        for phase,start,end in spans:
            c=Counter()
            incomes=Counter(dict.fromkeys(owners,0))
            links=Counter()
            for t in range(start//1000,end//1000):
                c.update(self.byTime[t])
                incomes.update(self.byOwner[t])
                links.update(self.pairs[t])
                for a in windows[t]['actors'].values():
                    c.update({k:a[k] for k in ('lineTicks','advancedTicks','outputUnits','ownerTravelTicks',
                                                'starvedTicks','trips','logisticsMinor')})
            for a,b in zip(KINDS,['resident','municipal','b2b','export','tech','households','public','business']):
                assert c[a+'Minor']==c['ledger',b],(name,phase,a)
            city=cities[end]
            live=city['data']['living']
            before=cities[start]['data']['living'] if start else {}
            change=lambda k:sum(live[k])-sum(before.get(k,()))
            capex=c['capex']
            op=incomes.total()
            cash=closing-sum(self.byTime[t]['cash'] for t in range(end//1000,ticks//1000))
            coins=lambda keys:sum(c[k+'Minor'] for k in keys)/100
            row=dict(world=name,phase=phase,start=start,end=end,firstCap=first,
                     postCap=ticks-first if first else None,pop=city['residents'],
                     low=min(r['residents'] for t,r in cities.items() if start<t<=end),
                     treasury=city['treasury']/100,ownerCash=cash/100,savings=live['savings']/100,
                     demand=change('needs'),covered=change('covered'),sold=sum(c[k] for k in KINDS[:5]),
                     paid=coins(KINDS[:5]),internal=coins(KINDS[:3]),b2b=coins(('b2b',)),
                     pairs=len(links),repeat=sum(x>1 for x in links.values()),b2bUnits=c['b2b'],
                     resident=coins(('residents',)),residentUnits=c['residents'],
                     municipal=coins(('municipality',)),durable=c['DurablePurchase'],
                     durableAway=c['DurableImport'],imports=coins(KINDS[5:]),importUnits=sum(c[k] for k in KINDS[5:]),
                     export=coins(('ordinary',)),tech=coins(('technology',)),techUnits=c['technology'],
                     op=op/100,capex=capex/100,net=(op-capex)/100,median=median(incomes.values())/100,
                     positive=sum(v>0 for v in incomes.values()),perMinute=round(op*.6/(len(owners)*(end-start)),4),
                     work=c['advancedTicks'],line=c['lineTicks'],load=round(100*c['advancedTicks']/c['lineTicks'],3),
                     output=c['outputUnits'],starved=c['starvedTicks'],trips=c['trips'],
                     freight=c['logisticsMinor']/100,travel=round(100*c['ownerTravelTicks']/(len(owners)*(end-start)),3))
            if phase=='total':
                for field in ('op','net','output','load','b2b','pairs','paid','internal','export','tech','work','travel'):
                    assert row[field]==summary[field],(name,field,row[field],summary[field])
                assert row['sold']==sum(r['sold'] for r in receipts)
            result.append(row)
        return result

"""Стадии определяются по действиям конкретного покупателя, независимо от номера тика."""
from collections import Counter, defaultdict
from bisect import bisect_right

def procurement(cases, growth, purchases, requests, inputs, orders, save):
    milestones=defaultdict(dict)
    for x in growth:
        step={'BuildingConstructed':'plant','VehiclePurchased':'equipped',
              'VehicleAssigned':'automated'}.get(x['event'])
        if step:
            milestones[x['world'],x['actor']].setdefault(step,int(x['tick']))
    def buyer(x):return x['world'],x['buyer'],x['item']
    def owner(x):return x['world'],x['actor'],x['item']

    transactions=defaultdict(list)
    for x in purchases:transactions[buyer(x)].append(x)
    terms=defaultdict(list)
    for x in orders:terms[buyer(x)].append(x)
    needs={owner(x):x for x in requests}
    supply={owner(x):x for x in inputs}
    assert len(supply)==len(inputs)
    overview=[]
    for key in sorted(needs.keys()|transactions.keys()|supply.keys()|terms.keys()):
        w,a,item=key
        req=needs.get(key,{})
        inp=supply.get(key,{})
        paid=transactions[key]
        reviewed=terms[key]
        counts=Counter(r['outcome'] for r in reviewed)
        def price(channel):
            p=[r for r in paid if r['channel']==channel]
            volume=sum(int(r['units']) for r in p)
            return round(sum(int(r['minor']) for r in p)/volume/100,4) if volume else None
        volume=sum(int(r['units']) for r in paid)
        need=int(inp.get('consumed',0))
        length=int(w.split('-')[2])
        overview.append(dict(world=w,actor=a,item=item,publications=req.get('publications',0),
            maxQty=req.get('maxQty',0),consumed=need,per1000=round(1000*need/length,3),
            extracted=inp.get('extracted',0),missingTicks=inp.get('missingTicks',0),
            purchases=len(paid),units=volume,paidMinor=sum(int(r['minor']) for r in paid),
            retailUnit=price('ShopPurchase'),wholesaleUnit=price('WholesaleSale'),
            offers=len(reviewed),accepted=sum(int(r['accepted'])>0 for r in reviewed),
            paidContracts=counts['Paid'],repeats=sum(int(r['repeat']) for r in reviewed),
            unneeded=counts['Unneeded'],unprofitable=counts['Unprofitable']))
    save('sourcing',overview)
    stages=[]
    for w in cases:
        end=int(w.split('-')[2])
        # Наличие оборудования у H и I — исходное условие. Автоматизация начинается
        # с первого принятого назначения машины, даже если позже её переназначили.
        counters=defaultdict(Counter)
        for a in map(str,range(1,11)):
            path=dict(milestones[w,a])
            if w[0] in 'HI':path.update(plant=1,equipped=1)
            starts=[1]
            names=['opening']
            for name in ('plant','equipped','automated'):
                if name in path and path[name]>=starts[-1]:
                    starts.append(path[name])
                    names.append(name)
            spans=[*starts[1:],end+1]
            for i,first in enumerate(starts):
                if spans[i]==first:continue
                q=counters[names[i]]
                q['actors']+=1
                q['ticks']+=spans[i]-first
            for key,rows in transactions.items():
                if key[:2]!=(w,a):continue
                for tx in rows:
                    stage=names[bisect_right(starts,int(tx['tick']))-1]
                    q=counters[stage]
                    q['buys']+=1
                    q['units']+=int(tx['units'])
                    q['minor']+=int(tx['minor'])
                    if tx['channel']=='WholesaleSale':
                        q['wholesale']+=1
                        q['wholesaleMinor']+=int(tx['minor'])
        assert sum(q['ticks'] for q in counters.values())==10*end
        assert sum(q['minor'] for q in counters.values())==round(float(cases[w]['b2b'])*100)
        for name,q in sorted(counters.items()):
            stages.append(dict(world=w,stage=name,**{k:q[k] for k in
                ('actors','ticks','buys','units','minor','wholesale','wholesaleMinor')}))
    save('stages',stages)

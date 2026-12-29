"""Оферта, принятие, оплата и физическая выдача — четыре разных события."""
from collections import Counter, defaultdict


class PickupAudit:
    def __init__(self):
        self.orders = {}
        self.receipts = {}
        self.commands = {}
        self.events = []
        self.flows = defaultdict(Counter)

    def event(self, row, actor):
        kind = row.get('type','')
        tick = row.get('tick')
        entity = row.get('entityId')
        units = row.get('quantity',0)
        amount = row.get('amountMinor',0)
        code = str(row.get('reasonCode',''))
        command = row.get('commandId')
        channel = {'ShopPurchase':'shop','KitSale':'capital-kit','StockTransferred':'own-transfer',
                   'DeliveryReceived':'delivery','PurchaseCollected':'market-pickup'}.get(kind)
        if kind=='WholesaleOffered':
            self.orders[entity] = dict(order=entity,start=tick,seller=actor,item=row['itemId'],
                offerCommand=command,limit=units,priceMinor=amount,paidUnits=0,paidMinor=0,
                payments=0,reserved=0,collected=0,status='Offered',accepted=None)
        if kind=='WholesaleReserved' and code.isdigit() and int(code) in self.orders:
            self.receipts[entity] = int(code)
            self.orders[int(code)]['reserved'] += units
        if kind=='GoodsCollected' and entity in self.receipts:
            self.orders[self.receipts[entity]]['collected'] += units
        if entity in self.orders and kind.startswith('Wholesale') and kind!='WholesaleReserved':
            w = self.orders[entity]
            if kind=='WholesaleAccepted':
                w.update(accepted=tick,status='Accepted',responseCommand=command)
            if kind in ('WholesaleCancelled','WholesaleExpired'):
                w.update(status=kind[9:],closed=tick,closingCommand=command)
            if kind=='WholesaleSale':
                w['payments'] += 1
                w['paidUnits'] += units
                w['paidMinor'] += amount
                if w['paidUnits']==w['limit']:
                    w.update(status='Completed',closed=tick)
                channel = 'bilateral-pickup' if w['accepted'] is not None else 'open-wholesale'
            self.events.append(dict(tick=tick,order=entity,kind=kind,actor=actor,command=command,
                buyer=int(code) if kind=='WholesaleSale' and code.isdigit() else None,
                units=units,paidMinor=amount if kind=='WholesaleSale' else 0))
            if command and kind!='WholesaleSale':
                self.commands[command] = w
        if channel:
            self.flows[channel].update(events=1,units=units,paidMinor=0 if channel=='own-transfer' else amount)

    def decision(self, row):
        d = row['data']
        if d.get('action') not in ('AcceptWholesale','OfferWholesale','DeclineWholesale'):
            return
        detail = d.get('details') or {}
        for command in detail.get('commands',[]):
            w = self.commands.get(command)
            if not w:
                continue
            if d['action']=='OfferWholesale':
                bid = detail.get('bid') or {}
                w.update(requested=bid.get('quantity'),funded=bid.get('funded'),ceilingMinor=bid.get('ceiling'),
                         offerReason=d.get('reason'),sellerFree=(detail.get('business') or {}).get('available'))
            else:
                w.update(responseReason=d.get('reason'))
                if d.get('reason')=='DelegatedPickup':
                    b=detail['business']
                    w['estimatedSavingMinor']=b['benefit']-b['cost']

    def report(self,s,table):
        if not self.orders and not self.flows:
            return
        for row in s.rows('commands.jsonl'):
            envelope=row.get('command',{})
            w=self.commands.get(envelope.get('commandId'))
            if not w or envelope.get('commandId')!=w['offerCommand']:
                continue
            terms=envelope['action'].get('wholesale') or {}
            w.update(buyer=terms.get('buyer'),minimum=terms.get('minimum'),duration=terms.get('duration'))
        private=[]
        for w in self.orders.values():
            w['pickupUnits']=w['paidUnits']-w['reserved']+w['collected']
            w['waitingUnits']=w['reserved']-w['collected']
            if w.get('duration') is not None:
                w.update(deadline=w['start']+w['duration'])
            if w.get('buyer'):
                private.append(w)
                w['counter']=None if w.get('requested') is None else (
                    w['limit']!=w['requested'] or w['priceMinor']!=w['ceilingMinor'])
                w['futureRequested']=None if w.get('sellerFree') is None else max(0,w['limit']-w['sellerFree'])
            elif w.get('buyer')==0 and w['status']=='Offered':
                w['status']='Open'
        table('trade-channels',[dict(channel=k,**v) for k,v in sorted(self.flows.items())])
        if self.orders:
            table('wholesale-orders',self.orders.values())
            table('wholesale-events',self.events)
            table('pickup-negotiations-summary',[dict(
                addressed=len(private),knownTerms=sum(w.get('counter') is not None for w in private),
                counter=sum(w.get('counter') is True for w in private) if any(w.get('counter') is not None for w in private) else None,
                accepted=sum(w['accepted'] is not None for w in private),
                cancelled=sum(w['status']=='Cancelled' for w in private),
                expired=sum(w['status']=='Expired' for w in private),
                complete=sum(w['status']=='Completed' for w in private),
                paidOrders=sum(w['payments']>0 for w in private),payments=sum(w['payments'] for w in private),
                paidMinor=sum(w['paidMinor'] for w in private),paidUnits=sum(w['paidUnits'] for w in private),
                pickedUp=sum(w['pickupUnits'] for w in private),waiting=sum(w['waitingUnits'] for w in private))])

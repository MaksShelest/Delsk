"""Проверка реализованных покупок и публичных цен. Условная сделка на три доски."""
import sys
import json
from pathlib import Path
from collections import Counter
from worlds import SETS
from e62_results import records,write_csv
from research_decision_archive import Archive,NAME

def sample(root,key):
    folder=root/key/'run'
    prices=[]
    events={}
    goods=Counter()
    for e in records(folder/'events.jsonl'):
        if e['type']=='ShopPurchase':
            events[e['entityId']]=dict(run=key,tick=e['tick'],id=e['entityId'],buyer=e['actorId']['value'],
                item=e['itemId'],qty=e['quantity'],paid=e['amountMinor'],collected=0,delay=None)
        if e['type']=='GoodsCollected' and e['entityId'] in events:
            p=events[e['entityId']]
            p['collected']+=e['quantity']
            if p['collected']==p['qty']:
                p['delay']=e['tick']-p['tick']
        if e['type']=='ShopRevenue':
            goods[e['entityId']]+=e['amountMinor']
    assert goods==Counter({i:x['paid'] for i,x in events.items()})
    with Archive(folder/NAME) as archive:
        seen=set()
        for i in archive.find(1,0):
            turn=json.loads(archive.line(i,observation=False))
            tick=turn['tick']
            if turn['voting'] or tick//300 in seen:continue
            seen.add(tick//300)
            o=json.loads(archive.line(i))['observation']
            offers=[x for x in o['capitalOffers'] if x['itemId']=='plank' and x['remainingQuantity']>0
                    and (x['expiresAtTick'] is None or x['expiresAtTick']>tick)]
            bids=sorted((x['unitPriceMinor'] for x in offers for _ in range(min(3,x['remainingQuantity']))),reverse=True)
            imports=o['productionContent']
            remaining=next(x['remaining'] for x in imports['imports'] if x['itemId']=='plank')
            price=next(x['unitPriceMinor'] for x in imports['rules']['imports'] if x['itemId']=='plank')
            # Сравнение при одновременно доступных внешних альтернативах.
            ready=len(bids)>=3 and remaining>=3
            ask=next(x['basePriceMinor'] for x in o['map']['items'] if x['id']=='plank')
            prices.append(dict(run=key,tick=tick,importLeft=remaining,personalQuote=price,export3=sum(bids[:3]) if len(bids)>=3 else None,
                local3=3*ask,sellerGain=round(.97*(3*ask-sum(bids[:3])),2) if ready else None,
                buyerGain=3*(price-ask) if ready else None))
    return list(events.values()),prices

if __name__=='__main__':
    root,out=map(Path,sys.argv[1:])
    events,prices=[],[]
    for start in SETS:
        for policy in 'AB':
            rows,quotes=sample(root,start+policy)
            events+=rows
            prices+=quotes
    write_csv(out/'trades.csv',events)
    write_csv(out/'quotes.csv',prices)

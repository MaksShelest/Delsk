"""Механическая оценка при смене единиц перевозки, без ускорения выпуска."""
from math import ceil
import csv
import json
from pathlib import Path
import sys


def estimate(s):
    rules=s['economy']
    policy=rules['industry']
    assert rules['workshops']['industrialPace']==4
    price={i['id']:i['basePriceMinor']/100 for i in s['items']}
    size={i['id']:i['unitVolume'] for i in s['items']}
    assert size['wood']==2
    crew=s['logistics']['wageMinor']*rules['workshops']['wagePercent']/10000
    parts=price['spare']+price['lubricant']
    wear=2*ceil(20*policy['vehicleUse']*parts/policy['truckDistance'])/100
    for case,changes in [('P4',{}),('trial',dict(wood=4,stone=3,gravel=2,furniture=16)),('wood3',dict(wood=3))]:
        volume=size|changes
        for item,qty in [('wood',20),('plank',60),('bread',30),('stone',25),('gravel',20),('furniture',5),('milk',8)]:
            for cap,buy in [(16,5),(20,0),(36,190),(50,30),(100,350)]:
                n=cap//volume[item]
                trips=ceil(qty/n)
                ticks=sum(40+2*ceil(min(n,qty-i)*volume[item]/(25 if cap in (36,100) else 10))
                          for i in range(0,qty,n))
                wage=0 if cap in (20,50) else ticks*crew
                maintenance=trips*wear if cap in (36,100) else 0
                roads=trips*40*rules['billing']['lightIncrementMinor']*{36:.8,100:1}.get(cap,0)/100
                total=wage+maintenance+roads
                yield case,item,qty,volume[item],cap,n,buy,trips,ticks,round(wage,4),maintenance,roads,round(total/qty,4)
        for t in s['buildingTypes']:
            if t['id'] not in ('machinery','woodworking','metallurgy','shop'):
                continue
            used=sum(volume[i['itemId']]*i['quantity'] for i in t['levels'][0]['materials'])
            print(case,t['id'],used,'/',rules['storage']['groundCapacity'])
            if case in ('P4','wood3'):
                assert used<=rules['storage']['groundCapacity']


if __name__=='__main__':
    with Path(__file__).with_name('data').joinpath('sizes.csv').open('w') as f:
        writer=csv.writer(f,lineterminator='\n')
        writer.writerow('case,item,qty,size,capacity,perTrip,price,trips,ticks,wages,wear,tolls,perUnit'.split(','))
        writer.writerows(estimate(json.loads(Path(sys.argv[1]).read_bytes())))

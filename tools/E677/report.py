"""Пересчитываем сравнения по сохранённым CSV и проверяем регрессионные примеры."""
from collections import Counter
import json
from pathlib import Path
import sys
from audit import rows, write, lines, SEEDS

CASES = """B1 B2 B2export B2mix B3 D1 Dother D2 D2local D2mix D3
Lcurd Lcream P1 P2 Pimport P3 F1 F3 M3 Mshare G3 G4 R3 R4 City2""".split()


def total(data, key):
    return sum(int(r.get(key) or 0) for r in data)


def compare(dest, worlds, people):
    summary = []
    for arm in ['D', 'City2', 'City3', 'City5']:
        runs = [r for key, r in worlds.items() if key.startswith(arm+'-')]
        business = [r for r in people if r['run'].startswith(arm+'-')]
        n = len(runs)
        assert len(business) == n*10
        assert all(int(x['ticks']) == 6000 and int(x['demand']) == 3456 for x in runs)
        keys = 'exports imports residentImports residents b2b transactions links repeats localUnits cashExGrants cashExSupport investment capitalExSupport'.split()
        means = {k:round(total(runs,k)/n,3) for k in keys}
        means.update({k:round(total(business,k)/n,3) for k in ('wages','drivers','road','tax','energy','stock','beforeInvestment','travel','active','starved')})
        turnover = sum(total(runs,k) for k in ('exports','residents','b2b'))
        spent = total(runs,'residents')+total(runs,'residentImports')
        summary.append(dict(arm=arm,n=n,**means,
            coverage=round(100*total(runs,'localUnits')/total(runs,'demand'),4),
            businessPct=round(100*total(runs,'b2b')/turnover,4),
            importPct=round(100*total(runs,'residentImports')/spent,4),
            breadSold=sum(json.loads(r['sales']).get('bread',0) for r in runs),
            positiveAfterGrants=sum(int(r['afterGrants'])>0 for r in business),
            positiveAfterAid=sum(int(r['afterAllAid'])>0 for r in business)))
    write(dest/'comparison.csv',summary)
    milk=[]
    for group in ('dairy','others'):
        a=[x for x in people if x['run'].startswith('D-') and (x['actor'] in ('1','4'))==(group=='dairy')]
        def quantity(field,item='milk'):
            return sum(json.loads(x[field]).get(item,0) for x in a)
        milk.append(dict(group=group,hand=quantity('gathered'),machines=quantity('mechanized'),
            imports=quantity('purchasedImports'),local=quantity('sold'),cheese=quantity('made','cheese'),
            exportedCheese=quantity('exported','cheese')))
    write(dest/'milk.csv',milk)


def verify(dest, worlds, people):
    expected = {key+'-42' for key in CASES} | {f'{a}-{s}' for a in ('D','City3','City5') for s in SEEDS}
    assert set(worlds)==expected, expected.symmetric_difference(worlds)
    assert sum(int(x['ticks']) for x in worlds.values())==130516
    for name,r in worlds.items():
        actors=[x for x in people if x['run']==name]
        assert total(actors,'afterGrants')==int(r['cashExGrants'])
        assert total(actors,'afterAllAid')==int(r['cashExSupport'])
        assert total(actors,'capitalExSupport')==int(r['capitalExSupport'])
        assert total(actors,'investment')==int(r['investment'])
        assert all(int(a['minimumCash'])>=0 for a in actors)
    def flow(case,key,good):
        return json.loads(worlds[case+'-42'][key]).get(good,0)
    def cash(case):
        return [int(a['cash']) for a in people if a['run']==case+'-42']
    def mark(where):
        return [r for r in rows(dest/'milestones.csv') if r['stage']==where]
    assert len({x['hash'] for x in mark('flour')})==1 and len(mark('flour'))==5
    assert len({x['hash'] for x in mark('bread') if not x['run'].startswith('B3')})==1
    assert flow('B2','raw','flour')==14 and flow('B2','sales','bread')==168
    assert cash('B1') < cash('B2export') < cash('B2mix') < cash('B2')
    assert cash('D1')==cash('Dother') and flow('D2local','sales','cheese')==8
    for case,item,n in [('P3','pastry',76),('F3','furniture',4),('Lcream','cream',7),('Lcurd','curd',7)]:
        assert flow(case,'sales',item)==n
    assert flow('Mshare','multi','motor')==flow('M3','multi','motor')==4
    assert min(cash('M3'))<0<min(cash('Mshare')) and sum(cash('Mshare'))<sum(cash('M3'))
    assert flow('G4','routeToShop','grain')==382
    assert worlds['R4-42']['status']=='censored' and int(worlds['R4-42']['transactions'])==0
    assert len(rows(dest/'capacity.csv'))==34 and len(rows(dest/'resources.csv'))==12
    assert all(r['low'] and r['high'] for r in rows(dest/'intervals.csv'))
    for r in rows(dest/'prices.csv'):
        assert (r['nonempty']=='True')==(r['criterion']=='afterGrants')
    for s in SEEDS:
        for arm in ('City3','City5'):
            assert int(worlds[f'{arm}-{s}']['localUnits'])>int(worlds[f'D-{s}']['localUnits'])
            assert int(worlds[f'{arm}-{s}']['capitalExSupport'])<int(worlds[f'D-{s}']['capitalExSupport'])
    outcomes={r['run']:r for r in rows(dest/'runs.csv')}
    replay=list(lines(dest/'replay.jsonl'))
    assert {r['name'] for r in replay}=={'B2','G4'}
    for r in replay:
        assert r['mode']=='scientific' and r['ledger'] and r['events']
        assert r['world']==outcomes[r['name']+'-42']['world']
    print(f'{len(worlds)} runs including one censored, {len(people)} firm rows, {len(replay)} replays')


if __name__=='__main__':
    dest=Path(sys.argv[1])
    worlds={r['run']:r for r in rows(dest/'worlds.csv')}
    people=rows(dest/'firms.csv')
    compare(dest,worlds,people)
    verify(dest,worlds,people)

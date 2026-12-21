"""Адресная проверка приоритета договора из последней точки до переноса на полку."""
from collections import Counter
import json
from pathlib import Path
from statistics import median
import subprocess
import sys
from compare import rows
from measure_series import DATA, run, table
from research_city_report import report
from research_run_detail import SALES
from research_sectors import GRANTS
from research_commerce import summarize, project


def intersections(folder):
    state=run.read(folder/'run/final-state.json')
    shops={b['inputId']['value'] for b in state['buildings'] if b['kind']=='Shop'}
    with (folder/'run/commands.jsonl').open() as stream:
        for record in map(json.loads,stream):
            a=record['command']['action']
            t=record['submittedAtTick']
            if a['kind']=='Transfer' and a['destination']['value'] in shops:
                for c in state['deliveryContracts']:
                    if (c['supplier']==record['authenticatedActor'] and a['itemId']==c['itemId'] and
                            c['createdTick']<=t<(c['closedTick'] or 6001)):
                        yield t,c['id'],c['status']


def reproduce(folder,target,first):
    start=first//1000*1000
    assert start in (4000,5000)
    saved=folder/('recovery.json' if start==5000 else 'recovery.json.bak')
    if not target.exists():
        target.mkdir(parents=True)
        run.save(target/'cost.json',dict(ticks=6000-start,source=folder.name))
        with (target/'log').open('w') as stream:
            subprocess.run(['dotnet',run.DLL,'--script','baseline','--load',saved,'--output',target/'run',
                '--ticks','6000','--recovery-seed',folder.name[1:],'--research-human','algorithmic',
                '--research-continue-after-victory','true','--research-ballot','self',
                '--compress-controller-turns','true','--indexed-history','true','--progress','true',
                '--economy-diagnostics','true','--economy-sample','true'],stdout=stream,stderr=subprocess.STDOUT,check=True)
    path=target/'run'
    assert run.read(path/'run-progress.json')['startTick']==start
    # Последнее наблюдение до разветвления должно иметь тот же журнал команд.
    def prefix(f):
        with f.open() as stream:
            for line in stream:
                if json.loads(line)['submittedAtTick']>=first:
                    break
                yield line
    assert list(prefix(folder/'run/commands.jsonl'))==list(prefix(path/'commands.jsonl'))
    return path


def inspect(path,contract,source):
    final=run.read(path/'final-state.json')
    summary=run.read(path/'summary.json')
    assert summary['status']=='succeeded' and summary['tick']==final['tick']==6000
    assert sum(a['balanceMinor'] for a in final['accounts'])==final['initialMoneyMinor']+final['externalMoneyInMinor']-final['externalMoneyOutMinor']
    stock=Counter()
    for inv in final['inventories']:
        for row in inv['stock']:
            assert 0<=row['reserved']<=row['quantity']
            stock[row['itemId']]+=row['quantity']
    for flow in final['flows']:
        issued=sum(flow.get(k,0) for k in ('initial','harvested','produced','imported','provincialSupplied','constructionRecovered'))
        used=sum(flow.get(k,0) for k in ('recipeInput','exported','constructionInput','lost','finalUse'))
        assert issued-used==stock[flow['itemId']]
    data=report(path)
    stats=data['sectors']
    owners=stats['owners']
    industries={x['actor']:x['start'] for x in owners}
    with (path/'commerce.jsonl').open() as stream:
        contracts=summarize(map(project,map(json.loads,stream)),trading=data['trading'])
    c=contracts['summary']
    assert c['delivered']==sum(d['deliveredQuantity'] for d in final['deliveryContracts'])
    links=stats['receipts']['links']+contracts['links']
    other=[x for x in links if industries[x['seller']]!=industries[x['buyer']]]
    order=next(x for x in final['deliveryContracts'] if x['id']==contract)
    def total(field):
        return sum(x[field] for x in stats['rows'])
    # В ранней сборке явный --load *.bak терял историю промышленных окон.
    # Склеиваем строго до точки восстановления и проверяем по полному журналу.
    diagnostics=run.read(path/'economy-diagnostics.json')
    start=diagnostics['startingTick']
    history=run.read(source/'run/economy-diagnostics.json')['industrial']['windows']
    windows=[w for w in history if w['endTick']<=start]+diagnostics['industrial']['windows']
    assert [(w['startTick'],w['endTick']) for w in windows]==[(n,n+1000) for n in range(0,6000,1000)]
    changes=sum(a['incomeMinor']-a['spendingMinor'] for w in windows for a in w['actors'].values())
    invested=sum(a['investmentMinor'] for w in windows for a in w['actors'].values())
    accounts={p['accountId']['value'] for p in final['participants']}
    income,spent=Counter(),Counter()
    with (path/'ledger.jsonl').open() as stream:
        for e in map(json.loads,stream):
            k=e['reason'].split(':')[0]
            if e['creditAccount']['value'] in accounts:
                income[k]+=e['amountMinor']
            if e['debitAccount']['value'] in accounts:
                spent[k]+=e['amountMinor']
    assert changes==income.total()-spent.total()
    operating=changes+invested-sum(income[k] for k in GRANTS)
    assert total('salesMinor')+sum(stats['otherSales'].values())==sum(income[k] for k in SALES)
    if start==0:
        assert operating==total('operatingMinor')
    assert all(x['capitalMinor'] is not None for x in owners)
    return dict(result=order['status'],closed=order['closedTick'],delivered=order['deliveredQuantity'],
        contracts=c['contracts'],fulfilled=c['fulfilled'],breached=c['breached'],operating=operating,
        capital=total('capitalMinor'),median=median(x['capitalMinor'] for x in owners),production=total('units'),
        paid=total('salesMinor')+sum(stats['otherSales'].values()),imports=spent['ImportPurchase'],
        interUnits=sum(x.get('collected',x['units']) for x in other),interMinor=sum(x['minor'] for x in other),
        state=summary['stateHash'],controller=summary['controllerStateHash'])


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    work=Path(sys.argv[2]).resolve()
    checked=[]
    for r in rows('adaptive'):
        key=r['run']
        folder=root/key
        for first,contract,status in intersections(folder):
            print(key,first,contract,status,flush=True)
            data=inspect(reproduce(folder,work/key,first),contract,folder)
            checked.append(dict(run=key,first=first,contract=contract,before=status,**data))
            table(DATA/'priority.csv',checked)
            print(key,data['result'],data['closed'],flush=True)

"""Сверки без исходных журналов. Запуск из корня проекта."""
import csv
import sys
import json
from run import DOC, PLAN, read

FOLLOW='--followup' in sys.argv
DATA=DOC/'data'/('final' if FOLLOW else '')


def rows(name):
    with (DATA/(name+'.csv')).open(encoding='utf-8') as f:
        return list(csv.DictReader(f))


def groups():
    records={r['run']:r for r in rows('worlds')}
    seeds=PLAN['seeds'][:2] if FOLLOW else PLAN['seeds']
    assert set(records)==(set() if FOLLOW else {'F42'})|{a+str(s) for s in seeds for a in 'ABCD'}
    runs=read(DATA/'runs.json')
    for s in seeds:
        a,b,c,d=[runs[k+str(s)] for k in 'ABCD']
        assert b['hashes']['scenario.json']==c['hashes']['scenario.json']==d['hashes']['scenario.json']
        assert a['roster']==b['roster']
        for k in ('commands.jsonl','events.jsonl','ledger.jsonl'):
            assert a['hashes'][k]==b['hashes'][k]
    pairs=rows('pairs')
    checks=rows('checks')
    requests=rows('requests')
    snapshots=rows('snapshots')
    for key,r in records.items():
        received=[x for x in pairs if x['run']==key]
        assert int(r['local'])==sum(int(x['minor']) for x in received)
        assert int(r['between'])==sum(int(x['purchases']) for x in received if x['source']!=x['destination'])
        assert all(x['seller']!=x['buyer'] and x['collected']==x['units'] and x['purchases']==x['fulfilled'] for x in received)
        assert sum(int(x['capitalMinor']) for x in rows('actors') if x['run']==key)==int(r['capital'])
        receipts=[x for x in checks if x['run']==key]
        assert len(receipts)==len({x['id'] for x in receipts})==int(r['orders'])
        assert all(x['quantity']==x['collected'] and x['buyer']!=x['seller'] for x in receipts)
        assert sum(int(x['paid']) for x in receipts)==int(r['local'])
        assert sum(int(x['collected']) for x in receipts)==int(r['handed'])
        holds=[x for x in requests if x['run']==key]
        snapshot,=[x for x in snapshots if x['run']==key]
        assert len(holds)==int(snapshot['funded'])
        assert {x['receipt'] for x in holds if x['receipt']}=={x['id'] for x in receipts if x['funded']=='True'}
        assert sum(x['result']=='DemandExpired' for x in holds)==int(snapshot['expired'])
        assert sum(x['result']=='DemandCancelled' for x in holds)==int(snapshot['cancelled'])
        assert (r['startTrial']=='0' if key[0] in 'ABC' else int(r['startTrial'])>0)
        if key.startswith('D'):
            assert int(r['between']) and int(r['repeat']) and 0<int(r['success'])<int(r['endTrial'])
    for k in ('ABCD' if FOLLOW else 'ABCDF'):
        cohort=[r for key,r in records.items() if key.startswith(k)]
        def total(field):
            return sum(float(r[field]) for r in cohort)
        summary={key:total(key) for key in ('upgrades','placed','orders','pairs','repeat','sold','handed','between','interUnits','interMinor',
            'startTrial','endTrial','success','effect','noInput','lineTicks','foodConsumed','foodRequested','fundedPaid')}
        for field in ('free','capital','median','bottom8','operating8','lessSupport','operating','investment','output','sales',
                      'residents','external','imports','local','municipal','cash','goods','topTwoPct','mechanized','treasury',
                      'spend','funded','expired','policyMs','observationMs','coreMs','speed','cpu','rssMiB','allocatedMiB','checkpoint',
                      'diagnostics','samples','rejects','commands','activeSeconds'):
            summary[field]=total(field)/len(cohort)
        summary.update(util=100*sum(int(r['lineTicks'])-sum(json.loads(r['idle']).values()) for r in cohort)/total('lineTicks'),
            noInputPct=100*total('noInput')/total('lineTicks'), food=100*total('foodConsumed')/total('foodRequested'),
            budget=100*total('spend')/total('funded'),share=100*total('local')/total('sales'))
        for name in ('needs','funded','expired','cancelled'):
            summary['request_'+name]=sum(int(r[name]) for r in rows('snapshots') if r['run'].startswith(k))
        for name in ('trialGross','trialExpense','trialUnits','trialSold','noSales','regular','repeat','markdowns','restocked',
                     'compared','localDelivered','importDelivered','localBetter','withSales','timeToSale','interrupted'):
            summary['shop_'+name]=sum(int(r[name]) for r in rows('traders') if r['run'].startswith(k))
        yield k,summary


if __name__=='__main__':
    budget=read(DATA/'budget.json')
    assert sum(budget['charges'].values())==budget['total']<=PLAN['limit']
    assert max(budget['charges'].values())<=PLAN['perRunLimit']
    data=dict(groups())
    with (DATA/'comparison.csv').open('w',encoding='utf-8',newline='') as f:
        out=csv.writer(f,lineterminator='\n')
        contrasts=['BA','CB','DC','DB']
        out.writerow(['metric',*data,*[x for pair in contrasts for x in [pair+'Delta',pair+'Pct']]])
        for key in data['A']:
            row=[key,*[round(item[key],5) for item in data.values()]]
            for a,b in contrasts:
                delta=data[a][key]-data[b][key]
                row.extend([round(delta,5),round(delta*100/data[b][key],3) if data[b][key] else ''])
            out.writerow(row)
    print('Миров проверено',len(rows('worlds')),'участников',len(rows('actors')))

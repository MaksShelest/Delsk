"""E6.18.1. Нижняя граница перераспределения между кошельками, риск сбережений."""
from argparse import ArgumentParser
from collections import Counter
import csv
import json
from pathlib import Path
from pace import GROUPS
from observations import read_diagnostics
from economics import HERE, table


def estimate(path):
    end=json.loads((path/'run/summary.json').read_bytes())['tick']
    rows=read_diagnostics(path/'run',end)['community']
    scenario=json.loads((path/'run/scenario.json').read_bytes())
    policy=scenario['economy']['industry']['city']['policy']
    assert [r['tick'] for r in rows]==list(range(100,rows[-1]['tick']+1,100))
    before=[0]*7
    prior=prior_spent=0
    remainder=Counter()
    allocation=Counter()
    savings=Counter()
    missed=Counter()
    moved=Counter()
    counts=Counter()
    wallets=[]
    stress=[]
    for r in rows:
        t,city=r['tick'],r['city']
        data=city['data']
        living=data['living']
        durable=data['facts']['durablePaid']
        balance=[spent+end-new for end,spent,new in zip(data['wallet'],data['spend'],living['allocated'])]
        # Чистый вход в группу за 100 тиков минус неизвестное истечение
        # её бюджета. Сумма остатков по группам даёт точное истечение.
        assert sum(balance)==-data['expired'] and city['error']==0
        for i,(net,old) in enumerate(zip(balance,before)):
            moved[i]+=max(0,net-old)
        before=balance
        net=city['funded']+living['savings']+durable-data['expired']
        assert net==city['paid']+living['savings']+durable+sum(data['wallet'])
        gained=net-prior
        charge=durable-prior_spent
        prior,prior_spent=net,durable
        # Замораживаем доход, население и реально оплаченные крупные покупки.
        # Старые лимиты кошельков обратно в сбережения не возвращаем.
        for rule in ('65','70','75','steps'):
            target=policy['durableBudgetMinor']*city['residents']
            pct=int(rule) if rule!='steps' else 65+5*min(3,savings[rule]*policy['referencePopulation']//target)
            added,remainder[rule]=divmod(gained*pct+remainder[rule],100)
            allocation[rule]+=added
            paid=min(charge,savings[rule])
            missed[rule]+=charge-paid
            savings[rule]+=gained-added-paid
            counts[rule,pct]+=1
            assert savings[rule]==net-allocation[rule]-durable+missed[rule]
        if t==rows[-1]['tick'] or t%10000==0:
            for i,items in enumerate(GROUPS):
                if not items:
                    continue
                wallets.append(dict(world=path.name,end=t,group=i,items=items,
                                    allocated=living['allocated'][i]/100,spent=data['spend'][i]/100,
                                    wallet=data['wallet'][i]/100,balance=balance[i]/100,
                                    positiveMin=moved[i]/100,expiredTotal=data['expired']/100))
            for rule in ('65','70','75','steps'):
                stress.append(dict(world=path.name,end=t,rule=rule,net=net/100,
                                   regular=allocation[rule]/100,distributed=city['funded']/100,
                                   durable=durable/100,missed=missed[rule]/100,saved=savings[rule]/100,
                                   **{f'periods{q}':counts[rule,q] for q in (65,70,75,80)}))
    return wallets,stress


def save(paths,folder,append):
    folder.mkdir(exist_ok=True,parents=True)
    wallets,stress=[],[]
    for path in paths:
        w,s=estimate(path)
        wallets.extend(w)
        stress.extend(s)
    for name,rows in [('seen-wallets',wallets),('seen-stress',stress)]:
        file=folder/(name+'.csv')
        if append and file.exists():
            names={p.name for p in paths}
            with file.open(encoding='utf-8-sig',newline='') as source:
                rows.extend(row for row in csv.DictReader(source) if row['world'] not in names)
        table(folder,name,sorted(rows,key=lambda r:r['world']))


if __name__=='__main__':
    parser=ArgumentParser(description=__doc__)
    parser.add_argument('paths',nargs='+',type=Path)
    parser.add_argument('--out',type=Path,default=HERE/'model')
    parser.add_argument('--append',action='store_true')
    args=parser.parse_args()
    save(args.paths,args.out,args.append)

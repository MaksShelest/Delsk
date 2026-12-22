"""Адресные отключения относительно первых 2000 тиков D42, без подбора и изменения основных миров."""
from pathlib import Path
import json
import subprocess
import shutil
import sys
from city import DOC, command as standard, run

N=2000
variants={'E':'tax','F':'budget','G':'durables','I':'prices'}


def control(folder,arm,*args):
    cmd=standard(folder,'D',*args)
    ix=cmd.index('--economy')+1
    profile=run.read(cmd[ix])
    world=profile['world']
    rules=world['rules']
    city=rules['industry']['city']
    if arm=='E':
        city.update(enterpriseTax=3,incomeTax=0)
    elif arm=='F':
        rules['cityDemand']['wagePercent']=20
        city.update(food=11,household=3,health=2,repair=2,other=2)
    elif arm=='G':
        city.update(householdPeriod=100,repairPeriod=100,otherPeriod=100)
    elif arm=='I':
        old=run.read(folder.parent/'profiles/real-v1-11.json')['world']
        rules['industry']['metalBuy']=old['rules']['industry']['metalBuy']
        world['items']=old['items']
        rules['productionContent']['imports']=old['rules']['productionContent']['imports']
    run.save(folder/'draft.json',profile)
    shutil.copy(folder.parent/'profiles/balance.b1.json',folder)
    cmd[ix]=folder/'controlled.json'
    subprocess.run(['dotnet',run.DLL,'--refresh-projection-hash',folder/'draft.json',cmd[ix]],check=True)
    return cmd


def metrics(root,arm):
    path=root/(arm+'42')/'run'
    with (path/'economy-samples.jsonl').open() as stream:
        samples=[json.loads(line) for line in stream]
    d=run.read(path/'economy-diagnostics.json')
    city=next(x['city'] for x in d['community'] if x['tick']==N)
    assert city['error']==0 and samples[-1]['tick']>=N
    p=run.read(path/'scenario.json')['economy']['industry']['city']
    withheld=city['income']*p['incomeTax']//100
    a=city['data']['living']
    assert city['paid']+a['savings']+a['reserve']+sum(city['data']['wallet'])+withheld==city['income']
    rows=[row for w in d['industrial']['windows'] if w['endTick']<=N for row in w['actors'].values()]
    return dict(arm=arm,changed=variants.get(arm,'none'),tick=N,gross=city['income'],withheld=withheld,
        budget=city['funded'],spending=city['paid'],food=sum(a['covered'][:3]),nonFood=sum(a['units'][5:]),
        tax=city['tax'],treasury=city['treasury'],output=sum(r['outputUnits'] for r in rows),
        imported=sum(r['importsMinor'] for r in rows),units=a['units'])


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    run.command=control
    run.PLAN['arms'].update({k:run.PLAN['arms']['D'] for k in variants})
    run.PLAN['horizon']=N
    for arm in sys.argv[2:]:
        assert arm in variants
        run.run(root,arm+'42')
    if not sys.argv[2:]:
        run.save(DOC/'data/controls.json',[metrics(root,k) for k in 'DEFGI'])

"""Повторить одну ячейку, сохранив команду, входы, DLL-хеши, версию Git и журнал лаборатории."""
import argparse
import contextlib
import json
from pathlib import Path
import sys
import zipfile

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parents[2]/'scripts'))
from check_v18_strategy import simulator
from research_analysis import capture, economic_package
from research_lab import Lab, read
from research_lab_launch import prepare
from verify_v18_local import profile, trial


def verify_trade(run):
    records=[json.loads(line) for line in (run/'strategy.jsonl').read_text(encoding='utf-8').splitlines()]
    offers={}
    for row in records:
        if row['status']=='Requested':
            context=json.loads(row['details']['prompt'].splitlines()[-1])
            offers[row['tick'],row['actorId']]=context['options']
    assert {'OfferWholesale','StockAhead'}<={v['goal'] for v in offers[4714,10]}
    assert {v['goal'] for v in offers[4773,4]}=={'AcceptWholesale','DeclineWholesale'}
    for t,actor in [(4714,10),(4773,4)]:
        row=next(r for r in records if r['tick']==t and r['actorId']==actor and r['status']=='Selected')
        assert row['details']['id']=='p0'
    with (run/'events.jsonl').open(encoding='utf-8') as stream:
        flow=[json.loads(line) for line in stream if '"entityId":6343,' in line and 'Wholesale' in line]
    assert [(x['type'],x['tick']) for x in flow]==[('WholesaleOffered',4715),('WholesaleAccepted',4774),('WholesaleSale',4809)]
    assert flow[-1]['quantity']==7 and flow[-1]['amountMinor']==2961
    state=read(run/'final-state.json')
    accounts={p['id']['value']:p['accountId']['value'] for p in state['participants']}
    with (run/'ledger.jsonl').open(encoding='utf-8') as stream:
        paid=[json.loads(line) for line in stream if '"tick":4809,' in line and 'WholesalePayment' in line]
    assert [(p['debitAccount']['value'],p['creditAccount']['value'],p['amountMinor']) for p in paid]==[
        (accounts[4],accounts[10],2961)]
    print('№6343 · предложение, согласие, одна оплата 29,61 и 7 единиц муки подтверждены.')


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('variant',choices=('N','S','Trade'))
    parser.add_argument('output',type=Path)
    parser.add_argument('--seed',type=int,default=42)
    args=parser.parse_args()
    folder=args.output.resolve()
    folder.mkdir(parents=True,exist_ok=False)
    prepare(folder)
    trade=args.variant=='Trade'
    with simulator() if trade else contextlib.nullcontext() as api:
        if trade:
            assert args.seed==42
            plan=trial([profile(f'http://127.0.0.1:{api.server_port}/','baseline-'+label)
                        for label in ('buyer','seller')],4950)
            plan['modelData']['strategy']['intervalTicks']=1
            plan['checkpointInterval']=4000
        else:
            plan=read(HERE.parent/'e6-16/lab.json')
            plan.update(ticks=10000,seeds=[args.seed],checkpointInterval=5000)
            if args.variant=='S':
                plan['commerce']['pickupPolicy']='bid-v1'
        plan['title']='E6.17 · '+args.variant+str(args.seed)
        lab=Lab(folder,interactive=True)
        key=lab.enqueue(plan)
        lab.start()
        lab.thread.join()
        job=lab.series[-1]['jobs'][0]
        if job['status']!='succeeded':
            raise RuntimeError(job.get('error',job['status']))
        run=folder/job['result']
        if trade:
            verify_trade(run)
        snap=capture(lab,key,job['id'],job['attempt'])
        with (folder/'economy.zip').open('w+b') as dst:
            economic_package(snap,dst)
        with zipfile.ZipFile(folder/'economy.zip') as archive:
            assert archive.testzip() is None
        print(run,read(run/'summary.json')['stateHash'])


if __name__=='__main__':
    main()

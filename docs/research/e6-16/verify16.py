"""Денежные, товарные и файловые сверки для интервалов (начало, конец]."""
from collections import Counter
import gzip
import hashlib
import json
from pathlib import Path
import sys
import zipfile

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/'e6-13-1'))
from verify import checkpoint


def lines(path):
    return path.open('rb') if path.exists() else gzip.open(str(path)+'.gz')


def prefix(original,continuation,*,complete=False):
    for group in ('commands','events','ledger'):
        source=original/'run'/(group+'.jsonl')
        other=continuation/'run'/source.name
        digest=hashlib.sha256()
        n=0
        with lines(source) as long_run, lines(other) as short:
            for n,row in enumerate(short,1):
                assert row==long_run.readline(),(group,n)
                digest.update(row)
            assert n>0
            next_row=long_run.readline()
            if complete:
                assert not next_row,group
            elif next_row:
                key='submittedAtTick' if group=='commands' else 'tick'
                limit=json.loads((continuation/'run/summary.json').read_bytes())['tick']
                assert json.loads(next_row)[key]>=limit+(group!='commands')
        print(original.name,group,n,digest.hexdigest(),flush=True)


def balance(state):
    remaining=Counter()
    for inv in state['inventories']:
        assert 0<=inv['occupiedVolume']<=inv['capacity']-inv['reservedCapacity']<=inv['capacity']
        for x in inv['stock']:
            assert 0<=x['reserved']<=x['quantity']
            remaining[x['itemId']]+=x['quantity']
        for x in inv.get('overflow',[]):
            remaining[x['itemId']]+=x['quantity']
    for x in state['flows']:
        supply=sum(x.get(k,0) for k in ('initial','imported','provincialSupplied','harvested','produced','constructionRecovered'))
        used=sum(x.get(k,0) for k in ('recipeInput','finalUse','exported','constructionInput','lost'))
        assert remaining.pop(x['itemId'],0)==supply-used>=0,x
    assert not remaining


def validate(root):
    build=None
    for name in ('N42','N100','N101','extended','restored'):
        folder=root/name
        def read(k):
            return json.loads((folder/k).read_bytes())
        cost=read('cost.json')
        if build is None:
            build=cost['dlls']
        assert cost['exit']==0 and cost['dlls']==build
        summary=read('run/summary.json')
        diary=read('run/decision-journal.meta.json')
        assert summary['status']=='succeeded' and diary['mode']=='strategic'
        assert diary['through']==summary['tick'] and diary['from']==0
        assert diary['controllers']=={str(i):'entrepreneur-v18-development@1' for i in range(1,12)}
        assert read('run/scenario.json')['economyProfileId']=='real-economy-v1-21'
        assert not read('run/research-modifications.json')
        state=read('run/final-state.json')
        balance(state)
        assert all(0<=a['reservedMinor']<=a['balanceMinor'] for a in state['accounts'])
        assert sum(a['balanceMinor'] for a in state['accounts'])==state['initialMoneyMinor']+state['externalMoneyInMinor']-state['externalMoneyOutMinor']
        stats=read('run/economy-diagnostics.json')
        assert not any(w['living']['errorMinor'] for w in stats['industrial']['windows'])
        assert summary['stateHash']==stats['stateHash']
        with (folder/'run/decision-journal.jsonl').open('rb') as f:
            n=sum(1 for _ in f)
        assert n>0
        print(name,summary['tick'],n,summary['stateHash'],summary['controllerStateHash'],flush=True)
        if name=='N42':
            first=summary
        if name=='restored':
            for key in ('tick','stateHash','controllerStateHash'):
                assert summary[key]==first[key]
            for k in ('scenario','controllers','final-state'):
                file='run/'+k+'.json'
                assert read(file)==json.loads((root/'N42'/file).read_bytes())
            prefix(root/'N42',folder,complete=True)
        elif name=='extended':
            prefix(folder,root/'N101')
        if name in ('N42','N100','N101'):
            for tick in range(10000,summary['tick'],10000):
                path=root/'checkpoints'/f'{name}-{tick}.zip'
                checkpoint(path)
                with zipfile.ZipFile(path) as a:
                    assert json.loads(a.read('lab.json'))['seeds']==[int(name[1:])]
    if (root/'H').is_dir():
        prefix(root/'N42',root/'H')


if __name__=='__main__':
    if len(sys.argv)==3:
        prefix(*map(Path,sys.argv[1:]))
    else:
        validate(Path(sys.argv[1]))

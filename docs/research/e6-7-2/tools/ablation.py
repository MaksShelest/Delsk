"""Только после основной серии. Убрать поправку на остаточную ценность в отдельной сборке."""
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys

from enterprise import DOC, run


def build(dest):
    dest.mkdir()
    for name in ('Directory.Build.props','Directory.Build.targets','global.json'):
        shutil.copy(name,dest/name)
    for name in ('src','config','scenarios'):
        shutil.copytree(name,dest/name,ignore=shutil.ignore_patterns('obj','bin','.godot','.git'))
    file=dest/'src/Agents.Algorithmic/EntrepreneurV2/Commerce/Replenishment.cs'
    s=file.read_text()
    # Меняется только тест ожидаемой прибыли в Lot. Сроки, смета выпуска,
    # резерв, цена, ранжирование, статистика и остальные правила остаются V8.
    first=s.index('        if (b.Memory.Enterprise!=null)')
    last=s.index('if (receipt<=basis*q+holding+opportunity)',first)
    assert 'long expected=' in s[first:last]
    file.write_text(s[:first]+'        '+s[last:])
    runner=Path('src/Research.Runner')
    subprocess.run(['dotnet','restore',runner,'--locked-mode'],cwd=dest,check=True)
    subprocess.run(['dotnet','build',runner,'--no-restore','-c','Release','-m:2'],cwd=dest,check=True)


def results(folder):
    path=folder/'run'
    d=run.read(path/'economy-diagnostics.json')
    w=run.read(path/'final-state.json')
    assert w['tick']==d['observedTicks']==6000
    assert sum(x['balanceMinor'] for x in w['accounts'])==w['initialMoneyMinor']+w['externalMoneyInMinor']-w['externalMoneyOutMinor']
    stock={}
    for inv in w['inventories']:
        for row in inv['stock']:
            assert 0<=row['reserved']<=row['quantity']
            k=row['itemId']
            stock[k]=stock.get(k,0)+row['quantity']
    for f in w['flows']:
        total=sum(f.get(k,0) for k in ('initial','harvested','produced','imported','provincialSupplied','constructionRecovered'))
        used=sum(f.get(k,0) for k in ('recipeInput','exported','constructionInput','lost','finalUse'))
        assert total-used==stock.get(f['itemId'],0)
    rows=[x['adaptive'] for x in d['market']['traders']]
    win=[z for z in d['industrial']['windows'] if z['endTick']>5000]
    actors=[a for window in win for a in window['actors'].values()]
    events=[e for line in (path/'events.jsonl').open() if (e:=json.loads(line))['tick']>5000]
    return dict(state=run.read(path/'summary.json')['stateHash'],**{k:sum(r[k] for r in rows) for k in ('refilled','placed','soldAfter')},
                output=sum(a['outputUnits'] for a in actors),noInputs=sum(a['idleReasons'].get('NoInputs',0) for a in actors),
                shelf=sum(e['amountMinor'] for e in events if e['type']=='ShopPurchase'),
                collected=sum(e['quantity'] for e in events if e['type']=='GoodsCollected'))


def compare(root,dest):
    dll=dest/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'
    sha=lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
    data=dict(ticks=0,fromTick=5000,through=6000,dll=sha(dll.with_name('Agents.Algorithmic.dll')),worlds={})
    for key in ('H42','H41719','H73129','H93047'):
        source=root/key
        folder=root/('minus-'+key)
        if not folder.exists():
            folder.mkdir()
            run.save(folder/'cost.json',dict(ticks=1000,source=key))
            subprocess.run(['dotnet',dll,'--script','baseline','--load',source/'recovery.json','--output',folder/'run',
                            '--ticks','6000','--recovery-seed',key[1:],'--research-human','algorithmic',
                            '--research-continue-after-victory','true','--research-ballot','self',
                            '--compress-controller-turns','true','--indexed-history','true','--progress','true',
                            '--economy-diagnostics','true','--economy-sample','true'],check=True)
        assert run.read(folder/'run/run-progress.json')['startTick']==5000
        def prefix(f):
            return [line for line in (f/'run/commands.jsonl').open() if json.loads(line)['submittedAtTick']<5000]
        assert prefix(source)==prefix(folder)
        data['ticks']+=1000
        data['worlds'][key]=dict(checkpoint=sha(source/'recovery.json'),normal=results(source),without=results(folder))
    run.save(DOC/'data/ablation.json',data)


if __name__=='__main__':
    dest=Path(sys.argv[2]).resolve()
    if sys.argv[1]=='build':
        build(dest)
    else:
        compare(Path(sys.argv[1]).resolve(),dest)

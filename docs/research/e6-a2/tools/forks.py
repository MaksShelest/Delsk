"""Одна последняя тысяча тиков после общей границы. Не перезаписывает исходные файлы."""
import os
import shutil
import sys
import subprocess
from pathlib import Path
from worlds import BASE,DLL
from e62_results import read,save
from e63_finish import measure
from e63_results import BUDGET

def finances(path):
    d=read(path/'economy-diagnostics.json')
    assert d['tick']==d['observedTicks']==6000
    w=[x for x in d['industrial']['windows'] if x['startTick']>=5000]
    assert len(w)==1 and w[0]['endTick']==6000
    grants=sum(x['minor'] for x in d['payments'] if x['reason'] in BUDGET and x['start']>=5000 and x['to'].startswith('actor-'))
    rows=w[0]['actors'].values()
    total=lambda k:sum(x[k] for x in rows)
    return dict(flow=total('incomeMinor')-total('spendingMinor')+total('investmentMinor')-grants,
                investment=total('investmentMinor'),capital=sum(x['capital']['totalMinor'] for x in d['participants']))

def fragment(folder):
    run=folder/'run'
    summ=read(run/'summary.json')
    return dict(world=summ['stateHash'],controller=summ['controllerStateHash'],
        **measure(run,5000,6000,1)['city'],**finances(run))

def study(root,out):
    evidence=[]
    for group,mode in [('T','D'),('T','K'),('U','K'),('H','K')]:
        src=root/(group+'D')
        folder=root/('fork-'+group+mode)
        folder.mkdir()
        for f in ('recovery.json','recovery.json.economy-t5000.json'):
            shutil.copyfile(src/f,folder/f)
        shutil.copytree(src/'recovery.json.parts',folder/'recovery.json.parts')
        cmd=['dotnet',root/'copy'/DLL,'--load',folder/'recovery.json','--ticks','6000',
            '--output',folder/'run','--research-human','algorithmic','--research-continue-after-victory','true',
            '--research-ballot','self','--compress-controller-turns','true','--indexed-history','true',
            '--progress','true','--host-profile','true','--economy-diagnostics','true','--economy-sample','true']
        with (folder/'log').open('w') as stream:
            subprocess.run(cmd,env=dict(os.environ,DELSK_COMMIT=BASE+'+'+mode,DELSK_WORKERS='2',
                DOTNET_PROCESSOR_COUNT='2',E6A2_MODE=mode),stdout=stream,stderr=subprocess.STDOUT,check=True)
        progress=read(folder/'run/run-progress.json')
        assert progress['startTick']==5000 and progress['tick']==6000 and progress['status']=='completed'
        assert read(folder/'run/manifest.json')['configHash']==read(src/'run/manifest.json')['configHash']
        initial=read(folder/'recovery.json.economy-t5000.json')
        base=fragment(src)
        fork=fragment(folder)
        if mode=='D':
            assert base==fork
        switches=[s for s in (folder/'log').read_text().splitlines() if s.startswith('A2,') and s.endswith(',True')]
        evidence.append(dict(source=src.name,mode=mode,start=5000,end=6000,startHash=initial['stateHash'],
                             base=base,continuation=fork,switches=switches))
        print(src.name,mode,len(switches),base['flow'],fork['flow'],flush=True)
        save(out/'forks.json',evidence)
if __name__=='__main__':
    study(*map(Path,sys.argv[1:]))

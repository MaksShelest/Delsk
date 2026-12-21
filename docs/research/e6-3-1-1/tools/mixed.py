"""Короткая проверка экспорта и версий на одном смешанном старте. В статистику не входит."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile
import json
from series import PLAN, DLL, read, save, sha, used

sys.path.insert(0,str(Path('scripts').resolve()))
from research_analysis import Snapshot,economic_package


def run(root):
    folder=root/'M1'
    n=1500
    assert used(root)+n<=PLAN['limit']
    revision=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
    folder.mkdir()
    save(folder/'game.json',dict(npcCount=5,difficulty='Medium',seed=17921))
    settings=read(Path('scenarios/baseline-controllers.json'))
    settings['generations']=dict(enumerate(['V2R6311','V1','V2','V2P631','V2R6311','V2'],1))
    save(folder/'controllers.json',settings)
    shutil.copytree(root/'profiles',folder/'profiles')
    cmd=['dotnet',DLL,'--script','baseline','--scenario',PLAN['scenario'],'--new-game',folder/'game.json',
         '--economy',folder/'profiles/real-v1-8.json','--ticks',str(n),'--controllers',folder/'controllers.json',
         '--research-human','algorithmic','--research-continue-after-victory','true','--research-ballot','self',
         '--compress-controller-turns','true','--indexed-history','true','--output',folder/'run',
         '--progress','true','--host-profile','true','--economy-diagnostics','true','--economy-sample','true',
         '--inspection-checkpoints','true','--checkpoint',folder/'recovery.json','--checkpoint-on-cancel','true',
         '--checkpoint-interval','1000']
    env=dict(os.environ,DELSK_COMMIT=revision,DELSK_WORKERS='2',DOTNET_PROCESSOR_COUNT='2')
    with (folder/'log').open('w') as stream:
        result=subprocess.run(cmd,env=env,stdout=stream,stderr=subprocess.STDOUT)
    save(folder/'cost.json',dict(revision=revision,spec=[17921,6,'mixed',n],exit=result.returncode,
                                  dlls={p.name:sha(p) for p in sorted(DLL.parent.glob('*.dll'))}))
    result.check_returncode()


def check(root,out):
    source=root/'M1/run'
    settings=read(source/'resolved-settings.json')
    kinds=[c['kind'] for c in settings['controllers']]
    assert kinds==['entrepreneur-v2-recovery-6311','utility-modular-v3','entrepreneur-v2',
                   'entrepreneur-v2-planning-631','entrepreneur-v2-recovery-6311','entrepreneur-v2']
    job=dict(id='city',attempt=1,arm='arm-0',status='succeeded',mode='algorithmic',
             seed=settings['seed'],ticks=settings['horizon'])
    with tempfile.TemporaryDirectory(dir=root) as work:
        folder=Path(work).resolve()
        shutil.copytree(source,folder/'runs/city/1')
        snap=Snapshot(folder,dict(job=job,plan=dict(scenario='long_tract_v3'),id='recovery'),1)
        with (root/'mixed.zip').open('wb') as stream:
            economic_package(snap,stream)
        with zipfile.ZipFile(root/'mixed.zip') as package:
            assert package.testzip() is None
            report=package.read('report.md').decode('utf-8-sig')
            for name in ('коррекция E6.3.1.1','планирование E6.3.1','V2 · E6.3','V1'):
                assert name in report,name
            actual=json.loads(package.read('settings.json'))['controllers']
            assert [x['kind'] for x in actual]==kinds
            assert [x['version'] for x in actual]==[x['version'] for x in settings['controllers']]
    cost=read(root/'M1/cost.json')
    save(out/'mixed.json',dict(**cost,kinds=kinds,files={n:sha(source/n) for n in
        ('commands.jsonl','events.jsonl','controllers.json','resolved-settings.json')},
        stateHash=read(source/'summary.json')['stateHash'],zipChecked=True))
    print(kinds,used(root))


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    if sys.argv[2]=='run': run(root)
    else: check(root,Path(sys.argv[2]))

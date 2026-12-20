"""Последовательный запуск E6.3.1 из корня репозитория."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

DOC=Path(__file__).resolve().parents[1]
PLAN=json.loads((DOC/'data/design.json').read_text())
DLL=Path('src/Research.Runner/bin/Release/net10.0/Research.Runner.dll')
STUDY=Path('tools/E631Study/bin/Release/net10.0/E631Study.dll')


def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def read(file):
    return json.loads(file.read_bytes())


def save(file, value):
    file.write_text(json.dumps(value, indent=2, ensure_ascii=False)+'\n')


def used(root):
    # Все каталоги попыток сохраняются. Сбой Runner без отчёта резервирует полный прогон.
    pairs=sum(read(p)['cost'] for p in root.glob('pairs/*/cost.json'))
    again=sum(read(p)['cost'] for p in root.glob('recheck/*/cost.json'))
    return pairs+again+sum(1500 if p.parent.name.startswith('M') else PLAN['ticks'] for p in root.glob('??/game.json'))


def world(root,key,revision):
    mixed=key.startswith('M')
    spec=(17921,6) if mixed else PLAN['sets'][key[0]]
    ticks=1500 if mixed else PLAN['ticks']
    seed,n=spec
    g='mixed' if mixed else PLAN['policies'][key[-1]]
    dll=root/'copy'/DLL if key[-1]=='F' else DLL
    if key[-1]=='F':
        revision=PLAN['control']+'+F'
    assert dll.is_file()
    folder=root/key
    folder.mkdir()
    game=folder/'game.json'
    save(game,dict(npcCount=n-1,difficulty=PLAN['difficulty'],seed=seed))
    profiles=folder/'profiles'
    shutil.copytree(root/'profiles',profiles)
    cmd=['dotnet',dll,'--script','baseline','--scenario',PLAN['scenario'],'--new-game',game,
         '--economy',profiles/'real-v1-8.json','--ticks',str(ticks)]
    if g!='V1':
        cfg=read(Path('scenarios/baseline-controllers.json'))
        cfg['generations']={str(i):g for i in range(1,n+1)}
        if mixed:
            cfg['generations']={str(i):'V2P631' if i%2==int(key[-1]) else 'V2' for i in range(1,n+1)}
        save(folder/'controllers.json',cfg)
        cmd+=['--controllers',folder/'controllers.json']
    cmd+=['--research-human','algorithmic','--research-continue-after-victory','true','--research-ballot','self',
          '--compress-controller-turns','true','--indexed-history','true','--output',folder/'run',
          '--progress','true','--host-profile','true','--economy-diagnostics','true','--economy-sample','true',
          '--inspection-checkpoints','true','--checkpoint',folder/'recovery.json','--checkpoint-on-cancel','true',
          '--checkpoint-interval','1000']
    env=dict(os.environ,DELSK_COMMIT=revision,E6A2_MODE=key[-1])
    meta=dict(revision=revision,spec=[seed,n,g,ticks],dlls={p.name:sha(p) for p in sorted(dll.parent.glob('*.dll'))})
    start=time.monotonic()
    with (folder/'log').open('w') as stream:
        process=subprocess.Popen(cmd,env=env,stdout=stream,stderr=subprocess.STDOUT)
        peak=0
        while process.poll() is None:
            try:
                line=Path(f'/proc/{process.pid}/status').read_text().split('VmHWM:')[1]
                peak=max(peak,int(line.split()[0]))
            except (FileNotFoundError,IndexError):
                pass
            time.sleep(.25)
    meta.update(peakKiB=peak or None,seconds=round(time.monotonic()-start,3),exit=process.returncode)
    save(folder/'cost.json',meta)
    print(key,meta['seconds'],peak,process.returncode,flush=True)
    if process.returncode:
        raise SystemExit((folder/'log').read_text()[-1500:])
    if key=='TB':
        control=read(DOC.parent/'e6-a2/data/manifest.json')['runs'][key]
        for name,value in control['files'].items():
            assert sha(folder/'run'/name)==value,name


def main(root,mode):
    root=root.resolve()
    os.environ.update(DELSK_WORKERS='2',DOTNET_PROCESSOR_COUNT='2')
    version=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
    subprocess.run(['git','diff','--exit-code','HEAD','--','src','config','scenarios','tools/E631Study'],check=True)
    profiles=root/'profiles'
    if not profiles.exists():
        subprocess.run(['dotnet',DLL,'--export-i6c8-profiles','config/vnext/economy.i4-mobile-equipment.json',profiles],check=True)
    shutil.copy('config/vnext/balance.b1.json',profiles)
    profile=profiles/'real-v1-8.json'
    if mode=='pairs':
        root.mkdir(exist_ok=True,parents=True)
        save(root/'pair-version.json',dict(revision=version,dll=sha(STUDY),economy=sha(profile),design=sha(DOC/'data/design.json')))
        for seed,window in PLAN['pairs']:
            path=root/'pairs'/str(seed)
            if (path/'result.json').exists():
                continue
            assert used(root)+PLAN['prefix']+PLAN['maxReplay']+2*window<=PLAN['limit']
            subprocess.run(['dotnet',STUDY,profile,str(seed),str(window),path],check=True)
            print(seed,read(path/'cost.json'),used(root),flush=True)
    elif mode=='recheck':
        save(root/'recheck-version.json',dict(revision=version,dll=sha(STUDY),economy=sha(profile)))
        for seed,window in PLAN['pairs']:
            path=root/'recheck'/str(seed)
            old=root/'pairs'/str(seed)/'prediction.json'
            if not old.exists() or (path/'checked.json').exists():
                continue
            assert used(root)+read(old)['tick']+1+PLAN['ticks']*len(PLAN['runs'])<=PLAN['limit']
            subprocess.run(['dotnet',STUDY,profile,str(seed),str(window),path,old],check=True)
            print(seed,read(path/'cost.json'),used(root),flush=True)
    elif mode=='worlds':
        assert all((root/'pairs'/str(s)/'result.json').exists() for s,_ in PLAN['pairs'])
        for key in PLAN['runs']:
            if (root/key/'cost.json').exists():
                assert read(root/key/'cost.json')['exit']==0
                continue
            if used(root)+PLAN['ticks']>PLAN['limit']:
                raise SystemExit('Остаток бюджета меньше длины мира')
            world(root,key,version)
        if used(root)+3000<=PLAN['limit'] and not (root/'M1').exists():
            for key in ('M1','M0'):
                world(root,key,version)
    else:
        raise ValueError(mode)


if __name__=='__main__':
    main(Path(sys.argv[1]),sys.argv[2])

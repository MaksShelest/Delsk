"""Эксперимент E6.10. Запуск из корня проекта после сборки Research.Runner в Release."""
import argparse, hashlib, json, os, shutil, subprocess, threading, time
from pathlib import Path


def save(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')


def sha(file):
    digest = hashlib.sha256()
    with file.open('rb') as f:
        while block := f.read(1024 * 1024):
            digest.update(block)
    return digest.hexdigest()


def watch(folder, done):
    """Сохраняем только снимок движения до ротации сопутствующего файла."""
    while True:
        for path in folder.glob("recovery.json.economy-t*.json"):
            dest = folder/("motion-"+path.stem.split("-t")[-1]+".json")
            if dest.exists():
                continue
            try:
                view = json.loads(path.read_bytes())
            except (FileNotFoundError,json.JSONDecodeError):
                continue
            save(dest, {key:view[key] for key in ("tick","stateHash","movement")})
        if done.is_set():
            return
        done.wait(20)


def play(a):
    dll = a.dll.resolve()
    folder = a.out.resolve()
    folder.mkdir(parents=True)
    profile = folder/'profiles'
    cmd = ['dotnet', dll, '--script', 'baseline']
    if a.load is None:
        subprocess.run(['dotnet', dll, '--export-i6c8-profiles', 'config/vnext/economy.i4-mobile-equipment.json', profile, *([a.profile] if getattr(a,'one_profile',False) else [])],check=True)
        shutil.copy('config/vnext/balance.b1.json',profile)
        controllers = json.loads(Path('scenarios/baseline-controllers.json').read_bytes())
        actors = list(map(str,range(1,a.owners+1)))
        controllers.update(finalTick=a.ticks, generations=dict.fromkeys(actors,a.policy),
                           marketStyles=dict.fromkeys(actors,'standard'), commerce=dict(direct=True,preorders=True))
        if getattr(a,'policy',None)=='V14':
            controllers['cityStrategy']=a.variant
        if getattr(a,'policy',None)=='V15':
            controllers['efficiencyStage']=a.variant
        if a.stage:
            if a.policy!='V13':
                raise ValueError('Укажите --policy V13 для поэтапной проверки')
            controllers['businessStage']=a.stage
        save(folder/'controllers.json',controllers)
        save(folder/'game.json',dict(seed=a.seed, npcCount=a.owners-1, difficulty='Medium', specializationMode='economic',
              maximumSupportPercent=120, commerceVersion=1, movementSpeedMultiplier=getattr(a,'speed',1)))
        if getattr(a,'profile','').startswith('real-v1-23') or getattr(a,'profile','') in ('real-v1-18','real-v1-19','real-v1-20','real-v1-21','real-v1-22'):
            save(folder/'game.json',dict(json.loads((folder/'game.json').read_bytes()),cityTrial=a.city))
        if a.owners==3:
            save(folder/'game.json',dict(json.loads((folder/'game.json').read_bytes()),researchPopulation=200))
        if a.legacy:
            game = folder/'game.json'
            save(game,dict(json.loads(game.read_bytes()),dynamicCollisions=True))
        cmd += ['--scenario','scenarios/vnext/long-tract-v3.json','--new-game',folder/'game.json',
                '--economy',profile/(getattr(a,'profile','real-v1-17')+'.json'),'--controllers',folder/'controllers.json']
    else:
        cmd += ['--load',a.load.resolve(),'--recovery-seed',a.seed]
    cmd += ['--ticks',a.ticks,'--research-human','algorithmic','--research-continue-after-victory','true',
            '--research-ballot','self','--compress-controller-turns','true','--indexed-history','true',
            '--output',folder/'run','--progress','true','--host-profile',getattr(a,'host_profile','true'),'--economy-diagnostics','true',
            '--economy-sample','true','--inspection-checkpoints','false','--research-mode',a.mode]
    if a.interval:
        cmd += ['--checkpoint',folder/'recovery.json','--checkpoint-on-cancel','true','--checkpoint-interval',a.interval]
    cmd = list(map(str,cmd)) + a.extra
    meta = dict(command=cmd, revision=a.revision, dlls={f.name:sha(f) for f in sorted(dll.parent.glob('*.dll'))})
    save(folder/'cost.json',meta)
    done = threading.Event()
    observer = threading.Thread(target=watch,args=(folder,done),daemon=True)
    if a.interval:
        observer.start()
    start = time.monotonic()
    with (folder/'log').open('w') as stream:
        child = subprocess.Popen(cmd,stdout=stream,stderr=subprocess.STDOUT)
        _,status,usage = os.wait4(child.pid,0)
        child.returncode = os.waitstatus_to_exitcode(status)
        meta.update(cpu=round(usage.ru_utime+usage.ru_stime,3),rssKiB=usage.ru_maxrss,
                    seconds=round(time.monotonic()-start,3),exit=child.returncode)
    if a.interval:
        done.set()
        observer.join()
    save(folder/'cost.json',meta)
    print((folder/'log').read_text()[-1200:])
    raise SystemExit(child.returncode)


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('out',type=Path)
    p.add_argument('--dll',type=Path,default=Path('src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'))
    p.add_argument('--owners',type=int,default=11)
    p.add_argument('--policy',choices=['V12','V13'],default='V12')
    p.add_argument('--stage',choices=['B','C','D','E','F','G'])
    p.add_argument('--seed',type=int,default=42)
    p.add_argument('--ticks',type=int,default=70000)
    p.add_argument('--interval',type=int,default=10000)
    p.add_argument('--load',type=Path)
    p.add_argument('--revision',default='unknown')
    p.add_argument('--legacy',action='store_true')
    p.add_argument('--mode',choices=['fast','scientific'],default='fast')
    options,options.extra=p.parse_known_args()
    play(options)

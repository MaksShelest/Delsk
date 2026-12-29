"""Ограниченная очередь, один каталог на мир. Выполнение из корня репозитория."""
import argparse, csv, hashlib, json, os, shutil, subprocess, sys, time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
DOC=Path(__file__).resolve().parent
sys.path.insert(0,str(DOC.parent/'e6-7-9'))
from matrix import prepare, command, run

SEEDS=(42,100,101,137,211)
def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def play(args, key):
    arm, seed, length, mode, *extra = key.split('-')
    folder=args.out/key
    if folder.exists():
        if (folder/'cost.json').exists() and run.read(folder/'cost.json').get('exit')==0:
            print('kept',key,flush=True)
            return True
        print('incomplete',key,flush=True)
        return False
    folder.mkdir()
    cmd=command(folder,'C',int(seed),int(length),10)
    path=folder/'controllers.json'
    cfg=run.read(path)
    generation={'R':'V9','M':'V9','A':'V9','P':'V9E','L':'V9E','T':'V9E','U':'V9E'}.get(arm,'V9'+arm)
    cfg['generations']=dict.fromkeys(cfg['generations'],generation)
    run.save(path,cfg)
    profile=args.out/'profiles'/({'R':'real-v1-14','M':'matched','L':'live','T':'static','U':'mobile'}.get(arm,'real-v1-15-supply')+'.json')
    if arm=='P':
        game=folder/'game.json'
        run.save(game,dict(run.read(game),preparedSupply=True))
    cmd[cmd.index('--economy')+1]=profile
    if extra:
        cmd[cmd.index('--scenario')+1]=Path('scenarios/vnext')/('-'.join(extra)+'.json')
    if int(length)>6000:
        cmd[cmd.index('--checkpoint-interval')+1]='4000'
        cmd[cmd.index('--inspection-checkpoints')+1]='false'
    cmd+=['--research-mode',mode]
    meta=dict(command=list(map(str,cmd)),profile=sha(profile),dlls={p.name:sha(p) for p in sorted(run.DLL.parent.glob('*.dll'))})
    run.save(folder/'cost.json',meta)
    start=time.monotonic()
    with (folder/'log').open('w') as stream:
        child=subprocess.Popen(cmd,stdout=stream,stderr=subprocess.STDOUT)
        _,status,usage=os.wait4(child.pid,0)
        child.returncode=os.waitstatus_to_exitcode(status)
        meta.update(cpu=round(usage.ru_utime+usage.ru_stime,3),rssKiB=usage.ru_maxrss)
    meta.update(seconds=round(time.monotonic()-start,3),exit=child.returncode)
    run.save(folder/'cost.json',meta)
    print(key,meta['seconds'],child.returncode,flush=True)
    if child.returncode:
        print((folder/'log').read_text()[-950:],flush=True)
    return not child.returncode

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('cases',nargs='*')
    parser.add_argument('--jobs',type=int,choices=(1,2,3),default=2)
    args=parser.parse_args()
    args.out=args.out.resolve()
    args.out.mkdir(exist_ok=True,parents=True)
    os.environ.setdefault('DELSK_COMMIT',subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip())
    if not (args.out/'profiles').exists():
        prepare(args.out)
    for code,mode in [('T','static'),('U','mobile')]:
        target=args.out/f'profiles/{mode}.json'
        if any(k.startswith(code+'-') for k in args.cases) and not target.exists():
            profile=run.read(args.out/'profiles/real-v1-15-supply.json')
            industry=profile['world']['rules']['industry']
            industry.update(remotePercent=94,remoteRate=200)
            industry['city']['policy']['dynamicEmployment']=code=='U'
            run.save(target,profile)
            subprocess.run(['dotnet',run.DLL,'--refresh-projection-hash',target,target],check=True)
    if any(k.startswith('L-') for k in args.cases):
        target=args.out/'profiles/live.json'
        if not target.exists():
            profile=run.read(args.out/'profiles/real-v1-15-supply.json')
            profile['world']['rules']['industry']['city']['policy'].update(
                migration=True,dynamicEmployment=True,contracts='Recovery')
            run.save(target,profile)
            subprocess.run(['dotnet',run.DLL,'--refresh-projection-hash',target,target],check=True)
    def one(case):
        try:
            return play(args,case)
        except Exception as e:
            print(case,repr(e),flush=True)
            return False
    cases=args.cases or [f'{arm}-{seed}-6000-fast' for seed in SEEDS for arm in 'RAEP']
    with ThreadPoolExecutor(max_workers=args.jobs) as pool:
        results=list(pool.map(one,cases))
    if not all(results):
        raise SystemExit(1)
if __name__=='__main__':
    main()

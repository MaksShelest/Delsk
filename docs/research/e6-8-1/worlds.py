"""Ограниченная очередь, один каталог на мир. Выполнение из корня репозитория."""
import argparse, csv, hashlib, json, os, shutil, subprocess, sys, time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
DOC=Path(__file__).resolve().parent
sys.path.insert(0,str(DOC.parent/'e6-7-9'))
from matrix import prepare, command, run

SEEDS=(42,100,101,137,211)
TRIALS={'D':(150,8000),'E':(170,7000),'F':(170,5882),'G':(170,10000),'J':(150,6667),'K':(150,10000)}
def options(arm):
    if arm not in 'ABCDEFGHIJKL':
        raise ValueError(arm)
    result={'movementSpeedMultiplier':1 if arm in 'AB' else 1.1 if arm=='L' else 1.2}
    if arm in TRIALS:
        t,w=TRIALS[arm]
        result['productionTrial']=dict(durationPercent=t,wageBasisPoints=w)
    if arm in 'HI':
        result['preparedSupply']=True
    return result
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
    generation={'A':'V9E','I':'V10Plan'}.get(arm,'V10')
    cfg['generations']=dict.fromkeys(cfg['generations'],generation)
    run.save(path,cfg)
    profile=args.out/'profiles/real-v1-15-supply.json'
    game=folder/'game.json'
    run.save(game,dict(run.read(game),**options(arm)))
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
    def one(case):
        try:
            return play(args,case)
        except Exception as e:
            print(case,repr(e),flush=True)
            return False
    cases=args.cases or [f'{arm}-{seed}-6000-fast' for seed in SEEDS for arm in 'BCDEFGHIJK']
    with ThreadPoolExecutor(max_workers=args.jobs) as pool:
        results=list(pool.map(one,cases))
    if not all(results):
        raise SystemExit(1)
if __name__=='__main__':
    main()

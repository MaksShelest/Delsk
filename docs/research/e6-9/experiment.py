"""Матрица E6.9. Сохраняет входы и протокол wait4 в отдельном каталоге каждого города."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import subprocess
import sys
import time

DOC = Path(__file__).resolve().parent
sys.path.insert(0,str(DOC.parent/'e6-8-1'))
from worlds import run, prepare, command, sha

ARMS = {
    'A': None,
    'W': dict(delegatePurchases=False, delegateFleet=False, invest=False),
    'K': dict(delegateFleet=False, invest=False),
    'B': dict(delegatePurchases=False, delegateFleet=False, invest=False),
    'C': dict(invest=False),
    'D': {},
    'E': dict(sharedMarket=True),
    'F': dict(sharedMarket=True, importPercent=68),
    'G': dict(sharedMarket=True, importPercent=45),
    'S': dict(sharedMarket=True, importPercent=30),
    'R': dict(sharedMarket=True, regionalMinor=175),
    'T': dict(sharedMarket=True, components=True),
    'H': dict(sharedMarket=True, regionalMinor=175, components=True),
    'I': dict(sharedMarket=True, regionalMinor=175, components=True),
    'J': dict(sharedMarket=True, regionalMinor=175, components=True),
    'N': dict(sharedMarket=True, regionalMinor=175, components=True, invest=False),
    'P': {},
}

def profiles(out,arms):
    if not (out/'profiles').exists():
        prepare(out)
    for arm in sorted(set(arms)):
        if arm=='A':
            continue
        entry=out/'profiles'/f'{arm}.json'
        cfg=run.read(out/'profiles/real-v1-16.json')
        rules=cfg['world']['rules']['industry']['supply']['living']
        rules.update(ARMS[arm])
        if entry.exists():
            assert run.read(entry)['world']==cfg['world']
            continue
        run.save(entry,cfg)
        subprocess.run(['dotnet',run.DLL,'--refresh-projection-hash',entry,entry],check=True)

def play(pair):
    out,key=pair
    arm,seed,length,mode=key.split('-')
    folder=out/key
    folder.mkdir()
    cmd=command(folder,'C',int(seed),int(length),10)
    path=folder/'controllers.json'
    cfg=run.read(path)
    cfg['generations']=dict.fromkeys(cfg['generations'],'V10' if arm in ('A','W') else 'V11')
    run.save(path,cfg)
    game=folder/'game.json'
    cfg=dict(run.read(game),movementSpeedMultiplier=1.2)
    if arm=='P':
        cfg['preparedSupply']=True
    run.save(game,cfg)
    profile=out/'profiles'/('real-v1-15-supply.json' if arm=='A' else arm+'.json')
    cmd[cmd.index('--economy')+1]=profile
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
        print((folder/'log').read_text()[-1250:],flush=True)
    return not child.returncode

if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('cases',nargs='+')
    parser.add_argument('--jobs',type=int,choices=(1,2,3,4),default=2)
    args=parser.parse_args()
    out=args.out.resolve()
    out.mkdir(exist_ok=True,parents=True)
    os.environ.setdefault('DELSK_COMMIT',subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip())
    profiles(out,[key[0] for key in args.cases])
    with ThreadPoolExecutor(max_workers=args.jobs) as pool:
        results=list(pool.map(play,[(out,key) for key in args.cases]))
    if not all(results):
        raise SystemExit(1)

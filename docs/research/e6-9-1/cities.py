"""Матрица E6.9.1. Сохраняет входы и протокол wait4 в отдельном каталоге каждого города."""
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

ARMS = {'A':'real-v1-15-supply', 'B':'real-v1-16', 'C':'real-v1-16', 'D':'real-v1-16',
        'E':'real-v1-17', 'F':'real-v1-17', 'G':'real-v1-17-p2','H':'real-v1-17-h',
        'U':'real-v1-17','T':'real-v1-17','S':'real-v1-17','I':'real-v1-17','R':'real-v1-17','K':'real-v1-17-p1','L':'real-v1-17-p3'}

def profiles(out,arms):
    if not (out/'profiles').exists():
        prepare(out)
    for arm in sorted(set(arms)):
        if arm not in ('B','C','D'):
            continue
        entry=out/'profiles'/f'{arm}.json'
        cfg=run.read(out/'profiles/real-v1-16.json')
        rules=cfg['world']['rules']['industry']['supply']['living']
        rules.update(sharedMarket=True, regionalMinor=175, components=True, invest=arm!='C')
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
    generation='V10' if arm=='A' else 'V11' if arm in 'BCE' else 'V12'
    cfg['generations']=dict.fromkeys(cfg['generations'],generation)
    if arm in ('T','U'):cfg['commerce']['announcedRetail']=True
    if arm=='S':cfg['commerce']['specialize']=True
    if arm=='R':cfg['commerce']['limitSurplus']=True
    game=folder/'game.json'
    setup=dict(run.read(game),movementSpeedMultiplier=1.2)
    if args.prepared:
        setup.update(preparedSupply=True)
    if args.owners:
        n=args.owners
        setup.pop('specializationRoster')
        setup.update(npcCount=n-1,researchPopulation=20*n if args.proportional else 200)
        cfg['npcs']=[dict(cfg['npcs'][i%len(cfg['npcs'])],actorId=i+2) for i in range(n-1)]
        for field in ('generations','marketStyles'):
            cfg[field]={str(i+1):cfg[field]['1'] for i in range(n)}
    run.save(path,cfg)
    run.save(game,setup)
    profile=out/'profiles'/((arm if arm in 'BCD' else ARMS[arm])+'.json')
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
    parser.add_argument('--owners',type=int,choices=(3,5,10,15))
    parser.add_argument('--prepared',action='store_true')
    parser.add_argument('--proportional',action='store_true')
    args=parser.parse_args()
    out=args.out.resolve()
    out.mkdir(exist_ok=True,parents=True)
    os.environ.setdefault('DELSK_COMMIT',subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip())
    profiles(out,[key[0] for key in args.cases])
    with ThreadPoolExecutor(max_workers=args.jobs) as pool:
        results=list(pool.map(play,[(out,key) for key in args.cases]))
    if not all(results):
        raise SystemExit(1)

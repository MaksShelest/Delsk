"""Запуски двух неизменяемых копий Release Runner. Порядок задаётся явно."""
from pathlib import Path
import json
import os
import subprocess
import sys
import time
import shutil
import hashlib

DOC=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(DOC.parent/'e6-7-3/tools'))
from city import run,command
cases={'C':('C',42,'V8',6000),'D':('D',42,'V8',6000),'A':('A',41719,'V8',6000),
       'V7':('A',73129,'V7',4000),'V6':('A',42,'V6',4000),'V5':('A',93047,'V5',4000)}
def record(root,key):
    version,case,*mode=key.split('-')
    arm,seed,npc,horizon=cases[case]
    directory=root/key
    directory.mkdir()
    dll=root.parent/version/'Research.Runner.dll'
    assert dll.exists()
    run.DLL=dll
    profiles=root/'profiles'
    if not profiles.exists():
        subprocess.run(['dotnet',dll,'--export-i6c8-profiles',run.CFG/'economy.i4-mobile-equipment.json',profiles],check=True)
        shutil.copy(run.CFG/'balance.b1.json',profiles)
    if mode and mode[0]=='resume':
        origin=root/(version+'-'+case)
        slot=origin/'recovery.json'
        start=json.loads((origin/'run/recovery-times.jsonl').read_text().splitlines()[-1])['tick']
        cmd=['dotnet',dll,'--script','baseline','--load',slot,'--ticks',str(horizon),'--recovery-seed',str(seed),
             '--output',directory/'run','--research-human','algorithmic','--research-continue-after-victory','true',
             '--research-ballot','self','--compress-controller-turns','true','--indexed-history','true',
             '--progress','true','--host-profile','true','--economy-diagnostics','true','--economy-sample','true']
    else:
        start=0
        if mode and mode[0]=='warm':horizon=400
        cmd=command(directory,arm,seed,horizon,10)
        file=directory/'controllers.json'
        c=run.read(file)
        c['generations']={i:npc for i in c['generations']}
        if npc in ('V5','V6'):cmd[cmd.index('--economy')+1]=profiles/'real-v1-10.json'
        if npc=='V5':
            del c['commerce']
            game=directory/'game.json'
            g=run.read(game)
            del g['commerceVersion']
            run.save(game,g)
        run.save(file,c)
    ticks=horizon-start
    charged=sum(run.read(p)['ticks'] for p in root.glob('*/cost.json'))
    assert 0<ticks<=7000 and charged+ticks<=120000
    meta={'ticks':ticks,'seed':seed,'npc':npc,'dlls':{f.name:hashlib.sha256(f.read_bytes()).hexdigest() for f in sorted(dll.parent.glob('*.dll'))}}
    run.save(directory/'cost.json',meta)
    startTime=time.monotonic()
    with (directory/'log').open('w') as log:
        proc=subprocess.Popen(cmd,stdout=log,stderr=subprocess.STDOUT,env=dict(os.environ,DOTNET_PROCESSOR_COUNT='2',DELSK_WORKERS='2'))
        peak=0
        physical={}
        while proc.poll() is None:
            try:
                status=Path('/proc')/str(proc.pid)
                peak=max(peak,int((status/'status').read_text().split('VmHWM:')[1].split()[0]))
                physical={k:int(v) for k,v in (line.split(':') for line in (status/'io').read_text().splitlines())}
            except (OSError,IndexError):pass
            time.sleep(.2)
    meta.update(peakKiB=peak,io=physical,seconds=round(time.monotonic()-startTime,3),exit=proc.returncode)
    run.save(directory/'cost.json',meta)
    print(key,meta['seconds'],peak,proc.returncode,flush=True)
    if proc.returncode:raise SystemExit((directory/'log').read_text()[-1200:])
if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    root.mkdir(exist_ok=True,parents=True)
    for key in sys.argv[2:]:record(root,key)

"""Продолжение из последней атомарной точки в новый каталог. Исходный мир сохраняется."""
import argparse
import os, shutil, subprocess, time
from pathlib import Path
from worlds import run, sha

def resume(source,target,ticks):
    if target.exists():
        raise ValueError(f'Каталог уже занят {target}')
    _,seed,original,mode,*_=source.name.split('-')
    total=ticks or int(original)
    cmd=['dotnet',run.DLL,'--script','baseline','--load',source/'recovery.json','--ticks',str(total),
         '--recovery-seed',seed,'--output',target/'run','--research-human','algorithmic',
         '--research-continue-after-victory','true','--research-ballot','self',
         '--compress-controller-turns','true','--indexed-history','true','--progress','true',
         '--host-profile','true','--economy-diagnostics','true','--economy-sample','true',
         '--research-mode',mode,'--checkpoint',target/'recovery.json','--checkpoint-on-cancel','true',
         '--checkpoint-interval','3000']
    target.mkdir(parents=True)
    for name in ('game.json','controllers.json'):
        shutil.copyfile(source/name,target/name)
    prior=run.read(source/'cost.json') if (source/'cost.json').exists() else {'profile':None}
    metadata=dict(profile=prior['profile'],command=list(map(str,cmd)),source=source.name,
                  origin=sha(source/'recovery.json'),dlls={p.name:sha(p) for p in sorted(run.DLL.parent.glob('*.dll'))})
    run.save(target/'cost.json',metadata)
    start=time.monotonic()
    child=subprocess.Popen(cmd)
    _,status,usage=os.wait4(child.pid,0)
    child.returncode=os.waitstatus_to_exitcode(status)
    metadata.update(cpu=round(usage.ru_utime+usage.ru_stime,3),rssKiB=usage.ru_maxrss,
        seconds=round(time.monotonic()-start,3),exit=child.returncode)
    run.save(target/'cost.json',metadata)
    if child.returncode:
        raise subprocess.CalledProcessError(child.returncode,cmd)
    actual=run.read(target/'run/summary.json')
    assert actual['tick']==total and actual['status']=='succeeded'
    if (source/'run/summary.json').exists() and total==int(original):
        expected=run.read(source/'run/summary.json')
        for field in ('stateHash','controllerStateHash','flows','accounts','tick'):
            assert actual[field]==expected[field],field
        print('Повтор совпал',actual['stateHash'])

if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('source',type=Path)
    parser.add_argument('target',type=Path)
    parser.add_argument('--ticks',type=int)
    args=parser.parse_args()
    resume(args.source.resolve(),args.target.resolve(),args.ticks)

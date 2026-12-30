"""Возобновляемая последовательность независимых опытов. Linux, один процесс на каталог."""
import argparse
import fcntl
import json
from pathlib import Path
import subprocess
import sys
import run

HERE=Path(__file__).resolve().parent


def read(path):
    return json.loads(path.read_bytes())


def execute(root,dll,name,arguments):
    base=root/name
    base.mkdir(exist_ok=True)
    spec=base/'spec.json'
    inputs=['config/vnext/economy.i4-mobile-equipment.json','config/vnext/balance.b1.json',
            'scenarios/baseline-controllers.json','scenarios/vnext/long-tract-v3.json']
    check=dict(args=arguments,files={str(p):run.bench.sha(p) for p in map(Path,inputs)},
               dlls={p.name:run.bench.sha(p) for p in sorted(dll.parent.glob('*.dll'))},
               launcher=run.bench.sha(HERE/'run.py'),bench=run.bench.sha(Path(run.bench.__file__)))
    if not spec.exists():
        run.bench.save(spec,check)
    if read(spec)!=check:
        raise ValueError(f'{name}: изменены аргументы, входы или программа. Нужен новый каталог')
    attempts=sorted(base.glob('attempt-*'))
    checkpoint=None
    for attempt in reversed(attempts):
        target=attempt/name
        meta=target/'cost.json'
        if meta.exists() and read(meta).get('exit')==0:
            summary=read(target/'run/summary.json')
            if summary['status']=='succeeded' and summary['tick']==int(arguments[arguments.index('--ticks')+1]):
                print('Готово',target,flush=True)
                return
        if checkpoint is None and (target/'recovery.json').is_file():
            checkpoint=target/'recovery.json'
    out=base/f'attempt-{len(attempts)+1:04}'/name
    cmd=[sys.executable,HERE/'run.py',out,'--dll',dll,*arguments]
    if checkpoint:
        cmd.extend(['--load',checkpoint])
    print('Запуск',out,'из',checkpoint or 'нового мира',flush=True)
    subprocess.run(cmd,check=True)
    print('Готово',out,flush=True)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('out',type=Path)
    parser.add_argument('names',nargs='+')
    parser.add_argument('--dll',type=Path)
    args=parser.parse_args()
    isolated={'outlet42','arrival42','pickup42','site42','batch42','notice42'}
    if isolated.intersection(args.names) and (len(args.names)!=1 or args.dll is None):
        parser.error('Для архивного опыта нужен отдельный запуск с явной --dll из JOURNAL.md')
    if args.dll is None:
        args.dll=Path('src/Research.Runner/bin/Release/net10.0/Research.Runner.dll')
    args.out.mkdir(exist_ok=True,parents=True)
    worlds=read(HERE/'series.json')
    with (args.out/'series.lock').open('a') as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        for name in args.names:
            execute(args.out,args.dll.resolve(),name,worlds[name].split())


if __name__=='__main__':
    main()

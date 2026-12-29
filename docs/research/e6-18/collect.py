"""Последовательно сверить и обновить только завершённые миры серии из заданного каталога."""
from pathlib import Path
import argparse
import json
import subprocess
import sys

HERE=Path(__file__).resolve().parent


def read(path):
    return json.loads(path.read_bytes())


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder',type=Path)
    parser.add_argument('names',nargs='+')
    opts=parser.parse_args()
    worlds=read(HERE/'series.json')
    paths=[]
    targets={name:[] for name in opts.names}
    for path in opts.folder.rglob('cost.json'):
        name=path.parent.name
        if name not in targets or read(path).get('exit')!=0:
            continue
        run=path.parent/'run'
        summary=read(run/'summary.json')
        if summary['status']!='succeeded':
            continue
        args=worlds[name].split()
        if summary['tick']!=int(args[args.index('--ticks')+1]):
            raise ValueError(f'{path} не достиг требуемого горизонта')
        targets[name].append(path.parent)
    for name,results in targets.items():
        if len(results)!=1:
            raise ValueError(f'{name} требует одну оконченную попытку, получено {len(results)}')
        paths.append(results[0])
    for script in ('measure.py','signals.py','details.py','check.py'):
        subprocess.run([sys.executable,HERE/script,*(paths if script!='check.py' else [])],check=True)


if __name__=='__main__':
    main()

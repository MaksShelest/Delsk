"""Запуск формы E6.10 через очередь лаборатории с сохранением срезов для study.py."""
import argparse
import json
import sys
import time
from pathlib import Path

from bench import save

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(Path.cwd() / 'scripts'))
from research_lab import Lab
from research_lab_launch import prepare, runner_build


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('out', type=Path, help='Новый каталог, например /tmp/I42')
    args = parser.parse_args()
    dest = args.out.resolve()
    dest.mkdir(parents=True)
    workspace = dest/'lab'
    prepare(workspace)
    stamp = runner_build(workspace)
    if stamp['reason'] != 'verified':
        raise RuntimeError(f'Нет подтверждённой сборки лаборатории: {stamp["reason"]}')
    lab = Lab(workspace, interactive=True)
    plan = json.loads((HERE/'lab.json').read_bytes())
    key = lab.enqueue(plan)
    job = next(row for row in lab.series if row['id'] == key)['jobs'][0]
    folder = workspace/key/'runs'/job['id']/'1'
    started = time.monotonic()
    lab.start()
    while lab.thread and lab.thread.is_alive():
        lab.thread.join(10)
        for f in folder.parent.glob('1-world.save.json.economy-t*.json'):
            out = dest/('motion-'+f.stem.split('-t')[-1]+'.json')
            if not out.exists():
                try:
                    snapshot = json.loads(f.read_bytes())
                except (FileNotFoundError, json.JSONDecodeError):
                    continue
                save(out, {k:snapshot[k] for k in ('tick','stateHash','movement')})
    seconds = time.monotonic() - started
    if job['status'] != 'succeeded' or not (folder/'summary.json').exists():
        raise RuntimeError((job['status'], job.get('error')))
    progress = json.loads((folder/'run-progress.json').read_bytes())
    resources = json.loads((folder/'resources.json').read_bytes())
    save(dest/'cost.json', dict(revision=stamp['commit'],seconds=round(seconds,3),
        cpu=round(progress['cpuSeconds'],3),rssKiB=progress['peakWorkingSetBytes']//1024,
        exit=0 if progress['tick']==plan['ticks'] else 1,dlls=resources['binaries']))
    (dest/'run').symlink_to(folder.relative_to(dest), target_is_directory=True)
    print(folder)


if __name__ == '__main__':
    main()

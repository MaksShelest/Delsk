"""Сформировать экономический ZIP для каталога CLI Runner тем же путём, что и в лаборатории."""
import argparse
import json
from pathlib import Path
import tempfile
import zipfile

from research_analysis import Snapshot, economic_package, series_progress


def package(run, output, checkpoint_interval=None):
    progress=json.loads((run/'run-progress.json').read_bytes())
    status=progress['status']
    if status not in ('completed','failed','interrupted','cancelled','timeout'):
        raise ValueError('Ожидается закрытая попытка Runner')
    with tempfile.TemporaryDirectory(dir=run.parent) as temp:
        dest=Path(temp)/'runs'/'cli'/'1'
        dest.mkdir(parents=True)
        for path in run.iterdir():
            if path.is_file() and not path.is_symlink() and (path.suffix in ('.json','.jsonl','.csv','.gz') or path.name=='decisions.dag.zip'):
                (dest/path.name).hardlink_to(path)
        manifest=dest/'manifest.json'
        source=json.loads(manifest.read_bytes()) if manifest.is_file() else {}
        mode=source.get('controller')
        plan=dict(economy=source.get('economyProfileId'))
        if mode=='algorithmic' and any(c.get('actor',{}).get('value')==1 for c in source.get('controllers',[])):
            plan['electionPolicy']=dict(human='algorithmic')
        # Проверяем комплект Normal, в том числе при прерывании до полного экспорта.
        job=dict(id='cli',attempt=1,status=status,arm='arm-0',seed=progress['seed'],ticks=progress['target'],
                 mode=mode,recording='normal')
        if checkpoint_interval is not None:
            if checkpoint_interval<=0:
                raise ValueError('Интервал должен быть положительным')
            job['checkpointInterval']=checkpoint_interval
        meta=dict(id='E61',job=job,plan=plan,seriesProgress=series_progress([job]))
        snap=Snapshot(Path(temp),meta,1)
        with output.open('xb') as f:
            economic_package(snap,f)
    with zipfile.ZipFile(output) as archive:
        if archive.testzip() is not None:
            raise ValueError('Нарушена целостность ZIP')
        info=json.loads(archive.read('manifest.json'))
        print(json.dumps({k:info[k] for k in ('tick','incomplete','reportState','tables','preparationSeconds')},
                         ensure_ascii=False))
        if info['incomplete']:
            print(snap.missing,list(snap.issues.values()))


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run',type=Path)
    parser.add_argument('output',type=Path)
    parser.add_argument('--checkpoint-interval',type=int,help='Интервал из исходной команды Runner для паспорта')
    args=parser.parse_args()
    package(args.run,args.output,args.checkpoint_interval)

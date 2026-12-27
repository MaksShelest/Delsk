"""Переносимая точка длинного опыта и минимальные исходники таблиц вне Git."""
from pathlib import Path
import argparse
import hashlib
import json
import zipfile


def digest(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f,'sha256').hexdigest()


def checkpoint(source,out,tick):
    index=source/'recovery.json'
    head=json.loads(index.read_bytes())
    assert head['formatVersion']==4
    stats=source/f'recovery.json.economy-t{tick}.json'
    diary=source/f'recovery.json.decisions-t{tick}.zip'
    state=json.loads(stats.read_bytes())
    assert state['tick']==tick
    with zipfile.ZipFile(diary) as f:
        assert json.loads(f.read('index.json'))['state']==state['stateHash']
    with zipfile.ZipFile(out,'x',zipfile.ZIP_DEFLATED,compresslevel=3) as f:
        for path in (index,stats,source/'run/resolved-settings.json',source/'cost.json',Path(__file__).with_name('lab.json')):
            f.write(path,path.name)
        f.write(diary,diary.name,compress_type=zipfile.ZIP_STORED)
        parts={p['sha256']:p['bytes'] for p in json.loads(head['payloadJson'])}
        for key,size in parts.items():
            path=source/'recovery.json.parts'/(key+'.gz')
            assert path.stat().st_size==size and digest(path)==key
            f.write(path,path.relative_to(source),compress_type=zipfile.ZIP_STORED)
        f.writestr('README.txt',f"""Delsk E6.12 · H42 · экономика 1.18, 11 V14, FAST, seed 42, t{tick}.
Распакуйте целиком без переименования файлов. Из корня репозитория E6.12 выполните
dotnet build src/Research.Runner -c Release
python3 docs/research/e6-12/run.py /tmp/delsk-resumed H --load /path/to/recovery.json --ticks 70000 --interval 0
Укажите путь к распакованному recovery.json и новый выходной каталог.
Для нового мира в лаборатории используйте lab.json.
""")


def inputs(sources,out):
    with zipfile.ZipFile(out,'x',zipfile.ZIP_DEFLATED,compresslevel=2,allowZip64=True) as f:
        for source in sources:
            root=Path(source.name)
            print(source.name,flush=True)
            for name in ('cost.json','game.json','controllers.json'):
                if (source/name).is_file():
                    f.write(source/name,root/name)
            for path in source.glob('motion-*.json'):
                f.write(path,root/path.name)
            for name in ('run-progress.json','summary.json','scenario.json','fleet.json','final-state.json',
                         'economy-diagnostics.json','events.jsonl','ledger.jsonl','decision-journal.jsonl',
                         'decision-journal.meta.json','resolved-settings.json','performance.jsonl',
                         'commands.jsonl','recovery-times.jsonl','controllers.json'):
                path=source/'run'/name
                if path.is_file():
                    f.write(path,root/'run'/name)


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('out',type=Path)
    p.add_argument('sources',nargs='+',type=Path)
    p.add_argument('--checkpoint',type=int)
    args=p.parse_args()
    if args.checkpoint:
        assert len(args.sources)==1
        checkpoint(args.sources[0],args.out,args.checkpoint)
    else:
        inputs(args.sources,args.out)
    with zipfile.ZipFile(args.out) as archive:
        assert archive.testzip() is None
    print(args.out,args.out.stat().st_size,digest(args.out))

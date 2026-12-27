"""Переносимое сохранение эксперимента из стандартного манифеста Runner."""
import argparse
import hashlib
import json
from pathlib import Path
import zipfile


def sha(file):
    with file.open('rb') as stream:
        return hashlib.file_digest(stream,'sha256').hexdigest()


def pack(root, output, tick=60000):
    manifest=root/'recovery.json'
    idx=json.loads(manifest.read_bytes())
    assert idx['formatVersion']==4
    stats=root/f'recovery.json.economy-t{tick}.json'
    journal=root/f'recovery.json.decisions-t{tick}.zip'
    assert json.loads(stats.read_bytes())['tick']==tick
    parts={row['sha256']:row['bytes'] for row in json.loads(idx['payloadJson'])}
    revision=json.loads((root/'cost.json').read_bytes())['revision']
    with zipfile.ZipFile(output,'x',zipfile.ZIP_DEFLATED,compresslevel=3,allowZip64=True) as z:
        for path in (manifest,stats,root/'run/resolved-settings.json',Path(__file__).with_name('lab.json')):
            z.write(path,path.name)
        z.write(journal,journal.name,compress_type=zipfile.ZIP_STORED)
        for key,size in parts.items():
            piece=root/'recovery.json.parts'/(key+'.gz')
            assert piece.stat().st_size==size and sha(piece)==key
            z.write(piece,'recovery.json.parts/'+piece.name,compress_type=zipfile.ZIP_STORED)
        z.writestr('README.txt',f"""Delsk E6.11. G42, seed 42, экономика 1.17, 220 жителей, 11 V13, FAST.
Снимок на тике {tick} из сборки {revision}. Распакуйте весь архив, сохранив имена и структуру.
Из корня репозитория E6.11 выполните
dotnet build src/Research.Runner -c Release
python3 docs/research/e6-10/bench.py /tmp/delsk-resumed --load /path/to/recovery.json --seed 42 --ticks 70000 --interval 0 --decision-journal strategic --revision "$(git rev-parse HEAD)"

Замените /path/to/ на каталог распаковки. Назначение должно быть новым.
Для нового запуска в лаборатории импортируйте lab.json. Для продолжения внешней копии используйте Runner.
В PowerShell из корня проекта после сборки замените пути C:/delsk/load и C:/delsk/out на свои.
dotnet src/Research.Runner/bin/Release/net10.0/Research.Runner.dll --script baseline --load C:/delsk/load/recovery.json --recovery-seed 42 --ticks 70000 --research-human algorithmic --research-continue-after-victory true --research-ballot self --compress-controller-turns true --indexed-history true --output C:/delsk/out --progress true --host-profile true --economy-diagnostics true --economy-sample true --inspection-checkpoints false --research-mode fast --decision-journal strategic
""")
    with zipfile.ZipFile(output) as z:
        assert z.testzip() is None
    print(len(parts),'pages',sum(parts.values()),'bytes',sha(output),flush=True)


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('source',type=Path)
    p.add_argument('zip',type=Path)
    p.add_argument('--tick',type=int,default=60000)
    args=p.parse_args()
    pack(args.source,args.zip,args.tick)

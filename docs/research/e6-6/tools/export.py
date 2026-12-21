"""Экономический ZIP из уже закрытого каталога Runner. Новых тиков нет."""
import csv
import io
import json
from pathlib import Path
import shutil
import sys
import tempfile
import zipfile

sys.path.insert(0, 'scripts')
from research_analysis import Snapshot, economic_package
from study import DOC, run
read = run.read

root = Path(sys.argv[1]).resolve()
with (DOC/'data/pairs.csv').open(encoding='utf-8') as f:
    pairs=list(csv.DictReader(f))

for key in ('A41719','G41719'):
    scenario=root/key
    game=read(scenario/'game.json')
    version='1.10' if key.startswith('A') else '1.11'
    plan=dict(read(DOC/'plans'/(version+'.json')),ticks=6000,seeds=[game['seed']],id='offline-'+key)
    plan['opening'].pop('frozen')
    job=dict(id=key,seed=game['seed'],ticks=6000,status='succeeded',attempt=1,recording='normal',
             mode='algorithmic',indexedHistory=True,ordinary=game,controllers=read(scenario/'controllers.json'))
    with tempfile.TemporaryDirectory() as tmp:
        target=Path(tmp)/'runs'/key/'1'
        shutil.copytree(scenario/'run',target)
        snap=Snapshot(Path(tmp),dict(id=plan['id'],plan=plan,job=job),1)
        path=root/(key+'.zip')
        with path.open('wb') as stream:
            economic_package(snap,stream)
    with zipfile.ZipFile(path) as archive:
        assert archive.testzip() is None
        manifest=json.loads(archive.read('manifest.json'))
        assert not manifest['incomplete'],json.loads(archive.read('diagnostics.json'))['issues']
        assert 'market-summary.csv' in archive.namelist()
        rows=list(csv.DictReader(io.StringIO(archive.read('market-pairs.csv').decode('utf-8-sig'))))
        expected=[r for r in pairs if r['run']==key]
        assert len(expected)==len(rows)
        assert rows==[{k:r[k] for k in rows[0]} for r in expected]
        (root/(key+'-report.md')).write_bytes(archive.read('report.md'))
        report=archive.read('report.md').decode('utf-8')
        assert 'Экономика пополнений' in report and 'Доступность товара в лавках' in report
        print(key, len(rows), 'пар', path.stat().st_size, 'байт')

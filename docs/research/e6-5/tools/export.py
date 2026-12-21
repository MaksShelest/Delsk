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
from run import DOC, read

root = Path(sys.argv[1]).resolve()
with (DOC/'data/final/pairs.csv').open(encoding='utf-8') as f:
    pairs=list(csv.DictReader(f))

for key in ('D42','D41719'):
    scenario=root/'second'/key
    game=read(scenario/'game.json')
    plan=dict(read(DOC/'plans/V5.json'),ticks=6000,seeds=[game['seed']],id='offline-'+key)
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
        assert rows and rows==[{k:r[k] for k in rows[0]} for r in expected]
        report=archive.read('report.md').decode('utf-8')
        assert 'Экономика пополнений' in report and 'Доступность товара в лавках' in report
        print(key, len(rows), 'пар', path.stat().st_size, 'байт')

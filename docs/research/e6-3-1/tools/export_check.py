"""Экономический ZIP и русское название политики из фактической попытки Runner."""
import json
from pathlib import Path
import shutil
import sys
import tempfile
import zipfile

sys.path.insert(0,str(Path('scripts').resolve()))
from research_analysis import Snapshot,economic_package


def check(source,output):
    settings=json.loads((source/'resolved-settings.json').read_bytes())
    kinds=[c['kind'] for c in settings['controllers']]
    assert 'entrepreneur-v2-planning-631' in kinds
    job=dict(id='city',attempt=1,arm='arm-0',status='succeeded',mode='algorithmic',
             seed=settings['seed'],ticks=settings['horizon'])
    with tempfile.TemporaryDirectory() as work:
        folder=Path(work).resolve()
        target=folder/'runs/city/1'
        shutil.copytree(source,target)
        snap=Snapshot(folder,dict(job=job,plan=dict(scenario='long_tract_v3'),id='planning'),1)
        report=snap.markdown()
        assert report and 'планирование E6.3.1' in report,snap.issues
        if 'entrepreneur-v2' in kinds:
            assert 'V2 · E6.3' in report
        with output.open('wb') as stream:
            economic_package(snap,stream)
        with zipfile.ZipFile(output) as package:
            assert package.testzip() is None
            assert 'планирование E6.3.1' in package.read('report.md').decode('utf-8-sig')
            actual=json.loads(package.read('settings.json'))['controllers']
            assert [x['kind'] for x in actual]==kinds
            assert [x['version'] for x in actual]==[x['version'] for x in settings['controllers']]
        print(output,kinds)


if __name__=='__main__':
    check(Path(sys.argv[1]),Path(sys.argv[2]))

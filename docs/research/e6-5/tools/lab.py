"""Два одинаковых мира, разная нагрузка и пауза. Проверка экспортов без пересоздания миров."""
from pathlib import Path
import json
import sys
import time
import zipfile

sys.path.insert(0, 'scripts')
from research_lab import Lab
from research_lab_presets import new_lab_plan
from check_research_lab_city import wait_until, progress_of
from research_analysis import capture, economic_package
from research_city_report import report
from run import save, read, DOC

root = Path(sys.argv[1]).resolve()
lab = Lab(root/'lab', interactive=True)
if len(sys.argv)==2:
    assert not lab.series
    plan = dict(new_lab_plan(), repetitions=2, ticks=1000, ordinaryNpcCount=7,
                opening=dict(mode='balanced',experimentalFullStart=True),
                generations={str(i): 'V5' for i in range(1,9)},
                marketStyles={'1':'active','3':'off','4':'conservative'})
    lab.configure(dict(mode='manual', cpu=2, worlds=2, workers=1, memoryMiB=8192))
    key = lab.enqueue(plan)
    jobs = lab.views.series(key)['jobs']
    lab.start()
    try:
        wait_until(lambda: all((progress_of(lab,key,j) or {}).get('tick',0)>0 for j in jobs), 90, 'Нет прогресса')
        one, two = jobs
        lab.views.control(key, 'paused', one['id'], one['attempt'])
        wait_until(lambda: progress_of(lab,key,one).get('status')=='paused', 20, 'Нет паузы')
        before = [progress_of(lab,key,j)['tick'] for j in jobs]
        time.sleep(2)
        after = [progress_of(lab,key,j)['tick'] for j in jobs]
        assert before[0]==after[0] and before[1]<after[1], (before,after)
        paused=capture(lab,key,one['id'],one['attempt'])
        with (root/'paused.zip').open('wb') as stream:
            economic_package(paused,stream)
        with zipfile.ZipFile(root/'paused.zip') as archive:
            sample=json.loads(archive.read('analysis.json'))['trading']
            assert 'market-snapshot.csv' in archive.namelist()
            assert 0<sample['tick']<=before[0] and sample['collected']<=sample['units']
        save(root/'parallel.json', dict(before=before,after=after,sample=sample))
        lab.views.control(key, 'running', one['id'], one['attempt'])
    finally:
        if (progress_of(lab,key,jobs[0]) or {}).get('status')=='paused':
            lab.views.control(key, 'running',jobs[0]['id'],jobs[0]['attempt'])
        lab.thread.join(180)
else:
    key = lab.series[0]['id']
jobs = lab.views.series(key)['jobs']
assert len(jobs)==2 and all(j['status']=='succeeded' for j in jobs), [(j['status'],j.get('error')) for j in jobs]
runs = [lab.workspace / j['result'] for j in jobs]
for f in ['commands.jsonl','events.jsonl','ledger.jsonl']:
    assert (runs[0]/f).read_bytes()==(runs[1]/f).read_bytes()
summaries = [read(run/'summary.json') for run in runs]
for field in ('stateHash','controllerStateHash'):
    assert summaries[0][field]==summaries[1][field]
assert all(s['tick']==1000 for s in summaries)
snap = capture(lab, key, jobs[0]['id'],1)
with (root/'economy.zip').open('wb') as stream:
    economic_package(snap,stream)
with zipfile.ZipFile(root/'economy.zip') as archive:
    assert archive.testzip() is None
    print(json.loads(archive.read('diagnostics.json'))['issues'])
    assert not json.loads(archive.read('manifest.json'))['incomplete']
    grouped = json.loads(archive.read('analysis.json'))['sectors']
    assert len(grouped['rows'])==8 and all(x['firstPaid'] for x in grouped['rows'])
    assert grouped == report(runs[0])['sectors']
    assert len(archive.read('industries.csv').splitlines())==9
    assert 'V5' in archive.read('report.md').decode()
    assert len(grouped['market']['traders'])==8
    for table in ('market-pairs','market-snapshot','market-trials','market-history'):
        assert table+'.csv' in archive.namelist()
    print('ZIP',archive.namelist()[-8:])
    save(DOC/'data/parallel.json',dict(read(root/'parallel.json'),ticks=2000,
        stateHash=summaries[0]['stateHash'],controllerStateHash=summaries[0]['controllerStateHash'],
        zipTables=json.loads(archive.read('manifest.json'))['tables']))

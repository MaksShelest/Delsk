"""Проверка рабочей очереди и экономических ZIP в Linux. Запускает один мир на 1000 тиков."""
from pathlib import Path
import csv
import io
import json
import sys
import time
import zipfile

sys.path.insert(0,'scripts')
from research_analysis import capture, economic_package
from research_lab import Lab, read
from research_commerce import journal

DOC=Path(__file__).resolve().parents[1]


def verify(snap,destination):
    with destination.open('wb') as stream:
        economic_package(snap,stream)
    with zipfile.ZipFile(destination) as archive:
        assert archive.testzip() is None
        report=archive.read('report.md').decode('utf-8')
        assert 'Переговоры и поставки' in report
        data=json.loads(archive.read('analysis.json'))['commerce']
        count=data['summary']
        def rows(name):
            return list(csv.DictReader(io.StringIO(archive.read(name+'.csv').decode('utf-8-sig'))))
        assert len(rows('negotiations'))==len(data['talks'])==count['requests']
        assert len(rows('negotiations-links'))==len(data['links'])
        assert int(rows('negotiations-summary')[0]['paidMinor'])==count['paidMinor']
        if snap.job['status']=='succeeded':
            assert not json.loads(archive.read('manifest.json'))['incomplete'],archive.read('diagnostics.json')[:400]
        print(destination.name, snap.tick, count['requests'], count['fulfilled'], count['paidMinor'],flush=True)
        return count


def wait_for(predicate):
    for _ in range(1200):
        if predicate():
            return
        time.sleep(.1)
    raise TimeoutError('Проверка состояния очереди')


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    work=root/'pause'
    work.mkdir()
    lab=Lab(work,interactive=True)
    plan=read(DOC/'plans/V6.json')
    plan['ticks']=1000
    key=lab.enqueue(plan)
    job=lab.series[0]['jobs'][0]
    param=dict(id=key,job=job['id'],attempt='1')
    progress=work/key/'runs'/job['id']/'1/run-progress.json'
    lab.start()
    try:
        wait_for(lambda:progress.exists() and read(progress)['tick']>=540)
        lab.views.control(key,'paused',job['id'],1)
        wait_for(lambda:read(progress)['status']=='paused')
        tick=read(progress)['tick']
        before=journal(lab,param)
        assert before['total']>0
        s=verify(capture(lab,key,job['id'],'1'),root/'pause.zip')
        assert s['requests']==before['total'] and read(progress)['tick']==tick
    finally:
        if job['status']=='running':
            lab.views.control(key,'running',job['id'],1)
        lab.thread.join(180)
    assert job['status']=='succeeded',job.get('error')
    s=verify(capture(lab,key,job['id'],'1'),root/'final.zip')
    assert s['requests']==journal(lab,param)['total']

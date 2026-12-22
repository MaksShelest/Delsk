"""Настоящая очередь V8, пауза и продолжение одного короткого мира."""
import csv
import io
import json
from pathlib import Path
import sys
import zipfile
from city import DOC, run
from archives import inspect as verify_enterprise
from live import Lab, read, capture, journal, verify, wait_for


def inspect(snap, destination):
    summary=verify_enterprise(snap,destination)
    with zipfile.ZipFile(destination) as archive:
        assert 'Потребление и движение' in archive.read('report.md').decode('utf-8')
        cfg=json.loads(archive.read('settings.json'))['appliedCity']
        assert cfg['profile']=='real-economy-v1-12' and cfg['movementSpeedMultiplier']==1.1
        data=json.loads(archive.read('city-economy.json'))
        assert data==json.loads(archive.read('analysis.json'))['cityEconomy']
        def rows(name):
            return list(csv.DictReader(io.StringIO(archive.read(name+'.csv').decode('utf-8-sig'))))
        assert len(rows('household-categories'))==7 and len(rows('household-goods'))==14
        assert int(rows('households')[0]['gross'])==data['income']['gross']
        assert len(rows('competition'))==1 and len(rows('seller-pairs'))==10
        assert sum(int(x['cost']) for x in rows('household-goods'))==data['income']['spent']
        return dict(**summary,cityTick=cfg['tick'],net=data['income']['net'],spent=data['income']['spent'])


def test(root):
    root.mkdir()
    run.save(root/'cost.json',dict(ticks=1000))
    work=root/'queue'
    work.mkdir()
    lab=Lab(work,interactive=True)
    plan=read(DOC/'plans/D.json')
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
        paused=inspect(capture(lab,key,job['id'],'1'),root/'pause.zip')
        assert paused['requests']==before['total'] and read(progress)['tick']==tick
    finally:
        if job['status']=='running':
            lab.views.control(key,'running',job['id'],1)
        lab.thread.join(180)
    assert job['status']=='succeeded',job.get('error')
    final=inspect(capture(lab,key,job['id'],'1'),root/'final.zip')
    assert final['requests']==journal(lab,param)['total'] and final['tick']==1000
    run.save(DOC/'data/archives.json',dict(paused=paused,final=final))


if __name__=='__main__':
    test(Path(sys.argv[1]).resolve())

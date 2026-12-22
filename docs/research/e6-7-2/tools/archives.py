"""Настоящая очередь V8, пауза и продолжение одного короткого мира."""
import csv
import io
import json
from pathlib import Path
import sys
import zipfile
from enterprise import DOC, run
from live import Lab, read, capture, journal, verify, wait_for


def inspect(snap, destination):
    summary=verify(snap,destination)
    with zipfile.ZipFile(destination) as archive:
        report=archive.read('report.md').decode('utf-8')
        assert 'Рейсы владельцев' in report and 'V8 · Управление предприятием и торговля' in report
        sample=json.loads(archive.read('analysis.json'))['trading']
        def rows(name):
            return list(csv.DictReader(io.StringIO(archive.read(name+'.csv').decode('utf-8-sig'))))
        adaptive=rows('adaptive-commerce')
        owners=rows('enterprise')
        forecasts=rows('provision')
        assert int(rows('enterprise-history')[-1]['tick'])==sample['tick']
        assert len(owners)==len(sample['enterprise'])==10
        assert len(forecasts)==sum(len(x['supply']) for x in sample['enterprise'])
        for key in ('episodes','reviews','pending','oldest','early','ownLoads','retested'):
            assert [int(r[key]) for r in owners]==[x['stats'][key] for x in sample['enterprise']]
        assert all(int(r['tick'])==sample['tick'] for r in owners)
        if snap.job['status']=='succeeded':
            assert {'enterprise-events.csv','enterprise-stalls.csv','assortment.csv'}<=set(archive.namelist())
        haul=rows('owner-haul')
        assert len(adaptive)==len(sample['adaptive'])==10
        assert sum(int(x['combined']) for x in adaptive)==sum(x['stats']['combined'] for x in sample['adaptive'])
        assert len(haul)==1 and int(haul[0]['tick'])==sample['tick']<=snap.tick
        assert int(haul[0]['trips'])==sample['ownerHaul']['trips']
        return dict(tick=snap.tick, sample=sample['tick'], traders=len(adaptive), owners=len(owners), forecasts=len(forecasts), trips=sample['ownerHaul']['trips'],
                    requests=summary['requests'], files=len(archive.namelist()))


def test(root):
    root.mkdir()
    run.save(root/'cost.json',dict(ticks=1000))
    work=root/'queue'
    work.mkdir()
    lab=Lab(work,interactive=True)
    plan=read(DOC/'plans/V8.json')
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

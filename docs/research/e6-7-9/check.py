"""Две проверки на реальных тиках. Аргумент — корень с результатом C-42-6000-fast."""
import csv
from pathlib import Path
import subprocess
import sys

from matrix import DOC,prepare,measure,run


def resume(directory):
    source=directory/'C-42-6000-fast'
    target=directory/'restored'
    cmd=['dotnet',run.DLL,'--script','baseline','--load',source/'recovery.json','--ticks','6000',
         '--recovery-seed','42','--output',target,'--research-human','algorithmic','--research-continue-after-victory','true',
         '--research-ballot','self','--compress-controller-turns','true','--indexed-history','true',
         '--progress','true','--host-profile','true','--economy-diagnostics','true','--economy-sample','true']
    subprocess.run(cmd,check=True)
    compare(source/'run',target)


def compare(original,restored):
    a=run.read(original/'summary.json')
    b=run.read(restored/'summary.json')
    assert all(a[k]==b[k] for k in ('tick','stateHash','controllerStateHash','flows','accounts'))
    print('Состояние и память контроллеров совпадают',a['stateHash'])


def pressure(out,dynamic):
    out.mkdir()
    prepare(out)
    path=out/'profiles/real-v1-15.json'
    profile=run.read(path)
    industry=profile['world']['rules']['industry']
    industry.update(remotePercent=94,remoteRate=200)
    industry['city']['policy']['dynamicEmployment']=dynamic
    run.save(path,profile)
    subprocess.run(['dotnet',run.DLL,'--refresh-projection-hash',path,path],check=True)
    measure(out,'C-42-1200-fast')


def verify(directory):
    with (DOC/'data/pressure.csv').open('w',encoding='utf-8',newline='') as f:
        writer=csv.writer(f,lineterminator='\n')
        writer.writerow(['dynamic','tick','remote','municipal','private','free','paidTicks'])
        for dynamic in (True,False):
            path=directory/('pressure'+str(dynamic))/'C-42-1200-fast/run/economy-diagnostics.json'
            snapshots=run.read(path)['community']
            previous=188
            gained=moved=False
            for sample in snapshots:
                town=sample['city']
                data=town['data']
                remote=data['jobs'][0]
                municipal=sum(data['jobs'][1:])
                paid=sum(data['facts']['privateTicks'])+sum(data['facts']['civicTicks'])
                assert remote+municipal+town['privateJobs']+town['unemployed']==200 and not town['error']
                assert remote<=min(previous+1,188) and paid<=200*sample['tick']
                gained|=remote>previous
                moved|=remote<188 and town['privateJobs']>0
                writer.writerow([dynamic,sample['tick'],remote,municipal,town['privateJobs'],town['unemployed'],paid])
                previous=remote
            assert moved==gained==dynamic


if __name__=='__main__':
    directory=Path(sys.argv[1]).resolve()
    resume(directory)
    for dynamic in (True,False):
        pressure(directory/('pressure'+str(dynamic)),dynamic)
    verify(directory)

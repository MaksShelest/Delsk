"""Дизайн E6.7.10. При каждом запуске нужен новый каталог результатов."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import argparse
import copy
import os
import shutil
import subprocess
import sys

DOC=Path(__file__).resolve().parent
sys.path.insert(0,str(DOC.parent/'e6-7-9'))
from matrix import prepare, measure, run

ARMS='ANBXZYCKD'
SEEDS=(42,100,101)
BASE='real-v1-15.json'
TRADE='real-v1-15-trade.json'


def policy(profile):
    return profile['world']['rules']['industry']['city']['policy']


def profiles(root):
    root.mkdir(exist_ok=True,parents=True)
    prepare(root)
    src=root/'profiles'
    for arm in ARMS:
        dst=root/arm/'profiles'
        dst.mkdir(parents=True)
        for name in ('balance.b1.json',BASE if arm in 'ANB' else TRADE):
            shutil.copyfile(src/name,dst/('balance.b1.json' if name.endswith('b1.json') else BASE))
        if arm in 'AD':
            continue
        path=dst/BASE
        profile=run.read(path)
        p=policy(profile)
        if arm in 'XYZ':
            profile['world']['rules']['cityDemand']['pricePercent']=150
        if arm in 'BN':
            p['institutions']=copy.deepcopy(policy(run.read(src/TRADE))['institutions'])
            if arm=='N':
                p['institutions'].update(socialShare=0,technicalShare=0)
        elif arm in 'CX':
            p.pop('durableWait')
        elif arm in 'KZ':
            p['exchange']['kits']=False
        run.save(path,profile)
        subprocess.run(['dotnet',run.DLL,'--refresh-projection-hash',path,path],check=True)
        if arm=='Y':
            # Первоначальный экспорт Runner не завершался переводом строки.
            path.write_bytes(path.read_bytes().rstrip(b'\n'))


def play(root,case):
    arm,rest=case.split('-',1)
    assert arm in ARMS
    print(case,flush=True)
    measure(root/arm,'C-'+rest)


if __name__=='__main__':
    args=argparse.ArgumentParser()
    args.add_argument('out',type=Path)
    args.add_argument('cases',nargs='*')
    args.add_argument('--jobs',type=int,default=3)
    options=args.parse_args()
    root=options.out.resolve()
    if 'DELSK_COMMIT' not in os.environ:
        os.environ['DELSK_COMMIT']=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
    if not (root/'profiles').exists():
        profiles(root)
    cases=options.cases or [f'{arm}-{seed}-6000-fast' for seed in SEEDS for arm in ARMS]
    with ThreadPoolExecutor(max_workers=options.jobs) as pool:
        list(pool.map(lambda key:play(root,key),cases))

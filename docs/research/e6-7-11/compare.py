"""Воспроизводимый контроль E6.7.9 и E6.7.10 и проверка V9 с самовывозом."""
import argparse
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
import csv
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

DOC = Path(__file__).resolve().parent
sys.path.insert(0,str(DOC.parent/'e6-7-10'))
import aggregate
from run_matrix import measure, prepare

DATA = DOC/'data'
CASE = 'C-42-6000-fast'
PROFILES = {'A':'real-v1-15', 'D':'real-v1-15-trade', 'S':'real-v1-15-supply'}
load = aggregate.load


def play(root):
    root.mkdir(parents=True)
    prepare(root)
    os.environ['DELSK_COMMIT'] = subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
    for arm,profile in PROFILES.items():
        dest=root/arm/'profiles'
        dest.mkdir(parents=True)
        shutil.copyfile(root/'profiles'/(profile+'.json'),dest/'real-v1-15.json')
        shutil.copyfile(root/'profiles'/'balance.b1.json',dest/'balance.b1.json')
    with ThreadPoolExecutor(max_workers=2) as pool:
        list(pool.map(lambda arm:measure(root/arm,CASE),PROFILES))


def write(name,rows):
    with (DATA/(name+'.csv')).open('w',encoding='utf-8',newline='') as f:
        out=csv.DictWriter(f,fieldnames=rows[0],lineterminator='\n')
        out.writeheader()
        out.writerows(rows)


def collect(root):
    prior={x['arm']:x for x in load(DOC.parent/'e6-7-10/data/protocol.json')['runs'] if x['case']==CASE}
    worlds, protocol, turnover = [], [], []
    for arm in PROFILES:
        folder=root/arm/CASE
        world,info=aggregate.old.collect(folder,defaultdict(list))
        if arm in prior:
            for field in ('profileSha256','projection','configHash','stateHash','controllerStateHash','controllersSha256'):
                assert info[field]==prior[arm][field],(arm,field)
        path=folder/'run'
        d=load(path/'economy-diagnostics.json')
        commerce=d['experiment']['commerce']
        for k,r in commerce['turnover'].items():
            turnover.append(dict(arm=arm,channel=k,**r))
        with (path/'events.jsonl').open(encoding='utf-8') as f:
            counts=Counter(json.loads(line)['type'] for line in f)
        actions=('WholesaleOffered','WholesaleAccepted','WholesaleSale','WholesaleExpired','ShopPurchase',
                 'HaulClosed','GoodsPacked','GoodsUnpacked','MaintenanceLow','MaintenanceDue',
                 'MaintenanceSettled','DefectMaterial','PlantRestored','PickupOverdue','RouteReview')
        worlds.append(dict(arm=arm,**{k:world[k] for k in ('residents','coverage','load','batches','output','pending','unmet')},
            **{k:counts[k] for k in actions}))
        protocol.append(dict(arm=arm,**info,assemblies=load(folder/'cost.json')['dlls']))
        print(arm,info['stateHash'],info['seconds'])
    write('worlds',worlds)
    write('turnover',turnover)
    (DATA/'protocol.json').write_text(json.dumps(protocol,indent=2,ensure_ascii=False)+'\n',encoding='utf-8')
    shutil.copyfile(root/'profiles'/'real-v1-15-supply.json',DATA/'profile-supply.json')


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('--collect-only',action='store_true')
    args=parser.parse_args()
    root=args.out.resolve()
    if not args.collect_only:
        play(root)
    collect(root)

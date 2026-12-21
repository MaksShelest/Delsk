"""Матрица E6.7. Сохраняет входы и ресурсы по протоколу E6.5."""
from pathlib import Path
import shutil
import subprocess
import sys

DOC=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(DOC.parent/'e6-5/tools'))
import run

run.PLAN=run.read(DOC/'data/design.json')
original=run.command


def command(folder,arm,*args):
    cmd=original(folder,arm,*args)
    if arm not in ('A','B'):
        game=folder/'game.json'
        run.save(game,dict(run.read(game),commerceVersion=1))
        file=folder/'controllers.json'
        cfg=run.read(file)
        if arm=='H':
            cfg['generations']={i:'V6' if int(i)%2 else 'V5' for i in cfg['generations']}
        cfg['marketStyles']={i:'standard' for i in cfg['generations']}
        cfg['commerce']=dict(direct=arm!='E',preorders=True)
        run.save(file,cfg)
    return cmd


run.command=command
if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    root.mkdir(exist_ok=True,parents=True)
    profiles=root/'profiles'
    if not profiles.exists():
        subprocess.run(['dotnet',run.DLL,'--export-i6c8-profiles',run.CFG/'economy.i4-mobile-equipment.json',profiles],check=True)
        shutil.copy(run.CFG/'balance.b1.json',profiles)
    for k in sys.argv[2:]:
        run.run(root,k)

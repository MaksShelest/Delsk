"""Используем тот же Runner, измерение RSS и параметры, что в E6.3.1."""
from pathlib import Path
import os
import subprocess
import sys

DOC=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(DOC.parent/'e6-3-1/tools'))
import run
from run import read,save,sha

PLAN=read(DOC/'data/design.json')
DLL=run.DLL
run.PLAN=PLAN


def used(root):
    return sum(read(f)['spec'][3] for f in root.glob('??/cost.json')) + sum(
        read(f)['cost'] for f in root.glob('pairs/*/cost.json'))


def main(root,keys):
    root=root.resolve()
    os.environ.update(DELSK_WORKERS='2',DOTNET_PROCESSOR_COUNT='2')
    revision=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
    subprocess.run(['git','diff','--exit-code','HEAD','--','src','config','scenarios','tools/E631Study'],check=True)
    profiles=root/'profiles'
    if not profiles.exists():
        subprocess.run(['dotnet',root/'isolate'/DLL,'--export-i6c8-profiles',
                        'config/vnext/economy.i4-mobile-equipment.json',profiles],check=True)
        import shutil
        shutil.copy('config/vnext/balance.b1.json',profiles)
    for k in keys:
        assert not any(not f.with_name('cost.json').exists() for f in root.glob('??/game.json'))
        assert used(root)+PLAN['ticks']<=PLAN['limit']
        assert not (root/k).exists()
        isolate=k in PLAN['isolation']
        os.environ['E6311_FACTOR']=k[-1]
        run.DLL=root/'isolate'/DLL if isolate else DLL
        run.world(root,k,PLAN['base']+'+isolate'+k[-1] if isolate else revision)
        print('charged',used(root),flush=True)


if __name__=='__main__':
    main(Path(sys.argv[1]),sys.argv[2:])

"""Матрица E6.7.3. Один план запуска и единый бюджет для всех пар."""
from pathlib import Path
import shutil
import subprocess
import sys

DOC=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(DOC.parent/'e6-7-2/tools'))
from enterprise import command as previous, run

run.PLAN=run.read(DOC/'data/design.json')


def command(folder,arm,*args):
    # В E6.7.1 флаги A и D отключали коммерцию. Во всех четырёх плечах здесь используется H (V8).
    run.PLAN['arms']['H']=run.PLAN['arms'][arm]
    cmd=previous(folder,'H',*args)
    game=folder/'game.json'
    run.save(game,dict(run.read(game),movementSpeedMultiplier=run.PLAN['movement'][arm]))
    return cmd


run.command=command
if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    root.mkdir(exist_ok=True,parents=True)
    profiles=root/'profiles'
    if not profiles.exists():
        subprocess.run(['dotnet',run.DLL,'--export-i6c8-profiles',
                        run.CFG/'economy.i4-mobile-equipment.json', profiles],check=True)
        shutil.copy(run.CFG/'balance.b1.json',profiles)
    for key in sys.argv[2:]:
        assert key[0] in 'ABCD'
        run.run(root,key)

"""Матрица E6.6 использует команду, запись и учёт ресурсов E6.5."""
from pathlib import Path
import shutil
import subprocess
import sys

DOC = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(DOC.parent/'e6-5/tools'))
import run

run.PLAN = run.read(DOC/'data/design.json')
original = run.command


def command(folder, arm, *args):
    cmd = original(folder, arm, *args)
    if arm in run.PLAN['packages'] or arm=='J':
        control = folder.parent/(('A' if arm=='J' else 'D')+str(args[0]))/'run/opening.json'
        game = folder/'game.json'
        roster = [dict(actorId=x['actorId'], industryId=x['industryId']) for x in run.read(control)['people']]
        run.save(game, dict(run.read(game), specializationRoster=roster))
    if arm in ('H','R','X'):
        game = folder/'game.json'
        run.save(game, dict(run.read(game), experimentalFullStart=True))
    return cmd


run.command = command
if __name__ == '__main__':
    root = Path(sys.argv[1]).resolve()
    root.mkdir(exist_ok=True, parents=True)
    if root.name == 'final':
        run.PLAN['limit'] -= sum(run.read(p)['ticks'] for p in root.parent.glob('*/cost.json'))
    for k in sys.argv[2:]:
        if k == 'chips':
            from factors import split
            split(root)
        elif k == 'factors':
            from factors import prepare
            prepare(root, run.PLAN['packages'])
        elif k == 'export':
            profiles = root/'profiles'
            subprocess.run(['dotnet', run.DLL, '--export-i6c8-profiles',
                            run.CFG/'economy.i4-mobile-equipment.json', profiles], check=True)
            shutil.copy(run.CFG/'balance.b1.json', profiles)
        else:
            run.run(root, k)

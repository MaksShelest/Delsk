"""Матрица E6.7.2. Запуск из корня репозитория после сборки Release."""
from pathlib import Path
import shutil
import subprocess
import sys

DOC = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(DOC.parent/'e6-7-1/tools'))
from series import command as previous, run

run.PLAN = run.read(DOC/'data/design.json')


def command(folder, arm, *args):
    cmd = previous(folder, arm, *args)
    game = folder/'game.json'
    people = [dict(actorId=i, industryId=name) for i, name in enumerate(run.PLAN['roster'], 1)]
    run.save(game, dict(run.read(game), specializationRoster=people))
    return cmd


run.command = command
if __name__ == '__main__':
    root = Path(sys.argv[1]).resolve()
    root.mkdir(exist_ok=True, parents=True)
    profiles = root/'profiles'
    if not profiles.exists():
        subprocess.run(['dotnet', run.DLL, '--export-i6c8-profiles',
                        run.CFG/'economy.i4-mobile-equipment.json', profiles], check=True)
        shutil.copy(run.CFG/'balance.b1.json', profiles)
    for key in sys.argv[2:]:
        assert key[0] in 'DEFHCI'
        run.run(root, key)

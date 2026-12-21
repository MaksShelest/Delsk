"""E6.7.1 — последовательные парные миры. Входы и флаги Runner унаследованы от E6.7."""
from pathlib import Path
import shutil
import subprocess
import sys

DOC = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(DOC.parent/'e6-7/tools'))
from study import run, original

run.PLAN = run.read(DOC/'data/design.json')


def command(folder, arm, *args):
    # В E6.5 литера F зарезервирована для особого старта. Генерируем
    # обычную игру временным ключом без специальных правил.
    run.PLAN['arms']['Z'] = run.PLAN['arms'][arm]
    cmd = original(folder, 'Z', *args)
    if arm not in 'AD':
        game = folder/'game.json'
        run.save(game, dict(run.read(game), commerceVersion=1))
        file = folder/'controllers.json'
        cfg = run.read(file)
        cfg['marketStyles'] = {i:'standard' for i in cfg['generations']}
        cfg['commerce'] = dict(direct=True, preorders=True)
        if arm=='G':
            cfg['commerce']['separateTrips']=True
        run.save(file, cfg)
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
        assert key[0] in 'ABCDEFG'
        run.run(root, key)

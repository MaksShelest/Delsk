"""Матрица E6.7.9 из корня репозитория. Все города начинают с нулевого тика."""
from pathlib import Path
import os
import hashlib
import json
import shutil
import subprocess
import sys
import time

DOC = Path(__file__).resolve().parent
ROOT = DOC.parents[2]
sys.path.insert(0, str(DOC.parent/'e6-7-3/tools'))
from city import command, run

run.DLL = Path(os.environ.get('DELSK_RUNNER',ROOT/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'))


def prepare(out):
    profiles = out/'profiles'
    subprocess.run(['dotnet', run.DLL, '--export-i6c8-profiles', run.CFG/'economy.i4-mobile-equipment.json', profiles], check=True)
    shutil.copy(run.CFG/'balance.b1.json', profiles)
    # Меняем только размер стартового города и предел роста контрольной группы.
    profile = run.read(profiles/'real-v1-14.json')
    profile['world']['population'] = 20
    profile['world']['labor']['maximumPopulation'] = 20
    path = profiles/'matched.json'
    run.save(path, profile)
    subprocess.run(['dotnet', run.DLL, '--refresh-projection-hash', path, path], check=True)


def measure(out, case):
    arm, seed, ticks, mode = case.split('-')
    folder = out/case
    folder.mkdir()
    profile = out/'profiles'/dict(A='real-v1-14.json', B='matched.json', C='real-v1-15.json')[arm]
    cmd = command(folder, 'C', int(seed), int(ticks), 10)
    cmd[cmd.index('--economy')+1] = profile
    cfg = run.read(folder/'controllers.json')
    cfg['generations'] = dict.fromkeys(cfg['generations'], 'V9')
    run.save(folder/'controllers.json', cfg)
    cmd += ['--research-mode', mode]
    meta = dict(command=list(map(str,cmd)), profile=hashlib.sha256(profile.read_bytes()).hexdigest(),
                dlls={p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(run.DLL.parent.glob('*.dll'))})
    run.save(folder/'cost.json',meta)
    start = time.monotonic()
    with (folder/'log').open('w') as stream:
        result = subprocess.run(cmd, stdout=stream, stderr=subprocess.STDOUT)
    meta.update(seconds=round(time.monotonic()-start,3),exit=result.returncode)
    run.save(folder/'cost.json',meta)
    print(case,meta['seconds'],result.returncode,flush=True)
    if result.returncode:
        raise SystemExit((folder/'log').read_text()[-1600:])


if __name__ == '__main__':
    out = Path(sys.argv[1]).resolve()
    out.mkdir(exist_ok=True, parents=True)
    if not (out/'profiles').exists():
        prepare(out)
    for case in sys.argv[2:]:
        measure(out, case)

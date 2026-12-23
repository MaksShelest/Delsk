"""Последовательная матрица E6.7.6. Входы и предел оплаченных тиков фиксируются до запуска."""
from pathlib import Path
import hashlib
import json
import os
import shutil
import subprocess
import sys
import time

DOC = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(DOC.parent/'e6-7-3/tools'))
from city import command, run


def measure(root, case):
    # Сборка, плечо, seed, при необходимости вариант эксперимента.
    build, arm, seed, *extra = case.split('-')
    assert arm in 'ABCD' and len(arm)==1
    version = 13 if arm in 'AC' else 14
    mode = 'scientific' if 'science' in extra else 'fast'
    seed = int(seed)
    folder = root/case
    folder.mkdir()
    run.DLL = root.parent/build/'Research.Runner.dll'
    profiles = root/'profiles'
    if not (profiles/f'real-v1-{version}.json').exists():
        target = root/(build+'-profiles')
        subprocess.run(['dotnet', run.DLL, '--export-i6c8-profiles', run.CFG/'economy.i4-mobile-equipment.json', target], check=True)
        profiles.mkdir(exist_ok=True)
        shutil.copy(run.CFG/'balance.b1.json', profiles)
        for file in target.glob('real-v*.json'):
            dest = profiles/file.name
            if dest.exists():
                assert dest.read_bytes() == file.read_bytes()
            else:
                shutil.copy(file, dest)
    ticks = 1200 if 'pilot' in extra else 6000
    start = 0
    cmd = command(folder, 'D' if '110' in extra else 'C', seed, ticks, 10)
    cmd[cmd.index('--economy')+1] = profiles/f'real-v1-{version}.json'
    if extra and extra[0] in ('tax0','tax5','now','short'):
        source = run.read(profiles/f'real-v1-{version}.json')
        source['id'] = 'vnext-lab-custom-1'
        city = source['world']['rules']['industry']['city']
        if extra[0].startswith('tax'):
            city['businessTax'] = int(extra[0][-1])
        else:
            periods = city['consumer']['windows']
            for key in periods:
                periods[key] = 0 if extra[0]=='now' else 5 if periods[key]<=25 else 10
        temp = folder/'profile.json'
        run.save(temp,source)
        subprocess.run(['dotnet', run.DLL, '--refresh-projection-hash', temp, temp], check=True)
        shutil.copy(run.CFG/'balance.b1.json', folder)
        cmd[cmd.index('--economy')+1] = temp
    if arm in 'CD':
        cfg = run.read(folder/'controllers.json')
        cfg['generations'] = dict.fromkeys(cfg['generations'], 'V9')
        if 'cap' in extra:
            cfg.setdefault('commerce',{})['forecast'] = dict(capAtBase=True)
        run.save(folder/'controllers.json', cfg)
    if mode != 'old':
        cmd += ['--research-mode', mode]
    if 'resume' in extra:
        origin = root/case.removesuffix('-resume')
        start = json.loads((origin/'run/recovery-times.jsonl').read_text().splitlines()[-1])['tick']
        cmd = cmd[:2] + [item for k,v in zip(cmd[2::2],cmd[3::2]) if k not in
                         ('--scenario','--controllers','--economy','--new-game','--checkpoint','--checkpoint-on-cancel',
                          '--checkpoint-interval','--inspection-checkpoints') for item in (k,v)]
        cmd += ['--load', origin/'recovery.json', '--recovery-seed', str(seed)]
    total = sum(run.read(p)['ticks'] for p in root.glob('*/cost.json'))
    assert 0 < ticks-start <= 7000 and total+ticks-start <= 135000
    meta = dict(ticks=ticks-start, seed=seed, mode=mode, command=list(map(str,cmd)),
                dlls={p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(run.DLL.parent.glob('*.dll'))})
    run.save(folder/'cost.json',meta)
    start_time = time.monotonic()
    with (folder/'log').open('w') as stream:
        process = subprocess.Popen(cmd, stdout=stream, stderr=subprocess.STDOUT,
                                   env=dict(os.environ,DOTNET_PROCESSOR_COUNT='2',DELSK_WORKERS='2'))
        peak = 0
        while process.poll() is None:
            try:
                status = Path('/proc')/str(process.pid)
                peak = max(peak,int((status/'status').read_text().split('VmHWM:')[1].split()[0]))
                meta['io'] = {k:int(v) for k,v in (line.split(':') for line in (status/'io').read_text().splitlines())}
            except (OSError,IndexError):
                pass
            time.sleep(.2)
    meta.update(peakKiB=peak,seconds=round(time.monotonic()-start_time,3),exit=process.returncode)
    run.save(folder/'cost.json',meta)
    print(case,meta['seconds'],peak,process.returncode,flush=True)
    if process.returncode:
        raise SystemExit((folder/'log').read_text()[-1200:])


if __name__ == '__main__':
    root = Path(sys.argv[1]).resolve()
    root.mkdir(exist_ok=True,parents=True)
    for case in sys.argv[2:]:
        measure(root,case)

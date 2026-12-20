"""Матрица E6.3. Для A/B нужен изолированный Release до изменения контроллера."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import time

# seed, всего предпринимателей, поколение или поколение на нечётных местах, тики
MATRIX = dict(R1=(42,7,'V1',15000), R2=(42,7,'V2',15000), R3=(42,7,'V2',15000),
              R4=(100,6,'V1',7000), R5=(100,6,'V2',7000), R6=(100,6,'V2',7000),
              R7=(713,7,'V1',7000), R8=(713,7,'V2',7000),
              R9=(42,10,'odd1',7000), R10=(42,10,'odd2',7000))


def run(root, name, dll, revision, spec):
    seed, count, policy, horizon = spec
    folder = root/name
    folder.mkdir(parents=True)
    profiles = folder/'profiles'
    subprocess.run(['dotnet',dll,'--export-i6c8-profiles','config/vnext/economy.i4-mobile-equipment.json',profiles],
                   check=True, stdout=subprocess.DEVNULL)
    shutil.copy('config/vnext/balance.b1.json',profiles)
    game = dict(npcCount=count-1, difficulty='Medium', seed=seed)
    (folder/'game.json').write_text(json.dumps(game))
    cmd = ['dotnet',dll,'--script','baseline','--scenario','scenarios/vnext/long-tract-v3.json',
           '--new-game',folder/'game.json','--economy',profiles/'real-v1-8.json','--ticks',str(horizon)]
    if policy != 'V1':
        cfg = json.loads(Path('scenarios/baseline-controllers.json').read_bytes())
        cfg['generations'] = {str(i): 'V2' if policy=='V2' or (i%2==1)==(policy=='odd2') else 'V1'
                              for i in range(1,count+1)}
        (folder/'controllers.json').write_text(json.dumps(cfg))
        cmd += ['--controllers',folder/'controllers.json']
    cmd += ['--research-human','algorithmic','--research-continue-after-victory','true','--research-ballot','self',
            '--compress-controller-turns','true','--indexed-history','true','--output',folder/'run',
            '--progress','true','--host-profile','true','--economy-diagnostics','true','--economy-sample','true',
            '--inspection-checkpoints','true','--checkpoint',folder/'recovery.json','--checkpoint-on-cancel','true',
            '--checkpoint-interval','1000']
    env = dict(os.environ, DELSK_WORKERS='2', DOTNET_PROCESSOR_COUNT='2', DELSK_COMMIT=revision)
    meta = dict(revision=revision, spec=spec, dlls={p.name:hashlib.sha256(p.read_bytes()).hexdigest()
                                                    for p in sorted(dll.parent.glob('*.dll'))})
    start = time.monotonic()
    with (folder/'log').open('w') as stream:
        process = subprocess.Popen(cmd,env=env,stdout=stream,stderr=subprocess.STDOUT)
        peak = 0
        while process.poll() is None:
            try:
                line = Path(f'/proc/{process.pid}/status').read_text().split('VmHWM:')[1]
                peak = max(peak,int(line.split()[0]))
            except (FileNotFoundError,IndexError):
                pass
            time.sleep(.25)
    meta.update(peakKiB=peak or None,seconds=round(time.monotonic()-start,3),exit=process.returncode)
    (folder/'cost.json').write_text(json.dumps(meta,indent=2))
    print(name,meta['seconds'],peak,process.returncode,flush=True)
    if process.returncode:
        raise SystemExit((folder/'log').read_text()[-1500:])


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    parser.add_argument('dll',type=Path)
    parser.add_argument('revision')
    parser.add_argument('runs',choices=MATRIX,nargs='+')
    args = parser.parse_args()
    for key in args.runs:
        run(args.root,key,args.dll,args.revision,MATRIX[key])

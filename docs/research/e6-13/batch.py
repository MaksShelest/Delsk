"""Из корня репозитория после сборки Runner. Протокол 1.18 и проверка снимка."""
from pathlib import Path
import json
import subprocess
import sys
import time

HERE=Path(__file__).resolve().parent
OLD=HERE.parent/'e6-12'
name=sys.argv[1]
root=Path(sys.argv[2]).resolve()
root.mkdir(parents=True,exist_ok=True)
data=root/name
dest=root/'tables'
dest.mkdir(exist_ok=True)
cmd=[sys.executable,OLD/'run.py',data,'H','--ticks','40010','--interval','10000']
if name!='control':
    raise ValueError(name)
start=time.monotonic()
run=subprocess.Popen(cmd)
while run.poll() is None:
    try:
        r=json.loads((data/'run/run-progress.json').read_bytes())
        print('PROGRESS',name,r['tick'],r['status'],round(time.monotonic()-start),flush=True)
    except (OSError,ValueError):
        pass
    time.sleep(20)
if run.wait():
    raise RuntimeError((data/'log').read_text()[-1600:])
if name=='control':
    for tick in (10000,20000,30000,40000):
        motion=data/f'motion-{tick}.json'
        row=json.loads(motion.read_bytes())
        print('STATE',tick,row['stateHash'])
    assert row['stateHash']=='f25ee152374ffffa953a4811c015941b1bf55cea8c51e239c0487a57d29d5d03'
    (dest/'snapshot.json').write_text(json.dumps(row))

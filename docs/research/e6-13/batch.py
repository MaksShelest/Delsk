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
fork=name in ('ordinary','electronics','machinery','automation','fleet','plant','extension','shop')
if fork:
    import os
    resume=Path('resume/recovery.json')
    assert json.loads(Path(str(resume)+'.economy-t40000.json').read_bytes())['stateHash']=='f25ee152374ffffa953a4811c015941b1bf55cea8c51e239c0487a57d29d5d03'
    ticks=70000 if name=='ordinary' else 50000
    cmd=[sys.executable,OLD/'run.py',data,'H','--ticks',str(ticks),'--interval','0','--load',resume]
    if name!='ordinary':
        subprocess.run(['bash',HERE/'fork.sh',root/'isolated'],check=True)
        cmd+=['--dll',root/'isolated/runner/Research.Runner.dll']
        os.environ['DELSK_PROJECT']=name
elif name!='control':
    seed=42 if name=='G3' else int(name[1:])
    ticks=70000 if name=='G42' else 20000 if name.startswith(('G','J')) else 10000
    cmd=[sys.executable,HERE/'run.py',data,name[0],'--ticks',str(ticks),'--seed',str(seed),
         '--owners','3' if name=='G3' else '11','--interval','10000' if ticks>=20000 else '0']
if name.startswith('J'):
    subprocess.run(['bash',HERE/'sourcing.sh',root/'sourcing'],check=True)
    cmd[3]='G'
    cmd+=['--dll',root/'sourcing/runner/Research.Runner.dll']
start=time.monotonic()
run=subprocess.Popen(cmd)
while run.poll() is None:
    try:
        r=json.loads((data/'run/run-progress.json').read_bytes())
        print('PROGRESS',name,r['tick'],r['status'],round(time.monotonic()-start),flush=True)
    except (OSError,ValueError):
        pass
    time.sleep(10)
if run.wait():
    raise RuntimeError((data/'log').read_text()[-1600:])
if name=='control':
    for tick in (10000,20000,30000,40000):
        motion=data/f'motion-{tick}.json'
        row=json.loads(motion.read_bytes())
        print('STATE',tick,row['stateHash'])
    assert row['stateHash']=='f25ee152374ffffa953a4811c015941b1bf55cea8c51e239c0487a57d29d5d03'
    (dest/'snapshot.json').write_text(json.dumps(row))
elif fork:
    subprocess.run([sys.executable,OLD/'archive.py',root/(name+'.zip'),data],check=True)
    subprocess.run([sys.executable,HERE/'fork_result.py',data,dest],check=True)
else:
    cost=json.loads((data/'cost.json').read_bytes())
    print('TIME',name,cost['cpu'],cost['seconds'],cost['rssKiB'])
    diag=json.loads((data/'run/economy-diagnostics.json').read_bytes())
    print('RESULT',name,diag['tick'],diag['stateHash'],list(diag['industrial']['windows'][-1]))
    print('SAMPLE',str(diag['industrial']['windows'][-1])[:950])
    print('LOG',(data/'log').read_text()[-950:])
    if ticks>=10000:
        subprocess.run([sys.executable,OLD/'archive.py',root/(name+'.zip'),data],check=True)
        subprocess.run([sys.executable,HERE/'report.py',data,dest],check=True)
        if name=='G42':
            other=root/'R42'
            subprocess.run([sys.executable,HERE/'run.py',other,'G','--ticks','70000','--interval','0',
                            '--load',data/'recovery.json'],check=True)
            subprocess.run([sys.executable,OLD.parent/'e6-10/compare.py',data,other,dest/'resumed.csv'],check=True)
            print('RESUMED',(dest/'resumed.csv').read_text())
    else:
        sys.path.insert(0,str(OLD))
        import compact
        from study import case
        cost=case(data,11,'entrepreneur-v15-efficiency',migration=True,economy='real-economy-v1-18')
        print('PILOT',cost['runs'],cost['speed'][-1])

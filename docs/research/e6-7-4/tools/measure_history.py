"""Профили загрузки t5000 и серии микрозамеров. Игровых тиков нет."""
from pathlib import Path
import subprocess
import sys

w, tool = Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve()
doc=Path(__file__).resolve().parents[1]
exe=['dotnet', w/'micro/History.dll']
hashes=set()
for v in ('base','opt','final'):
    with subprocess.Popen([*exe, w/v, w/'runs/base-C/recovery.json','load'], text=True, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as p:
        line=p.stdout.readline()
        print(v,line.strip(),flush=True)
        assert line.startswith(str(p.pid)+' ')
        hashes.add(line.split()[1])
        with (w/(v+'.heap')).open('w') as stream:
            subprocess.run([tool, 'report','-p',str(p.pid)],stdout=stream,check=True)
        p.communicate('\n')
        assert p.returncode==0
assert len(hashes)==1
with (doc/'data/micro.csv').open('w') as out:
    out.write('version,operation,rows,bytes,pass,ms,allocated,retainedDelta\n')
    out.flush()
    for i, size in enumerate((32,320,3200,32000)):
        for version in (('base','opt') if i%2==0 else ('opt','base')):
            subprocess.run([*exe,w/version,w/'runs/base-C/run',str(size)],stdout=out,check=True)
            print(version,size,flush=True)

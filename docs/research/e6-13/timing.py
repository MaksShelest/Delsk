"""Парный замер из одного checkout на одном CPU, результаты только вне Git."""
from pathlib import Path
import subprocess
import sys
import json
from report import save, read, emit
from study import case

ROOT=Path(__file__).resolve().parent
A='8936cc65a0067116d3bcbd3b9c3d5e93e580c3b8'
B='c84c17e91cc9525ad98266a91691272cfec06155'


def build(sha,folder):
    folder.mkdir()
    with subprocess.Popen(['git','archive',sha],stdout=subprocess.PIPE) as archive:
        subprocess.run(['tar','-x','-C',folder],stdin=archive.stdout,check=True)
    assert archive.returncode==0
    subprocess.run(['dotnet','restore','src/Research.Runner','--locked-mode'],cwd=folder,check=True)
    subprocess.run(['dotnet','build','src/Research.Runner','-c','Release','--no-restore','-o','runner'],
                   cwd=folder,check=True)
    return folder/'runner/Research.Runner.dll'


def main(root):
    root.mkdir(exist_ok=True,parents=True)
    out=root/'tables'
    out.mkdir()
    binaries={arm:build(sha,root/sha) for arm,sha in [('A',A),('B',B)]}
    perf=[]
    for arm,late in [('A',False),('B',False),('B',True),('A',True),('G',False)]:
        key=arm+('late' if late else 'early')
        path=root/key
        new=arm=='G'
        cmd=[sys.executable,ROOT/'run.py' if new else ROOT.parent/'e6-12/run.py',path,'G' if new else 'H',
             '--ticks','42000' if late else '5000','--interval','0']
        if late: cmd+=['--load','resume/recovery.json']
        if not new: cmd+=['--dll',binaries[arm],'--revision',A if arm=='A' else B]
        subprocess.run(cmd,check=True)
        tables=case(path,11,'entrepreneur-v15-efficiency' if new else 'entrepreneur-v14-city',
                    migration=True,economy='real-economy-v1-18')
        r=tables['runs'][0]
        perf.append(dict(**tables['speed'][-1],state=r['state'],controller=r['controller'],processCpu=r['cpu'],
                         wall=r['wall'],maxMiB=r['maxMiB'],export=r['export']))
        if key in ('Bearly','Alate'):
            span=key[1:]
            subprocess.run([sys.executable,ROOT.parent/'e6-10/compare.py',root/('A'+span),
                            root/('B'+span),out/(span+'.csv')],check=True)
    save(out,'timing',perf)
    emit(out)


if __name__=='__main__':
    main(Path(sys.argv[1]))

"""Проверка фактических параметров завершённых партий с самого старта."""
from pathlib import Path
import argparse
import hashlib
import json
from check import HERE, DATA, read
from measure import dump, verify_export
from recovery import source


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def inspect(folder,arguments,row):
    def flag(name,default):
        return arguments[arguments.index('--'+name)+1] if '--'+name in arguments else default
    def load(name):
        return json.loads((folder/name).read_bytes())
    last=load('cost.json')
    assert last['exit']==0 and load('run/summary.json')['stateHash']==row['hash']
    verify_export(folder/'run',int(row['ticks']))
    progress=load('run/run-progress.json')
    assert progress['status']=='completed' and progress['tick']==int(row['ticks'])
    fault=progress.get('checkpointFault') or {}
    folder=source(folder)
    spec=load('game.json')
    actors=load('controllers.json')
    launch=load('cost.json')
    cmd=launch['command']
    assert launch['dlls']==last['dlls']
    assert '--load' not in cmd
    n=int(flag('owners','11'))
    policy=flag('policy','V18')
    roster={str(i):policy for i in range(1,n+1)}
    assert actors['generations']==roster and actors['marketStyles']==dict.fromkeys(roster,'standard')
    assert actors['commerce']==dict(direct=True,preorders=True)
    assert actors['finalTick']==int(row['ticks'])==int(flag('ticks','10000'))
    assert spec['npcCount']==n-1 and spec['seed']==int(row['seed'])==int(flag('seed','42'))
    assert spec['difficulty']=='Medium' and spec['specializationMode']=='economic'
    assert spec['movementSpeedMultiplier']==float(flag('speed','1'))
    assert spec['cityTrial']==dict(migration='--fixed' not in arguments,extraShelf=True,
                                   flexibleRotation=True,startingCart=True)
    if n==3:
        assert spec['researchPopulation']==200
    profile='real-v1-'+flag('economy','21')+'.json'
    assert Path(cmd[cmd.index('--economy')+1]).name==profile
    for key,expected in [('ticks',row['ticks']),('research-mode','fast'),('research-human','algorithmic'),
                         ('research-ballot','self'),('research-continue-after-victory','true'),
                         ('host-profile',flag('host-profile','false')),('decision-journal',flag('journal','off'))]:
        assert cmd[cmd.index('--'+key)+1]==expected,(folder.name,key,expected)
    step=flag('interval','0')
    actual=cmd[cmd.index('--checkpoint-interval')+1] if '--checkpoint-interval' in cmd else '0'
    assert actual==step
    for k in ('Research.Runner','Simulation.Core','Simulation.Hosting','Agents.Algorithmic'):
        assert launch['dlls'][k+'.dll']==row[k]
    return dict(world=folder.name,atLaunch=launch['revision'],actors=n,policy=policy,
                speed=spec['movementSpeedMultiplier'],interval=step,startTick=progress['startTick'],
                lastSave=progress.get('checkpointTick'),savedBytes=progress.get('checkpointBytes'),
                warning=progress.get('checkpointWarning'),failedAt=fault.get('tick'),
                attempted=fault.get('bytes'),limit=fault.get('limitBytes'),game=digest(folder/'game.json'),
                controllers=digest(folder/'controllers.json'),economy=digest(folder/'profiles'/profile))


def main(root):
    if not __debug__:
        raise RuntimeError('Проверки требуют Python без -O')
    worlds={r['world']:r for r in read('runs')}
    series=json.loads((HERE/'series.json').read_bytes())
    records={}
    for file in root.rglob('cost.json'):
        name=file.parent.name
        if name in worlds and json.loads(file.read_bytes()).get('exit')==0:
            assert name not in records,name
            records[name]=inspect(file.parent,series[name].split(),worlds[name])
    assert records.keys()==worlds.keys(),worlds.keys()-records.keys()
    dump(DATA/'inputs.csv',[records[n] for n in sorted(records)])
    print('Сверено запусков',len(records))


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('root',type=Path)
    main(parser.parse_args().root)

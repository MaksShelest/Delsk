"""Живой Runner и контролируемые ответы локального HTTP-имитатора E6.17."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parents[2]/'scripts'))
from check_v18_local import Lab, RUNNER, command, profile, read, simulator, trial


def verify(work,api,policy,economy,speed):
    def invoke(cmd):
        subprocess.run(list(map(str,cmd)),check=True)
    def binding(model):
        return profile(f'http://127.0.0.1:{api.server_port}/v1',model)
    def state(path):
        result=read(path/'summary.json')
        assert result['status']=='succeeded' and result['tick']==345
        return result['stateHash']

    plan=trial([binding('sim-a'),binding('sim-b')],345)
    plan['economy']='real-economy-v1-'+economy
    plan['movementSpeedMultiplier']=speed
    plan['generations']=dict.fromkeys(plan['generations'],policy)
    plan['generations']['4']='V18'
    lab=Lab(work)
    base=work/lab.enqueue(plan)
    job,=lab.series[-1]['jobs']
    out=work/'mix'
    cmd=command(base,job,out)
    checkpoint=Path(cmd[cmd.index('--checkpoint')+1])
    invoke(cmd+['--checkpoint-at','250'])
    calls=list(api.calls)
    assert {actor for _,actor,_ in calls}=={4,10},calls
    decisions=read(out/'run-progress.json')['decisions']
    assert decisions['appliedDecisions']==len(calls)
    evidence=[json.loads(line) for line in (out/'strategy.jsonl').read_text(encoding='utf-8').splitlines()]
    assert any(r['status']=='Selected' and r['details']['changed'] for r in evidence)
    assert all(r['details']['result']['status']=='Accepted' for r in evidence if r['status']=='Execution')
    api.calls.clear()
    replay=work/'replay'
    invoke(['dotnet',RUNNER,'--scenario',out/'scenario.json','--output',replay,'--ticks','345',
            '--research-mode','fast','--replay',out/'commands.jsonl',
            '--research-modifications',out/'research-modifications.json'])
    assert not api.calls and state(replay)==state(out)
    restored=work/'restored'
    invoke(['dotnet',RUNNER,'--load',checkpoint,'--ticks','345','--research-mode','fast',
            '--model-mode','openai','--model-config',base/'inputs/model.json',
            '--research-human','algorithmic','--research-continue-after-victory','true',
            '--research-ballot','self','--output',restored])
    assert api.calls==[c for c in calls if c[2]>=250] and state(restored)==state(out)
    print(json.dumps(dict(profile=plan['economy'],base=policy,actor4='V18',speed=speed,tick=345,checkpoint=250,
                          model='simulator',calls=calls,applied=decisions['appliedDecisions'],
                          original=state(out),replay=state(replay),restored=state(restored),afterLoad=api.calls)))


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder',type=Path)
    parser.add_argument('--policy',choices=['V18','V19','V20'],default='V19')
    parser.add_argument('--economy',default='22')
    parser.add_argument('--speed',type=float,default=1.0)
    args=parser.parse_args()
    folder=args.folder.resolve()
    folder.mkdir(parents=True)
    with simulator() as server:
        verify(folder,server,args.policy,args.economy,args.speed)

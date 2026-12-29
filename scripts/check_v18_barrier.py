"""Два решения в один тик, меняем порядок готовности на одном API с двумя слотами."""
import argparse
from pathlib import Path
import tempfile
from check_v18_strategy import simulator
from research_lab import Lab, command, read
from research_lab_launch import RUNNER
from check_v18_local import run
from verify_v18_local import profile, trial


def verify(work,api):
    def binding(label):
        return profile(f'http://127.0.0.1:{api.server_port}/','baseline-'+label)|dict(parallelism=2)
    plan=trial([binding('left'),binding('right')],1210)
    cfg=plan['modelData']['strategy']
    cfg.update(intervalTicks=1,actors={'3':cfg['actors']['4'],'8':cfg['actors']['10']})
    lab=Lab(work)
    key=lab.enqueue(plan)
    base=work/key
    output=work/'first'
    cmd=command(base,lab.series[-1]['jobs'][0],output)
    save=cmd[cmd.index('--checkpoint')+1]
    api.delay='baseline-left'
    run(cmd+['--checkpoint-at','1190'])
    first=[a for _,a,t in api.responses if t==1202]
    api.responses.clear()
    api.delay='baseline-right'
    reverse=work/'second'
    run(['dotnet',RUNNER,'--load',save,'--output',reverse,'--ticks','1210','--research-mode','fast',
         '--model-mode','openai','--model-config',base/'inputs/model.json',
         '--research-human','algorithmic','--research-continue-after-victory','true','--research-ballot','self'])
    second=[a for _,a,t in api.responses if t==1202]
    assert first==[8,3] and second==[3,8],(first,second)
    assert read(output/'summary.json')['stateHash']==read(reverse/'summary.json')['stateHash']
    assert (output/'commands.jsonl').read_bytes()==(reverse/'commands.jsonl').read_bytes()
    print('t1202',first,second,'OK',read(output/'summary.json')['stateHash'])


if __name__=='__main__':
    args=argparse.ArgumentParser()
    args.add_argument('--output',type=Path)
    folder=args.parse_args().output
    if folder:
        folder.mkdir(parents=True,exist_ok=False)
    with simulator() as api, tempfile.TemporaryDirectory() as tmp:
        verify(folder or Path(tmp),api)

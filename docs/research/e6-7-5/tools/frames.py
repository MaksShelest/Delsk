"""Два коротких мира с полной записью на четыре V8. Сверка физики каждого кадра."""
import json
from pathlib import Path
import subprocess
import sys
import hashlib

from verify import DOC,digest,read
sys.path.insert(0,str(DOC.parents[2]/'scripts'))
from research_workspace import validate_recording


def record(root,mode):
    path=root/mode
    path.mkdir(parents=True)
    inputs=root.parent/'series/market-13-fast-42'
    game=read(inputs/'game.json')
    config=read(inputs/'controllers.json')
    industry=['food','woodworking','dairy','materials']
    game.update(npcCount=3,specializationRoster=[dict(actorId=i,industryId=item) for i,item in enumerate(industry,1)])
    for k in ('generations','marketStyles'):
        config[k]={i:v for i,v in config[k].items() if int(i)<=4}
    for name,value in [('game',game),('controllers',config)]:
        (path/(name+'.json')).write_text(json.dumps(value))
    cmd=['dotnet',DOC.parents[2]/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll',
         '--script','baseline','--ticks','240','--scenario','scenarios/vnext/long-tract-v3.json',
         '--controllers',path/'controllers.json','--new-game',path/'game.json',
         '--economy',inputs.parent/'profiles/real-v1-13.json','--research-mode',mode,
         '--research-human','algorithmic','--research-continue-after-victory','true','--research-ballot','self',
         '--research','true','--economy-diagnostics','true','--output',path/'run']
    subprocess.run(cmd,check=True)
    validate_recording(path/'run')
    return path/'run'


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    a,b=(record(root,m) for m in ['scientific','fast'])
    result=hashlib.sha256()
    with (a/'world-frames.jsonl').open() as f, (b/'world-frames.jsonl').open() as g:
        for tick,(x,y) in enumerate(zip(f,g,strict=True)):
            x,y=json.loads(x),json.loads(y)
            assert x['tick']==tick and x.pop('hashStatus')=='Computed'
            assert y.pop('hashStatus')==('Computed' if tick==240 else 'SkippedFast')
            scientific=x.pop('stateHash')
            assert len(scientific)==64 and y.pop('stateHash')==(scientific if tick==240 else None)
            assert x==y
            result.update(json.dumps(x,sort_keys=True).encode())
    assert tick==240
    files={}
    for name in ['final-state.json','commands.jsonl','ledger.jsonl','events.jsonl','controllers.json']:
        files[name]=digest(a/name)
        assert files[name]==digest(b/name)
    proof=dict(ticksPerRun=240,framesPerRun=241,normalizedFrames=result.hexdigest(),equalFiles=files)
    (DOC/'data/frames.json').write_text(json.dumps(proof,indent=2)+'\n')

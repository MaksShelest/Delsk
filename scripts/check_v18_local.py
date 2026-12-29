"""Приёмка E6.17 с управляемым localhost API. Нужна сборка Runner в Release."""
import json
from pathlib import Path
import socket
import subprocess
import tempfile
from unittest.mock import patch
import zipfile

from check_v18_strategy import simulator
from research_analysis import capture, economic_package
from research_lab import Lab, command, read, write
from research_lab_launch import ROOT, RUNNER
from research_resources import nvidia, estimate
from research_strategy import choose, probe
from verify_v18_local import profile, trial


def devices():
    rows=['GPU-a, RTX 5070 Ti, 16384, 300, 90, 16080, 65, 185.3',
          'GPU-b, RTX 5060 Ti, 16384, 15000, 2, 1340, [N/A], [N/A]']
    def query(args, **kw):
        items=rows if args[1].startswith('--query-gpu=') else ['GPU-b, 37, D:/local/llama.exe, 970']
        return subprocess.CompletedProcess(args,0,stdout='\n'.join(items))
    with patch('research_resources.smi_tool',return_value=None):
        assert nvidia()==[]
    with patch('research_resources.smi_tool',return_value='mock'),patch('subprocess.run',query):
        cards=nvidia()
        assert len(cards)==2 and cards[0]['powerW']==185.3 and cards[1]['temperatureC'] is None
        assert cards[1]['processes'][0]['name']=='llama.exe'
        rows.pop()
        assert len(nvidia())==1
    options=[dict(id=k,value=profile(f'http://127.0.0.1:{port}/','sim-a')|dict(devices=ids))
             for k,port,ids in [('a',8001,['GPU-a']),('b',8002,['GPU-b']),('c',8003,['GPU-a','GPU-b'])]]
    assert choose(options,cards)['id']=='b'
    assert choose(options,cards,{('http',8002):1})['id']=='a'
    assert choose(options,[])['id']=='a'
    for url in ('https://example.com/','http://key@127.0.0.1/','http://127.0.0.1/?token=x'):
        try:
            profile(url,'sim-a')
        except ValueError:
            continue
        raise AssertionError('unsafe endpoint')
    test=trial([options[0]['value']],700000)
    assert estimate(test|dict(indexedHistory=True))==160512 and estimate(test)==352512
    print('GPU mock 0/1/2, profile selection, URL, MiB OK',flush=True)


def run(cmd, failure=False):
    r=subprocess.run([str(x) for x in cmd],cwd=ROOT,capture_output=True,encoding='utf-8',timeout=120)
    assert bool(r.returncode)==failure,(cmd,r.stdout[-500:],r.stderr[-800:])
    return r


def audit(folder,api):
    def binding(model):
        return profile(f'http://127.0.0.1:{api.server_port}/v1',model)
    assert probe(binding('sim-a'))['valid']
    assert not probe(binding('invalid'))['valid']
    plan=trial([binding('sim-a'),binding('sim-b')],345)|dict(strategyPair=True)
    lab=Lab(folder)
    key=lab.enqueue(plan)
    base=folder/key
    jobs=lab.series[-1]['jobs']
    ordinary,live=jobs
    assert ordinary['mode']=='algorithmic' and 'strategy' not in ordinary and live['strategy']=='strict'
    # Экспорт из реальной попытки со штатным пулом исполнителей.
    api.delay=None
    lab.start()
    lab.thread.join(180)
    assert all(j['status']=='succeeded' for j in jobs),[(j['status'],j.get('error')) for j in jobs]
    assert live['metrics']['modelRequests']==live['metrics']['modelApplied']==2
    assert ordinary['metrics']['modelRequests']==0
    pair=lab.compare([key])['pairedRightMinusLeft'][0]
    assert pair['pairs']==1 and pair['declaredContrasts']['mode']==['algorithmic','hybrid']
    snap=capture(lab,key,live['id'],1)
    target=folder/'export.zip'
    with target.open('w+b') as dst:
        economic_package(snap,dst)
    with zipfile.ZipFile(target) as z:
        assert z.testzip() is None and json.loads(z.read('strategy-summary.json'))['evidence']=='Applied'
        assert z.read('strategy.csv').count(b',Execution,')==2
        assert b'actorId' in z.read('strategy.csv')
    print('Paired lab and export OK')

    def fresh(name,job=live):
        out=folder/name
        cmd=command(base,job,out)
        return out,cmd
    def state(out):
        return read(out/'summary.json')['stateHash']
    api.calls.clear()
    control,cmd=fresh('pure',ordinary)
    run(cmd)
    assert not api.calls
    original,cmd=fresh('strict')
    api.delay='sim-a'
    checkpoint=Path(cmd[cmd.index('--checkpoint')+1])
    run(cmd+['--checkpoint-at','250'])
    first=list(api.calls)
    assert first==[('sim-a',4,220),('sim-b',10,274)],first
    metrics=read(original/'run-progress.json')
    assert metrics['decisions']['appliedDecisions']==2 and state(control)!=state(original)
    assert metrics['modelQueue']['evidence']=='Applied'
    rows=[json.loads(r) for r in (original/'strategy.jsonl').read_text(encoding='utf-8').splitlines()]
    assert any(r['status']=='Selected' and r['details']['changed'] for r in rows)
    assert all(r['details']['result']['status']=='Accepted' for r in rows if r['status']=='Execution')
    api.calls.clear()
    api.delay='sim-b'
    reverse,cmd=fresh('reverse')
    run(cmd)
    assert api.calls==first and state(reverse)==state(original)
    api.calls.clear()
    replay=folder/'replay'
    run(['dotnet',RUNNER,'--scenario',original/'scenario.json','--output',replay,'--ticks','345',
         '--research-mode','fast','--replay',original/'commands.jsonl',
         '--research-modifications',original/'research-modifications.json'])
    assert not api.calls and state(replay)==state(original)
    load=['dotnet',RUNNER,'--load',checkpoint,'--ticks','345','--research-mode','fast',
          '--model-mode','openai','--model-config',base/'inputs/model.json',
          '--research-human','algorithmic','--research-continue-after-victory','true','--research-ballot','self']
    run(load+['--output',folder/'continued'])
    assert api.calls==first[1:] and state(folder/'continued')==state(original),(api.calls,state(folder/'continued'))
    print('V18, two models, latency, replay, recovery OK',state(original),flush=True)
    def variant(name,p,timing='strict',on_error='continue',reason=None):
        config=trial([p])['modelData']
        cfg=config['strategy']
        cfg.update(timing=timing,onError=on_error,ttlTicks=1)
        if timing=='async':
            cfg['actors']['4']['role']='consultant'
        out,cmd=fresh(name)
        model=folder/(name+'.json')
        write(model,config)
        cmd[cmd.index('--model-config')+1]=str(model)
        if name=='foreign':
            mismatch=list(load)
            mismatch[mismatch.index('--model-config')+1]=model
            run(mismatch+['--output',folder/'mismatch'],failure=True)
        run(cmd,failure=on_error=='stop')
        result=read(out/'strategy-summary.json')
        a=result['actors'][0]
        assert result['evidence']=='NoAppliedModelDecision' and a['errors']==1 and a['applied']==0,a
        if reason:
            assert a['lastError']==reason,a
        if on_error=='continue':
            assert a['fallback']==1 and state(out)==state(control)
        print(name,a['lastError'],a['fallback'],flush=True)
    variant('invalid',binding('invalid'),reason='InvalidIntent')
    variant('foreign',binding('foreign'),reason='DecisionIdentityMismatch')
    variant('late',binding('slow'),'async',reason='Expired')
    variant('timeout',binding('slow')|dict(timeoutMilliseconds=100),reason='Timeout')
    with socket.socket() as offline:
        offline.bind(('127.0.0.1',0))
        down=profile(f'http://127.0.0.1:{offline.getsockname()[1]}','offline')
        variant('offline',down,reason='ModelUnavailable')
        variant('stop',down,on_error='stop',reason='ModelUnavailable')


if __name__=='__main__':
    devices()
    with tempfile.TemporaryDirectory() as temp, simulator() as api:
        audit(Path(temp),api)

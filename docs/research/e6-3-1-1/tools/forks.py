"""Прогноз до исхода. Префикс, повтор границы и обе ветви оплачиваются отдельно."""
import os
from pathlib import Path
import subprocess
import sys
from series import PLAN, read, save, used, sha
from run import STUDY


def run(root, reserve):
    profile=root/'profiles/real-v1-8.json'
    os.environ.update(DELSK_WORKERS='2',DOTNET_PROCESSOR_COUNT='2')
    revision=subprocess.check_output(['git','rev-parse','HEAD'],text=True).strip()
    subprocess.run(['git','diff','--exit-code','HEAD','--','src','config','scenarios','tools/E631Study'],check=True)
    identity=dict(revision=revision,study=sha(STUDY),profile=sha(profile))
    for seed in PLAN['forks']:
        folder=root/'pairs'/str(seed)
        if folder.exists():
            assert read(folder/'version.json')==identity and (folder/'result.json').is_file()
            continue
        if used(root)+PLAN['prefix']+99+2*PLAN['window']+reserve>PLAN['limit']:
            print('remaining reserved',reserve)
            break
        subprocess.run(['dotnet',STUDY,profile,str(seed),str(PLAN['window']),folder,'--recovery'],check=True)
        save(folder/'version.json',identity)
        print(seed,read(folder/'cost.json'),used(root),flush=True)


def collect(root,out):
    results=[]
    for seed in PLAN['forks']:
        path=root/'pairs'/str(seed)
        if not path.exists(): continue
        result=read(path/'result.json')
        result['version']=read(path/'version.json')
        if not result.get('missing'):
            result['prediction']=p=read(path/'prediction.json')
            assert result['uninterrupted']==result['haul']['first']
            assert result['cost']==p['tick']+1+p['tick']%100+2*PLAN['window']
            def delta(at):
                def metric(branch):
                    return next(x['ocf'] for x in result[branch]['windows'] if x['at']==at)
                return metric('supply')-metric('haul')
            result['delta300']=delta(300)
            result['delta500']=delta(500)
            print(seed,p['tick'],p['f'],p['flow'],p['planner'],p['comparison']['reason'],delta(300),delta(500))
        results.append(result)
    save(out/'forks.json',results)


if __name__=='__main__':
    root=Path(sys.argv[1]).resolve()
    if sys.argv[2]=='run': run(root,int(sys.argv[3]))
    else: collect(root,Path(sys.argv[2]))

"""Индивидуальные таблицы и сверки тем же способом, что для K42."""
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/'e6-13'))
from report import compare, extra, collect, reviews, load, read, save


def derive(folder,*,profile="real-economy-v1-19",pace=5,policy="entrepreneur-v16-balance"):
    folder=folder.resolve()
    out=folder.parent/'tables'/folder.name
    cfg=read(folder/'run/scenario.json')
    city=cfg['economy']['industry']['city']['policy']
    assert cfg['economy']['nonBlockingTraffic'] and cfg['economyProfileId']==profile
    assert city['migration'] and all(city['development'][k] for k in ('extraShelf','flexibleRotation','startingCart'))
    assert cfg['economy']['workshops']['industrialPace']==pace and cfg['population']==220
    assert len(cfg['participants'])==11 and cfg['seed']==int(folder.name[1:])
    derived=out.parent/'derived'
    target=derived/folder.name
    compare(folder,target,inspect=True,policy=policy,full_history=True,
            migration=True,economy=profile)
    extra(folder,derived)
    collect(out,[target])
    for key in ('periods','cumulative','products','facilities','portfolio','speed','b2b-by-pair','runs','builds'):
        save(out,key,(r for r in load(out,key) if r['world']==folder.name))
    for key in ('supply','import-options','tail'):
        save(out,key,load(target,key))
    reviews(folder,out)
    state=read(folder/'run/final-state.json')
    assert all(a['balanceMinor']>=0 for a in state['accounts'])
    assert sum(a['balanceMinor'] for a in state['accounts'])==state['initialMoneyMinor']+state['externalMoneyInMinor']-state['externalMoneyOutMinor']
    assert all(c['error']=='0' for c in load(out,'city'))
    print(folder.name,list(load(out,'cumulative'))[-1])


if __name__=='__main__':
    for folder in sys.argv[1:]:
        derive(Path(folder))

"""Та же сверка за 10 000 тиков, что у контролей, с проверкой нового типа."""
from pathlib import Path
import sys

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parent/'e6-13'))
from report import derive,load,read

def extract(folder):
    folder=folder.resolve()
    target=folder.parent/'tables'/folder.name
    derive(folder,target,policy='entrepreneur-v15-1-cooperation')
    state=read(folder/'run/final-state.json')
    assert all(a['balanceMinor']>=0 for a in state['accounts'])
    assert sum(a['balanceMinor'] for a in state['accounts'])==state['initialMoneyMinor']+state['externalMoneyInMinor']-state['externalMoneyOutMinor']
    print(folder.name,read(folder/'run/summary.json')['stateHash'])
    print(list(load(target,'cumulative'))[-1])
    for p,c in zip(load(target,'periods'),load(target,'city'),strict=True):
        assert c['error']=='0'
        print(p['end'],p['b2b'],p['operating'],p['noSpacePct'],c['localPct'],
              round(100*int(c['volumeTicks'])/max(1,int(c['capacityTicks'])),3))

if __name__=='__main__':
    for folder in sys.argv[1:]:
        extract(Path(folder))

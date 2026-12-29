"""Сопоставление эксперимента с ограничением выпуска и основной серии."""
import json
import sys
from pathlib import Path
from evidence import DATA, read, write, sha
from summary import one

def compare(root,dest=DATA):
    base={i['id']:i['basePriceMinor'] for i in read(root/'worlds/profiles/real-v1-15-supply.json')['world']['items']}
    columns='world npc internal b2b exports coverage local load noInputs noSpace beforeInvestment investment afterInvestment cashGrants recurring'.split()
    trials=[]
    runs=[]
    tests={'guard':'stock-trial.patch','buffer':'buffer-trial.patch'}
    for arm in 'EP':
        for seed in (42,100,101,137,211):
            case=f'{arm}-{seed}-6000-fast'
            for folder in ('final',*tests):
                if folder=='guard' and seed in (137,211):continue
                cache=root/('primary-cache' if folder=='final' else folder+'-trial-cache')
                cache.mkdir(exist_ok=True)
                src=root/folder/case
                r=one(src,base,cache)
                m=r['meta']
                if folder=='final':control=m
                else:
                    for key in ('configHash','profileSha256','game','controllers','map'):
                        assert control[key]==m[key],(case,key)
                    runs.append(dict(series=folder,**m))
                tables=r['tables']
                city=tables['worlds'][0]
                owners=tables['owners']
                p=next(x for x in owners if x['actor']==10)
                stock=0
                state=read(src/'run/final-state.json')
                for i in state['inventories']:
                    if (i.get('ownerId') or {}).get('value')!=10:continue
                    for row in i['stock']+(i.get('overflow') or []):
                        if row['itemId'] in ('cheese','cream'):stock+=row['quantity']
                trials.append(dict(series=folder,**{k:city[k] for k in columns},
                    negative=sum(x['afterInvestment']<0 for x in owners),empty=sum(x['cash']==0 for x in owners),
                    owner10Cash=p['cash']/100,owner10Dairy=stock,hash=m['stateHash']))
    write(dest/'stock_trial.csv',trials)
    (dest/'stock_trial.json').write_text(json.dumps(dict(patch={k:sha(Path(__file__).with_name(p)) for k,p in tests.items()},
        runs=runs),ensure_ascii=False,indent=2)+'\n',encoding='utf-8')

if __name__=='__main__':compare(*map(Path,sys.argv[1:]))

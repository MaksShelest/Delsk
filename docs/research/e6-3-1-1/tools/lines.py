"""Снимки многолинейных заводов и только полученные на эту дату платежи."""
from pathlib import Path
import json
import sys
import subprocess
from collections import Counter
from series import read,save,sha
from run import STUDY
from report import records,Archive,NAME
from research_operating import SALES

root=Path(sys.argv[1])
out=[]
for k in sys.argv[3:]:
    folder=root/k/'run'
    controllers=read(folder/'resolved-settings.json')['controllers']
    events=list(records(folder/'events.jsonl'))
    plants=read(folder/'final-state.json')['enterprises']
    with Archive(folder/NAME) as archive:
        for plant in plants:
            if len(plant['workshops'])<2: continue
            actor=plant['ownerId']['value']
            cfg=next(x['state']['settings'] for x in controllers if x['state']['settings']['actorId']==actor)
            for boundary in range(4500,6000,250):
                item=next(archive.find(actor,boundary,boundary+249),None)
                if item is None: continue
                view=json.loads(archive.line(item))['observation']
                t=view['tick']
                if not any(len(e['workshops'])>=2 for e in view['enterprises']): continue
                history=Counter()
                for e in events:
                    if e['tick']>t: break
                    if (e['actorId'] or {}).get('value')!=actor or e['type'] not in SALES or e['amountMinor']<=0: continue
                    if e['tick']//250<t//250-3: continue
                    for name in ('quantity','amountMinor'):
                        history[e['itemId'],e['tick']//250,name]+=e[name]
                snapshot=root/'audit.json'
                sales=[dict(item=i,period=p,units=q,minor=history[i,p,'amountMinor'])
                       for (i,p,n),q in history.items() if n=='quantity']
                save(snapshot,dict(settings=cfg,observation=view,sales=sales))
                result=json.loads(subprocess.check_output(['dotnet',STUDY,'lines',snapshot]))
                out.append(dict(run=k,tick=t,actor=actor,sha256=sha(snapshot),**result))
                print(k,actor,t,result['primary'],len(result['extra']))
save(Path(sys.argv[2])/'lines.json',out)

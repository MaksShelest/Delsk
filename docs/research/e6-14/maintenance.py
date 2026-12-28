"""Материалы обслуживания. Применённые детали и смазка отделены от закупок и конечного остатка."""
from collections import Counter
import json
from pathlib import Path
import sys
from derive import HERE, read, save


def service(folder):
    run=folder/'run'
    world=folder.name
    state=read(run/'final-state.json')
    kinds={b['id']['value']:'plant' for b in state['enterprises']}
    kinds.update({m['id']['value']:'extractor' for m in state['equipment']})
    kinds.update({v['id']:'truck' for v in read(run/'fleet.json')['vehicles'] if v['id'] not in kinds})
    bought=Counter()
    used=Counter()
    with (run/'events.jsonl').open('rb') as f:
        for line in f:
            if b'"type":"MaintenanceUsed"' not in line and b'"type":"ImportPurchased"' not in line:continue
            v=json.loads(line)
            if v['type']=='ImportPurchased':
                bought[v['itemId']]+=v['quantity']
            else:
                used[v['itemId'],kinds.get(v['entityId'],'other')]+=v['quantity']
    for flow in state['flows']:
        k=flow['itemId']
        issued=sum(n for (item,_),n in used.items() if k==item)
        left=sum(j['quantity'] for i in state['inventories'] for j in i['stock'] if j['itemId']==k)
        assert issued<=flow['recipeInput']
        revenue=sum(flow.get(f,0) for f in ('initial','produced','harvested','imported','constructionRecovered','provincialSupplied'))
        assert revenue==left+sum(flow.get(f,0) for f in ('recipeInput','finalUse','exported','constructionInput','lost')),(world,k,flow,left)
        if k not in ('spare','lubricant','plank','steel','flour','box'):continue
        yield dict(world=world,item=k,business=bought[k],allImports=flow['imported'],province=flow.get('provincialSupplied',0),produced=flow['produced'],
            service=issued,plant=used[k,'plant'],extractor=used[k,'extractor'],truck=used[k,'truck'],other=used[k,'other'],
            remainingUse=flow['recipeInput']-issued,construction=flow['constructionInput'],
            final=flow.get('finalUse',0),export=flow['exported'],left=left)


if __name__=='__main__':
    save(HERE/'data','maintenance',(row for w in sys.argv[1:]for row in service(Path(w))))
